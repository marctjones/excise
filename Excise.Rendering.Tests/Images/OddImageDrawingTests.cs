using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Objects.Filters;
using Excise.Objects.Primitives;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Images;

/// <summary>Images from real files that other PDF tools drew better than Excise did.</summary>
[Trait("Kind", "Unit")]
public class OddImageDrawingTests
{
    /// <summary>
    /// A /Mask without /ImageMask true is a picture: its white shows the image. MuPDF, PDFium, Poppler and pdf.js agree.
    /// </summary>
    [Theory]
    [InlineData("", 0xF0, true)]
    [InlineData("", 0x0F, false)]
    [InlineData("/ImageMask true", 0xF0, false)]
    [InlineData("/ImageMask true", 0x0F, true)]
    public void AMask_ShowsTheImageWhereItSays(string entry, byte row, bool leftIsShown)
    {
        var pdf = WithImage("/Width 1 /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceGray /Mask 8 0 R", [0]);
        pdf.SetStream(8, $"/Type /XObject /Subtype /Image /Width 8 /Height 1 /BitsPerComponent 1 {entry}"
            + (entry.Length == 0 ? " /ColorSpace /DeviceGray" : ""), [row]);

        using var page = Render(pdf);

        IsDark(page, 20, 50).Should().Be(leftIsShown);
        IsDark(page, 80, 50).Should().Be(!leftIsShown);
    }

    /// <summary>The rows before the damage are drawn, and the rest is left white.</summary>
    [Fact]
    public void AnImageWithDamagedData_ShowsItsFirstRows()
    {
        var samples = new byte[200 * 200];
        for (var i = 0; i < samples.Length; i++)
            samples[i] = (byte)(i * 7919 % 97 / 4); // dark, and not one long run
        var data = BasicStreamFilters.EncodeFlate(samples);
        data.AsSpan(data.Length / 2).Fill(0xFF);

        using var page = Render(WithImage(
            "/Width 200 /Height 200 /BitsPerComponent 8 /ColorSpace /DeviceGray /Filter /FlateDecode", data));

        IsDark(page, 50, 5).Should().BeTrue("the first rows are whole");
        IsDark(page, 50, 97).Should().BeFalse("the last rows are lost");
    }

    /// <summary>
    /// A transfer function may be a palette in disguise, so neighbours must not be averaged before it: here 2 is
    /// white and 3 is black. TR2 wins over TR, and a name switches it off.
    /// </summary>
    [Theory]
    [InlineData("/TR 9 0 R", true)]
    [InlineData("/TR [9 0 R 9 0 R 9 0 R 9 0 R]", true)]
    [InlineData("/TR 9 0 R /TR2 /Default", false)]
    [InlineData("/TR /Identity", false)]
    public void ATransferFunction_ChangesPicturesAndColors(string entries, bool isChanged)
    {
        var samples = new byte[200 * 200];
        Array.Fill(samples, (byte)2);
        var pdf = WithImage("/Width 200 /Height 200 /BitsPerComponent 8 /ColorSpace /DeviceGray", samples);
        pdf.Set(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << /XObject << /X 7 0 R >> "
            + $"/ExtGState << /G << {entries} >> >> >> /Contents 5 0 R >>");
        pdf.SetStream(5, "", "/G gs 0.0079 g 50 0 50 100 re f 50 0 0 100 0 0 cm /X Do");
        var table = new byte[256];
        table[2] = 255;
        pdf.SetStream(9, "/FunctionType 0 /Domain [0 1] /Range [0 1] /Size [256] /BitsPerSample 8", table);

        using var page = Render(pdf);

        IsDark(page, 25, 50).Should().Be(!isChanged);
        IsDark(page, 75, 50).Should().Be(!isChanged);
    }

    /// <summary>
    /// Every stream is an object of its own (§7.3.8.1). A picture inside its resources is drawn all the same, as
    /// Poppler and pdf.js do, and a saved copy holds it in the valid way.
    /// </summary>
    [Fact]
    public void APictureInsideTheResources_IsDrawnAndSaved()
    {
        var data = RawPdf.Text(BasicStreamFilters.EncodeFlate([0]));
        var pdf = new RawPdf();
        pdf.Set(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 5 0 R /Resources << /XObject << /X "
            + RawPdf.Stream(data, "/Type /XObject /Subtype /Image /Width 1 /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceGray /Filter /FlateDecode")
            + " >> >> >>");
        pdf.SetStream(5, "", "100 0 0 100 0 0 cm /X Do");
        using (var page = Render(pdf))
            IsDark(page, 50, 50).Should().BeTrue();

        using var document = PdfDocument.Open(pdf.Build());
        using var saved = PdfDocument.Open(document.SaveToBytes());
        saved.GetPage(1).Dictionary.ResolveDictionary(saved, "Resources")!.ResolveDictionary(saved, "XObject")!
            .GetOptional("X").Should().BeOfType<Excise.Objects.Primitives.PdfReference>();
        using var again = new SkiaRenderer().RenderPage(saved.GetPage(1), new RenderOptions { Dpi = 72 });
        IsDark(again, 50, 50).Should().BeTrue();
    }

    /// <summary>A stencil's /Decode is [0 1] or [1 0], so its first number is enough.</summary>
    [Theory]
    [InlineData("[1]", false)]
    [InlineData("[1 0]", false)]
    [InlineData("[0]", true)]
    [InlineData("[]", true)]
    public void AStencilWithHalfADecodeArray_FollowsItsFirstNumber(string decode, bool paintsZero)
    {
        using var page = Render(WithImage($"/Width 1 /Height 1 /BitsPerComponent 1 /ImageMask true /Decode {decode}", [0]));

        IsDark(page, 50, 50).Should().Be(paintsZero);
    }

    /// <summary>
    /// The numbers of a path in damaged data run together. What they give is a blot over the page, so the path is
    /// left out. One odd number, which some programs write, is not enough.
    /// </summary>
    [Theory]
    [InlineData("0 0 m 1.2.3 90 l 14.201213.2745 90 l 3.3920..27 5 l 90 90 l 90 0 l f", false)]
    [InlineData("0 0 m 0 90 l 90 90 l 90 0 l 1.2.3 0 l f", true)]
    public void APathOfGarbledNumbers_IsLeftOut(string path, bool isDrawn)
    {
        var pdf = WithImage("/Width 1 /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceGray", [0]);
        pdf.SetStream(5, "", path);

        using var page = Render(pdf);

        IsDark(page, 80, 50).Should().Be(isDrawn);
    }

    /// <summary>A path of one point is a dot when the line ends are round, dashed or not, and nothing when they are square (§8.5.3.2).</summary>
    [Theory]
    [InlineData("1 J 50 50 m 50 50 l S", true)]
    [InlineData("1 J [10 15] 0 d 50 50 m 50 50 l S", true)]
    [InlineData("1 J [10 15] 0 d 50 50 m h S", true)]
    [InlineData("2 J 50 50 m 50 50 l S", false)]
    [InlineData("2 J 50 50 m h S", false)]
    [InlineData("2 J [10 15] 0 d 50 50 m 50 50 l S", false)]
    [InlineData("2 J 45 50 m 55 50 l S", true)]
    public void APathOfOnePoint_IsADotOnlyWithRoundEnds(string path, bool isDrawn)
    {
        var pdf = WithImage("/Width 1 /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceGray", [0]);
        pdf.SetStream(5, "", "20 w " + path + " 2 w 10 10 m 30 10 l S");

        using var page = Render(pdf);

        IsDark(page, 50, 50).Should().Be(isDrawn);
        IsDark(page, 20, 90).Should().BeTrue("the next line is drawn as before");
    }

    /// <summary>With stroke adjustment a line under a pixel is one full pixel wide, slanted or not.</summary>
    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    public void AThinSlantedLine_IsDarkWithStrokeAdjustment(string adjusts, bool isDark)
    {
        var pdf = WithImage("/Width 1 /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceGray", [0]);
        pdf.Set(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] "
            + $"/Resources << /ExtGState << /G << /SA {adjusts} >> >> >> /Contents 5 0 R >>");
        pdf.SetStream(5, "", "/G gs 0.1 w 0 0 m 100 100 l S");

        using var page = Render(pdf);

        Enumerable.Range(45, 10).Min(x => (int)page.GetPixel(x, 50).Red).Should().Match(v => v < 128 == isDark);
    }

    private static RawPdf WithImage(string entries, byte[] data)
    {
        var pdf = new RawPdf();
        pdf.Set(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << /XObject << /X 7 0 R >> >> /Contents 5 0 R >>");
        pdf.SetStream(5, "", "100 0 0 100 0 0 cm /X Do");
        pdf.SetStream(7, "/Type /XObject /Subtype /Image " + entries, data);
        return pdf;
    }

    private static SKBitmap Render(RawPdf pdf)
    {
        using var document = PdfDocument.Open(pdf.Build());
        return new SkiaRenderer().RenderPage(document.GetPage(1), new RenderOptions { Dpi = 72 });
    }

    private static bool IsDark(SKBitmap page, int x, int y) => page.GetPixel(x, y).Red < 128;
}
