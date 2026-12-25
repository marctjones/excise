using System.IO.Compression;
using System.Text;
using AwesomeAssertions;
using AwesomeAssertions.Execution;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.ReferenceTools;
using Excise.Rendering.Paper;
using Excise.Rendering.Verification;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Paper;

/// <summary>
/// #2374, #2715: the print file for macOS and Linux. It holds each page as Excise draws it, and nothing a
/// reader of the page could not see. What is in the file is judged by mutool, not by Excise.
/// </summary>
[Trait("Kind", "Oracle")]
public sealed class PaperPdfTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("excise-paper-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void TextNobodyCanSee_IsNotInTheFile()
    {
        RequireMutool();
        var original = Pdf("""
            BT /F1 14 Tf 72 700 Td (Plain words) Tj ET
            BT /F1 14 Tf 72 650 Td (Covered secret) Tj ET
            0 g 70 645 200 20 re f
            1 g BT /F1 14 Tf 72 500 Td (White secret) Tj ET
            0 g BT /F1 14 Tf 3 Tr 72 450 Td (Invisible secret) Tj 0 Tr ET
            BT /F1 14 Tf 700 400 Td (Outside secret) Tj ET
            q 72 300 5 5 re W n BT /F1 14 Tf 72 280 Td (Clipped secret) Tj ET Q
            /OC /Off BDC BT /F1 14 Tf 72 250 Td (Layer secret) Tj ET EMC
            BT /F1 14 Tf 72 200 Td (Marked words) Tj ET
            q /See gs 1 1 0 rg 70 195 200 20 re f Q
            """);
        MutoolText(original).Should().Contain("Covered secret").And.Contain("Invisible secret", "the document holds them");

        var (file, page) = Write(original);

        var text = MutoolText(file);
        using var scope = new AssertionScope();
        text.Should().Contain("Plain words").And.Contain("Marked words", "a see-through marker hides nothing");
        text.Should().NotContain("secret");
        page.PictureShare.Should().BeLessThan(0.01, "only the places of the hidden words are pictures, of what shows there");
    }

    /// <summary>Whether to look for hidden text is decided first, because looking takes most of the time.</summary>
    [Theory]
    [InlineData("BT /F1 14 Tf 72 700 Td (words) Tj ET", false)]
    [InlineData("BT /F1 14 Tf 72 700 Td (underlined) Tj ET 0.5 w 72 698 m 160 698 l S", false)]
    [InlineData("BT /F1 14 Tf 72 700 Td (covered) Tj ET 72 695 90 20 re f", true)]
    [InlineData("72 695 90 20 re f BT /F1 14 Tf 72 700 Td (black on black) Tj ET", true)]
    [InlineData("1 g BT /F1 14 Tf 72 700 Td (white) Tj ET", true)]
    [InlineData("BT /F1 14 Tf 600 700 Td (over the edge) Tj ET", true)]
    [InlineData("q 72 695 20 20 re W n BT /F1 14 Tf 72 700 Td (clipped) Tj ET Q", true)]
    [InlineData("BT /F1 14 Tf 72 700 Td (under a blend) Tj ET /Multiply gs 0 g 72 695 90 20 re f", true)]
    [InlineData("BT /F1 14 Tf 72 700 Td (under a picture) Tj ET q 90 0 0 20 72 695 cm /Photo Do Q", true)]
    public void TextIsLookedAt_WheneverSomethingMightHideIt(string content, bool looks)
    {
        using var document = PdfDocument.Open(Pdf(content));
        using var page = new SkiaRenderer().CollectForPaper(
            document.GetPage(1), new RenderOptions { Dpi = 600, PrintIntent = true }, default);

        PaperPageFilter.MayHideText(page).Should().Be(looks);
    }

    [Fact]
    public void ThePartOfAPictureThatIsCovered_IsNotInTheFile()
    {
        // Left half red under a black box, right half green.
        var (file, _) = Write(Pdf("""
            q 200 0 0 100 72 500 cm /Photo Do Q
            0 g 72 500 100 100 re f
            """));

        var colours = PictureColours(file);

        colours.Should().Contain((0, 200, 0), "the right half shows");
        colours.Count(colour => colour == (200, 0, 0)).Should().BeLessThanOrEqualTo(
            20, "the left half is covered; only the column beside the right half stays, for smooth edges");
    }

    [Fact]
    public void ThePartOfAPictureThatItsMaskHides_IsNotInTheFile()
    {
        var (file, _) = Write(Pdf("q 200 0 0 100 72 500 cm /Masked Do Q"));

        var colours = PictureColours(file);

        colours.Should().Contain((0, 200, 0));
        colours.Should().NotContain((200, 0, 0), "the mask hides the left half");
    }

    [Theory]
    [InlineData("shapes", "0.8 0.1 0.1 rg 100 500 m 300 700 400 300 500 600 c f 5 w 0 0 1 RG [20 10] 0 d 80 200 m 500 400 l S")]
    [InlineData("text", "BT /F1 40 Tf 72 600 Td (Sharp words) Tj 1 Tr 2 w 0 -80 Td (Outlined) Tj ET")]
    [InlineData("see-through", "0 0.6 0 rg 100 300 300 300 re f /See gs 0.9 0 0 rg 200 200 300 300 re f")]
    [InlineData("see-through group", "0 0.6 0 rg 100 300 300 300 re f /See gs /Group Do")]
    [InlineData("blending", "0 0.6 0 rg 100 300 300 300 re f /Multiply gs 0.9 0.5 0 rg 200 200 300 300 re f")]
    [InlineData("gradient", "q 100 200 400 400 re W n /Fade sh Q")]
    [InlineData("pictures", "q 200 0 0 100 72 500 cm /Photo Do Q q 200 100 -100 200 300 200 cm /Masked Do Q")]
    public void AnotherProgramDrawsTheFile_AsExciseDrawsThePage(string what, string content)
    {
        RequireMutool();
        var original = Pdf(content);

        var (file, page) = Write(original);

        using var document = PdfDocument.Open(original);
        using var ours = new SkiaRenderer().RenderPage(document.GetPage(1), new RenderOptions { Dpi = 100, PrintIntent = true });
        using var theirs = MutoolReferenceRenderer.RenderPage(Save(file), 1, 100);
        page.Problem.Should().BeNull();
        ours.Pixels.Distinct().Count().Should().BeGreaterThan(1, $"the page shows {what}");
        theirs.Should().NotBeNull();
        ShareOfDifferentPixels(ours, theirs!).Should().BeLessThan(0.003, $"{what} look the same");
    }

    [Fact]
    public void WhatShapesCannotExpress_IsAPictureOfJustThatArea()
    {
        RequireMutool();
        var (file, page) = Write(Pdf("""
            BT /F1 14 Tf 72 700 Td (Plain words) Tj ET
            /Multiply gs 0.9 0.5 0 rg 100 100 100 100 re f
            """));

        page.PictureShare.Should().BeInRange(0.01, 0.05);
        MutoolText(file).Should().Contain("Plain words");
    }

    [Theory]
    [InlineData("Off", "ON", true)] // off on screen, on paper
    [InlineData("On", "OFF", false)]
    public void ALayerFollowsItsPrintSetting(string layer, string printState, bool shows)
    {
        RequireMutool();
        var pdf = Pdf($"/OC /{layer} BDC BT /F1 14 Tf 72 700 Td (Layer words) Tj ET EMC", printState);

        MutoolText(Write(pdf).File).Contains("Layer words").Should().Be(shows);
    }

    [Fact]
    public void AWholePageAsAPicture_HasNoText()
    {
        RequireMutool();
        var (file, page) = Write(Pdf("BT /F1 14 Tf 72 700 Td (Plain words) Tj ET"), asPictures: true);

        page.PictureShare.Should().Be(1);
        MutoolText(file).Trim().Should().BeEmpty();
    }

    [Fact]
    public void PagesKeepTheirSizeAndTurn()
    {
        using var turned = PdfDocument.Open(Pdf("BT /F1 14 Tf 72 700 Td (Plain words) Tj ET", rotate: 90));
        using var output = new MemoryStream();
        PaperPdf.Write(turned, output);

        using var file = PdfDocument.Open(output.ToArray());

        file.GetPage(1).VisualWidth.Should().BeApproximately(792, 0.01);
        file.GetPage(1).VisualHeight.Should().BeApproximately(612, 0.01);
    }

    private static (byte[] File, PaperPageReport Page) Write(byte[] pdf, bool asPictures = false)
    {
        using var document = PdfDocument.Open(pdf);
        using var output = new MemoryStream();
        var pages = PaperPdf.Write(document, output, asPictures);
        return (output.ToArray(), pages.Should().ContainSingle().Subject);
    }

    private static void RequireMutool() =>
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");

    private string MutoolText(byte[] pdf) => MutoolTextExtractor.ExtractPage(Save(pdf), 1) ?? "";

    private string Save(byte[] pdf)
    {
        var path = Path.Combine(_folder, $"{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, pdf);
        return path;
    }

    private static List<(int, int, int)> PictureColours(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        var resources = (PdfDictionary)document.Resolve(document.GetPage(1).Dictionary.GetOptional("Resources")!);
        var pictures = (PdfDictionary)document.Resolve(resources.GetOptional("XObject")!);
        var colours = new List<(int, int, int)>();
        foreach (var picture in pictures.Values.Select(document.Resolve).OfType<PdfStream>())
        {
            var samples = picture.DecodedDataOrEmpty;
            for (var i = 0; i + 2 < samples.Length; i += 3)
                colours.Add((samples[i], samples[i + 1], samples[i + 2]));
        }
        return colours;
    }

    private static double ShareOfDifferentPixels(SKBitmap a, SKBitmap b)
    {
        int width = Math.Min(a.Width, b.Width), height = Math.Min(a.Height, b.Height), different = 0;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                SKColor p = a.GetPixel(x, y), q = b.GetPixel(x, y);
                // Edges are smoothed differently by each program.
                if (Math.Max(Math.Abs(p.Red - q.Red), Math.Max(Math.Abs(p.Green - q.Green), Math.Abs(p.Blue - q.Blue))) > 80)
                    different++;
            }
        }
        return (double)different / (width * height);
    }

    private static byte[] Pdf(string content, string? printState = null, int rotate = 0)
    {
        // 40 by 20 pixels, the left half red and the right half green.
        var photo = new byte[40 * 20 * 3];
        var mask = new byte[40 * 20];
        for (var i = 0; i < mask.Length; i++)
        {
            var isLeft = i % 40 < 20;
            photo[(i * 3) + (isLeft ? 0 : 1)] = 200;
            mask[i] = isLeft ? (byte)0 : (byte)255;
        }

        var usage = printState == null ? "" : $"/Usage << /Print << /PrintState /{printState} >> >>";
        var application = printState == null ? "" : "/AS [<< /Event /Print /Category [/Print] /OCGs [8 0 R 9 0 R] >>]";
        const string Picture = "/Type /XObject /Subtype /Image /Width 40 /Height 20 /BitsPerComponent 8";
        var objects = new[]
        {
            Ascii($"<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [8 0 R 9 0 R] /D << /OFF [9 0 R] {application} >> >> >>"),
            Ascii("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            Ascii($"""
                << /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Rotate {rotate} /Contents 4 0 R /Resources <<
                /Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >>
                /XObject << /Photo 5 0 R /Masked 6 0 R /Group 10 0 R >>
                /ExtGState << /See << /ca 0.4 >> /Multiply << /BM /Multiply >> >>
                /Shading << /Fade << /ShadingType 2 /ColorSpace /DeviceRGB /Coords [100 200 500 600] /Extend [true true]
                /Function << /FunctionType 2 /Domain [0 1] /C0 [1 0 0] /C1 [0 0 1] /N 1 >> >> >>
                /Properties << /On 8 0 R /Off 9 0 R >> >> >>
                """),
            Stream("", Encoding.ASCII.GetBytes(content)),
            Stream($"{Picture} /ColorSpace /DeviceRGB", photo),
            Stream($"{Picture} /ColorSpace /DeviceRGB /SMask 7 0 R", photo),
            Stream($"{Picture} /ColorSpace /DeviceGray", mask),
            Ascii($"<< /Type /OCG /Name (Shown) {usage} >>"),
            Ascii($"<< /Type /OCG /Name (Hidden) {usage} >>"),
            Stream(
                "/Type /XObject /Subtype /Form /BBox [0 0 612 792] /Group << /S /Transparency /CS /DeviceRGB >>",
                Encoding.ASCII.GetBytes("0.9 0 0 rg 200 200 300 300 re f 0 0 0.9 rg 300 100 100 300 re f")),
        };

        using var file = new MemoryStream();
        file.Write(Ascii("%PDF-1.7\n"));
        var offsets = new List<long>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(file.Position);
            file.Write(Ascii($"{i + 1} 0 obj\n"));
            file.Write(objects[i]);
            file.Write(Ascii("\nendobj\n"));
        }
        var start = file.Position;
        file.Write(Ascii($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n"));
        foreach (var offset in offsets)
            file.Write(Ascii($"{offset:D10} 00000 n \n"));
        file.Write(Ascii($"trailer << /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{start}\n%%EOF\n"));
        return file.ToArray();
    }

    private static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);

    private static byte[] Stream(string entries, byte[] data)
    {
        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.Fastest, leaveOpen: true))
            zlib.Write(data);
        return [.. Ascii($"<< {entries} /Filter /FlateDecode /Length {packed.Length} >>\nstream\n"), .. packed.ToArray(), .. Ascii("\nendstream")];
    }
}
