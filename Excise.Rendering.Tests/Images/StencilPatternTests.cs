using AwesomeAssertions;
using Excise.Core.Document;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Images;

/// <summary>#2934: a stencil picture painted with a pattern is one object, cut out sharply and laid on the page once.</summary>
[Trait("Kind", "Unit")]
public sealed class StencilPatternTests
{
    private const string OnRgb = "";
    private const string OnCmyk = " /Group << /S /Transparency /CS /DeviceCMYK >>";

    public static TheoryData<string, string> EveryPattern()
    {
        var cases = new TheoryData<string, string>();
        foreach (var page in new[] { OnRgb, OnCmyk })
        {
            foreach (var pattern in new[] { "Gradient", "Tiling", "CmykTiling" })
                cases.Add(page, pattern);
        }
        return cases;
    }

    [Theory]
    [MemberData(nameof(EveryPattern))]
    public void TheStencil_CutsThePatternSharply(string page, string pattern)
    {
        using var drawn = Draw(page, pattern, "/BM /Normal");

        // Two by two samples over 100 points: the upper left and lower right are painted, up to the middle.
        foreach (var (x, y) in new[] { (5, 5), (46, 46), (54, 54), (95, 95) })
            IsPainted(drawn, x, y).Should().BeTrue($"({x},{y}) is painted");
        foreach (var (x, y) in new[] { (95, 5), (54, 46), (46, 54), (5, 95) })
            IsPainted(drawn, x, y).Should().BeFalse($"({x},{y}) is not");
    }

    [Theory]
    [MemberData(nameof(EveryPattern))]
    public void Opacity_CountsOnce(string page, string pattern)
    {
        using var solid = Draw(page, pattern, "/BM /Normal");
        using var half = Draw(page, pattern, "/ca 0.5");

        var (whole, pale) = (solid.GetPixel(20, 20), half.GetPixel(20, 20));
        ((int)pale.Green).Should().BeCloseTo((whole.Green + 255) / 2, 22);
        ((int)pale.Blue).Should().BeCloseTo((whole.Blue + 255) / 2, 22);
    }

    [Theory]
    [MemberData(nameof(EveryPattern))]
    public void TheBlendMode_MeetsWhatIsUnderIt(string page, string pattern)
    {
        using var drawn = Draw(page, pattern, "/BM /Multiply", under: "0 1 0 rg 0 0 100 100 re f");

        var pixel = drawn.GetPixel(20, 20);
        ((int)pixel.Red).Should().BeLessThan(90, "red times green is black");
        IsPainted(drawn, 80, 20).Should().BeTrue("the green under it stays");
        ((int)drawn.GetPixel(80, 20).Green).Should().BeGreaterThan(150);
    }

    private static bool IsPainted(SKBitmap page, int x, int y) => page.GetPixel(x, y) is var pixel && Math.Min(pixel.Green, pixel.Blue) < 200;

    private static SKBitmap Draw(string page, string pattern, string state, string under = "")
    {
        const string cell = "/PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 10 10] /XStep 10 /YStep 10 /Resources << >>";
        using var document = PdfDocument.Open(RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 100 100] >>",
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /XObject << /S 5 0 R >> /ExtGState << /G << " + state
                + " >> >> /Pattern << /Gradient 6 0 R /Tiling 7 0 R /CmykTiling 8 0 R >> >>" + page + " >>",
            RawPdf.Stream($"{under} /G gs /Pattern cs /{pattern} scn 100 0 0 100 0 0 cm /S Do"),
            RawPdf.Stream("4080>", "/Type /XObject /Subtype /Image /ImageMask true /BitsPerComponent 1 /Width 2 /Height 2 /Filter /ASCIIHexDecode"),
            "<< /PatternType 2 /Shading << /ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 0 100 0] /Extend [true true] "
                + "/Function << /FunctionType 2 /Domain [0 1] /N 1 /C0 [1 0 0] /C1 [0.9 0 0] >> >> >>",
            RawPdf.Stream("1 0 0 rg 0 0 10 10 re f", cell),
            RawPdf.Stream("0 1 1 0 k 0 0 10 10 re f", cell),
        ]));
        return new SkiaRenderer().RenderPage(document.GetPage(1), new RenderOptions { Dpi = 72 });
    }
}
