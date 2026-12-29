using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Excise.Core.Document;
using Excise.Core.Redaction;
using Excise.TestSupport;
using Xunit;

namespace Excise.Rendering.Tests.Images;

/// <summary>
/// Any value in a PDF may be an object of its own (ISO 32000-2 §7.3.10). A file that writes its numbers, names,
/// strings and booleans that way reads and draws like one that writes them in place (#2910).
/// </summary>
public partial class SeparateValuesTests
{
    /// <summary>In these, <c>{x}</c> is a value that is written in place or as an object of its own.</summary>
    private static readonly Dictionary<string, (string Resources, string Content, string[] Objects)> Pages = new()
    {
        ["text and width"] = ("/Font << /F 10 0 R >>", "BT /F 20 Tf 10 50 Td (Widest) Tj ET",
            ["<< /Type {/Font} /Subtype {/TrueType} /BaseFont {/Unknown} /Encoding {/WinAnsiEncoding} /FirstChar {87} /LastChar {87} /Widths [{1500}] /FontDescriptor << /Type /FontDescriptor /FontName /Unknown /Flags {32} /MissingWidth {900} >> >>"]),
        ["form"] = ("/XObject << /X 10 0 R >> /Font << /F << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >>", "/X Do",
            [Stream("/Type {/XObject} /Subtype {/Form} /BBox [0 0 100 100]", "BT /F 20 Tf 10 50 Td (Secretword) Tj ET")]),
        ["transparency and lines"] = ("/ExtGState << /G << /ca {0.4} /CA {0.3} /LW {12} /LC {1} /SMask {/None} /BM {/Multiply} >> >>",
            "0 0 1 rg 1 0 0 RG 0 0 60 60 re f /G gs 20 20 70 70 re f 10 10 m 80 80 l S", []),
        ["shading"] = ("/Shading << /S << /ShadingType {2} /ColorSpace {/DeviceRGB} /Coords [{0} {0} {100} {0}] /Function << /FunctionType {2} /Domain [{0} {1}] /C0 [{1} 0 0] /C1 [0 0 {1}] /N {2} >> >> >>",
            "/S sh", []),
        ["tiling pattern"] = ("/Pattern << /P 10 0 R >>", "/Pattern cs /P scn 0 0 100 100 re f",
            [Stream("/Type /Pattern /PatternType {1} /PaintType {1} /TilingType {1} /BBox [0 0 20 20] /XStep {20} /YStep {20} /Resources << >>", "1 0 0 rg 0 0 10 10 re f")]),
        ["calibrated colour"] = ("/ColorSpace << /C [/CalRGB {<< /WhitePoint [{0.95} {1} {1.09}] /Gamma [{1} {1} {1}] >>}] >>",
            "/C cs 0.2 0.5 0.7 sc 0 0 100 100 re f", []),
        ["picture"] = ("/XObject << /X 10 0 R >>", "100 0 0 100 0 0 cm /X Do",
            [Stream("/Type {/XObject} /Subtype {/Image} /Width {4} /Height {2} /BitsPerComponent {8} /ColorSpace {/DeviceGray} /Decode [{1} {0}] /Mask [{10} {20}] /Filter {/FlateDecode} /DecodeParms << /Predictor {15} /Colors {1} /BitsPerComponent {8} /Columns {4} >>",
                Deflated([2, 0, 80, 160, 15, 2, 90, 50, 5, 240]))]),
        ["stencil and soft mask"] = ("/XObject << /X 10 0 R /Y 11 0 R >>", "0 0 1 rg q 50 0 0 100 0 0 cm /X Do Q q 50 0 0 100 50 0 cm /Y Do Q",
            [Stream("/Type /XObject /Subtype /Image /Width {8} /Height {2} /ImageMask {true} /BitsPerComponent {1} /Decode [{1} {0}]", "\x0f\x33"),
             Stream("/Type /XObject /Subtype /Image /Width {1} /Height {1} /BitsPerComponent {8} /ColorSpace {/DeviceGray} /SMask 12 0 R", "\x40"),
             Stream("/Type /XObject /Subtype /Image /Width {2} /Height {1} /BitsPerComponent {8} /ColorSpace {/DeviceGray} /Decode [{1} {0}]", "\x10\x70")]),
        ["comment"] = ("/Font << >>", "",
            ["<< /Type /Annot /Subtype {/Square} /Rect [{10} {10} {90} {90}] /C [{1} {0} {0}] /IC [{0} {1} {0}] /CA {0.5} /F {4} /Contents {(A note)} /T {(Someone)} /BS << /W {8} /S {/S} >> >>"]),
        ["hidden comment"] = ("/Font << >>", "", ["<< /Type /Annot /Subtype {/Square} /Rect [10 10 90 90] /C [1 0 0] /F {2} >>"]),
    };

    public static TheoryData<string> Names => [.. Pages.Keys];

    [Theory]
    [MemberData(nameof(Names))]
    public void APage_LooksAndReadsTheSame_WhenItsValuesAreObjectsOfTheirOwn(string name)
    {
        var (text, pixels, notes) = Read(Build(name, separate: false));
        var (separateText, separatePixels, separateNotes) = Read(Build(name, separate: true));

        Assert.Equal(text, separateText);
        Assert.Equal(notes, separateNotes);
        Assert.True(pixels.AsSpan().SequenceEqual(separatePixels), "the page is drawn differently");
        // The page shows something, so this compares more than two blank pages.
        Assert.Equal(name == "hidden comment", pixels.AsSpan().IndexOfAnyExcept((byte)255) < 0);
    }

    [Fact]
    public void ATurnedPage_IsTurned_WhenItsRotationIsAnObjectOfItsOwn()
    {
        using var document = PdfDocument.Open(Build("form", separate: true, page: "/Rotate {90}"));

        Assert.Equal(90, document.GetPage(1).Rotation);
    }

    [Fact]
    public void Redaction_RemovesTheText_OfAFormWhoseTypeIsAnObjectOfItsOwn()
    {
        using var document = PdfDocument.Open(Build("form", separate: true));

        document.RedactText("Secretword", RedactionOptions.Default);

        Assert.Empty(SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), "Secretword"));
    }

    private static (string Text, byte[] Pixels, string Notes) Read(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        var page = document.GetPage(1);
        using var bitmap = new SkiaRenderer().RenderPage(page, new RenderOptions { Dpi = 72 });
        return (string.Join(" ", page.Letters.Select(l => $"{l.Value}{l.GlyphRectangle.Left:F2}-{l.GlyphRectangle.Right:F2}")),
            bitmap.GetPixelSpan().ToArray(),
            string.Join(" ", page.GetAnnotations().Select(a => $"{a.Subtype} {a.Contents} {a.Author} {a.Flags} {a.Rect}")));
    }

    private static byte[] Build(string name, bool separate, string page = "")
    {
        var (resources, content, objects) = Pages[name];
        var annotations = name.EndsWith("comment", StringComparison.Ordinal) ? "/Annots [10 0 R]" : "";
        var bodies = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 4 0 R /Resources << {resources} >> {annotations} {page} >>",
            Stream("", content),
        };
        while (bodies.Count < 9)
            bodies.Add("null");
        bodies.AddRange(objects);
        var values = new List<string>();
        var first = bodies.Count + 1;
        string Place(string value)
        {
            if (!separate)
                return value;
            values.Add(value);
            return $"{first + values.Count - 1} 0 R";
        }
        for (var i = 0; i < bodies.Count; i++)
        {
            var streamAt = bodies[i].IndexOf("stream\n", StringComparison.Ordinal);
            var dictionary = streamAt < 0 ? bodies[i] : bodies[i][..streamAt];
            // The innermost braces first, because a dictionary in braces has values in braces.
            while (Value().Match(dictionary) is { Success: true } match)
                dictionary = dictionary[..match.Index] + Place(match.Groups[1].Value) + dictionary[(match.Index + match.Length)..];
            bodies[i] = streamAt < 0 ? dictionary : dictionary + bodies[i][streamAt..];
        }
        bodies.AddRange(values);
        return RawPdf.FromObjects(bodies);
    }

    private static string Stream(string entries, string data) => $"<< {entries} /Length {data.Length} >>\nstream\n{data}\nendstream";

    private static string Deflated(byte[] data)
    {
        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(data);
        return Encoding.Latin1.GetString(packed.ToArray());
    }

    [GeneratedRegex(@"\{([^{}]*)\}")]
    private static partial Regex Value();
}
