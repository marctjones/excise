using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Renderer;

/// <summary>
/// The entries of a shading dictionary: any of them may be an indirect object (ISO 32000-2 §7.3.10), and
/// /BBox clips the shading however it is painted (§8.7.4.3, Table 77).
/// </summary>
[Trait("Kind", "Unit")]
public class ShadingDictionaryValueTests
{
    private const string Function = "/Function << /FunctionType 2 /Domain [0 1] /C0 [1 0 0] /C1 [0 0 1] /N 1 >>";

    private static readonly SKColor Green = new(0, 255, 0);

    // One triangle for type 4, a 2 x 2 lattice for type 5 and one square patch for types 6 and 7.
    private static readonly byte[] FreeFormTriangle =
        [0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 255, 0, 0, 0, 255, 0, 0, 255];

    private static readonly byte[] Lattice =
        [0, 0, 255, 0, 0, 255, 0, 0, 255, 0, 0, 255, 0, 0, 255, 255, 255, 255, 255, 0];

    private static readonly byte[] SquareEdge =
        [0, 0, 0, 0, 85, 0, 170, 0, 255, 85, 255, 170, 255, 255, 255, 255, 170, 255, 85, 255, 0, 170, 0, 85, 0];

    private static readonly byte[] SquareColors = [255, 0, 0, 0, 255, 0, 0, 0, 255, 255, 255, 0];
    private static readonly byte[] Coons = [.. SquareEdge, .. SquareColors];
    private static readonly byte[] Tensor = [.. SquareEdge, 85, 85, 85, 170, 170, 170, 170, 85, .. SquareColors];

    [Theory]
    [InlineData("/ShadingType 2 /Coords {0} /Extend {1} /BBox {2} " + Function,
        "[20 20 80 60]", "[true false]", "[10 10 90 70]")]
    [InlineData("/ShadingType 3 /Coords {0} /Extend [{1} {2}] " + Function,
        "[50 50 5 60 50 30]", "true", "true")]
    [InlineData("/ShadingType 1 /Matrix {0} /Domain {1} /BBox {2} /Function "
        + "<< /FunctionType 0 /Domain [0 1 0 1] >>",
        "[80 0 0 80 10 10]", "[0 1 0 0.5]", "[20 20 70 45]")]
    public void IndirectEntries_PaintAsDirectOnes(string shading, params string[] values)
    {
        // The only two-input functions are streams, so type 1 gets its function as an object of its own.
        var stream = shading.Contains("/ShadingType 1") ? new byte[] { 255, 0, 0, 0, 255, 0, 0, 0, 255, 255, 255, 0 } : null;
        AssertSameWhenIndirect(shading, stream, values);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public void IndirectDecode_PaintsAsADirectOne(int type)
    {
        var (entries, data) = Mesh(type);
        AssertSameWhenIndirect(entries + " /Decode {0}", data, "[10 90 10 90 0 1 0 0.5 0.25 1]");
        AssertSameWhenIndirect(entries + " /Decode [10 90 10 90 0 1 0 {0} {1} 1]", data, "0.5", "0.25");
    }

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public void BBoxOfAMesh_ClipsAPatternFillAsItClipsSh(int type)
    {
        var (entries, data) = Mesh(type);
        var pdf = CreatePdf(entries + " /Decode [0 100 0 100 0 1 0 1 0 1] /BBox [10 10 40 40]", data, indirect: false, []);

        foreach (var pattern in new[] { false, true })
        {
            using var bitmap = Render(pdf, pattern);
            bitmap.GetPixel(25, 75).Should().NotBe(SKColors.White, "the shading is painted inside its /BBox");
            bitmap.GetPixel(45, 75).Should().Be(SKColors.White, "nothing is painted outside the /BBox");
            bitmap.GetPixel(25, 55).Should().Be(SKColors.White, "nothing is painted outside the /BBox");
        }
    }

    [Fact]
    public void Background_FillsAroundAPattern_AndIsLeftOutBySh()
    {
        var pdf = CreatePdf(
            "/ShadingType 2 /Coords [40 0 60 0] /BBox [0 20 100 100] /Background [0 1 0] " + Function,
            null, indirect: false, []);

        using var pattern = Render(pdf, pattern: true);
        pattern.GetPixel(10, 50).Should().Be(Green, "the axis is not extended there");
        pattern.GetPixel(50, 90).Should().Be(Green, "/BBox limits the shading, not its background");
        pattern.GetPixel(50, 50).Green.Should().Be(0, "the shading covers its background");

        using var sh = Render(pdf, pattern: false);
        sh.GetPixel(10, 50).Should().Be(SKColors.White);
    }

    private static (string Entries, byte[] Data) Mesh(int type)
    {
        const string bits = " /BitsPerCoordinate 8 /BitsPerComponent 8 /BitsPerFlag 8";
        return type switch
        {
            4 => ("/ShadingType 4" + bits, FreeFormTriangle),
            5 => ("/ShadingType 5 /VerticesPerRow 2" + bits, Lattice),
            6 => ("/ShadingType 6" + bits, Coons),
            _ => ("/ShadingType 7" + bits, Tensor),
        };
    }

    private static void AssertSameWhenIndirect(string shading, byte[]? stream, params string[] values)
    {
        foreach (var pattern in new[] { false, true })
        {
            using var direct = Render(CreatePdf(shading, stream, indirect: false, values), pattern);
            using var indirect = Render(CreatePdf(shading, stream, indirect: true, values), pattern);
            direct.Pixels.Should().Contain(p => p != SKColors.White, "the shading must paint something");
            indirect.Bytes.Should().Equal(direct.Bytes);
        }
    }

    private static SKBitmap Render(byte[] pdf, bool pattern)
    {
        using var doc = PdfDocument.Open(pdf);
        return new SkiaRenderer().RenderPage(doc.GetPage(pattern ? 2 : 1), new RenderOptions { Dpi = 72 });
    }

    // Page 1 paints the shading with sh, page 2 through a pattern.
    private static byte[] CreatePdf(string shading, byte[]? stream, bool indirect, string[] values)
    {
        const string function = "<< /FunctionType 0 /Domain [0 1 0 1] >>";
        const string resources = "/Resources << /Shading << /S 7 0 R >> /Pattern << /P 6 0 R >> >>";
        var objects = new List<byte[]>
        {
            Ascii("<< /Type /Catalog /Pages 2 0 R >>"),
            Ascii("<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>"),
            Ascii($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 5 0 R {resources} >>"),
            Ascii($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 8 0 R {resources} >>"),
            Stream("", Ascii("/S sh")),
            Ascii("<< /PatternType 2 /Shading 7 0 R >>"),
        };
        var firstValue = 9 + (shading.Contains(function) ? 1 : 0);
        var written = values.Select((v, i) => indirect ? $"{firstValue + i} 0 R" : v).ToArray<object>();
        var entries = "/ColorSpace /DeviceRGB " + string.Format(null, shading.Replace(function, "9 0 R"), written);
        objects.Add(firstValue == 9 && stream != null ? Stream(entries, stream) : Ascii($"<< {entries} >>"));
        objects.Add(Stream("", Ascii("/Pattern cs /P scn 0 0 100 100 re f")));
        if (firstValue == 10)
        {
            objects.Add(Stream(
                "/FunctionType 0 /Domain [0 1 0 1] /Range [0 1 0 1 0 1] /Size [2 2] /BitsPerSample 8", stream!));
        }

        objects.AddRange(values.Select(Ascii));

        using var pdf = new MemoryStream();
        var offsets = new List<long>();
        pdf.Write(Ascii("%PDF-1.7\n"));
        foreach (var body in objects)
        {
            offsets.Add(pdf.Position);
            pdf.Write(Ascii($"{offsets.Count} 0 obj\n"));
            pdf.Write(body);
            pdf.Write(Ascii("\nendobj\n"));
        }

        var start = pdf.Position;
        pdf.Write(Ascii($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n"));
        foreach (var offset in offsets)
            pdf.Write(Ascii($"{offset:D10} 00000 n \n"));
        pdf.Write(Ascii($"trailer << /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{start}\n%%EOF"));
        return pdf.ToArray();
    }

    private static byte[] Stream(string entries, byte[] data)
        => [.. Ascii($"<< {entries} /Length {data.Length} >>\nstream\n"), .. data, .. Ascii("\nendstream")];

    private static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);
}
