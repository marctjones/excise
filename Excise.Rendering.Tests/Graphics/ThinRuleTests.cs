using AwesomeAssertions;
using Excise.Core.Document;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Graphics;

/// <summary>
/// #2595: rules and borders thinner than a pixel stay visible, on one row or column of
/// pixels (ISO 32000-2 §10.6), as Poppler and Apple's renderer draw them.
/// </summary>
[Trait("Kind", "Unit")]
public sealed class ThinRuleTests
{
    [Theory]
    [InlineData("0.25 w 10 49.9 m 90 49.9 l S")]
    [InlineData("0.25 w 10 50 m 90 50 l S")]
    [InlineData("0.25 w 10 20 80 30 re S")]
    [InlineData("0.25 w 1 g 10 20 80 30 re B")]
    [InlineData("0 1 -1 0 0 0 cm 0.25 w 50 -90 m 50 -10 l S")]
    public void AThinStrokedLine_IsOneDarkRow(string content)
    {
        using var bmp = Render(content);
        var rows = Enumerable.Range(40, 20).Select(y => (int)bmp.GetPixel(50, y).Red).ToList();

        rows.Min().Should().BeLessThan(10);
        rows.Count(v => v < 250).Should().Be(1);
    }

    [Fact]
    public void AVeryThinStrokedLine_IsFainter()
    {
        using var bmp = Render("0.05 w 10 50 m 90 50 l S");

        Enumerable.Range(40, 20).Min(y => (int)bmp.GetPixel(50, y).Red).Should().BeInRange(150, 230);
    }

    [Theory]
    [InlineData("10 49.95 80 0.12 re f", 200, 235)]
    [InlineData("10 49.7 80 0.6 re f", 0, 10)]
    public void AThinFilledRule_IsOneRow_AsDarkAsItIsThick(string content, int darkest, int lightest)
    {
        using var bmp = Render(content);
        var rows = Enumerable.Range(40, 20).Select(y => (int)bmp.GetPixel(50, y).Red).ToList();

        rows.Min().Should().BeInRange(darkest, lightest);
        rows.Count(v => v < 250).Should().Be(1);
    }

    [Fact]
    public void ASlantedLine_KeepsItsTrueWidth()
    {
        using var bmp = Render("0.25 w 10 10 m 90 60 l S");

        Enumerable.Range(0, 100).Min(y => (int)bmp.GetPixel(50, y).Red).Should().BeGreaterThan(150);
    }

    private static SKBitmap Render(string content)
    {
        using var doc = PdfDocument.Open(RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 4 0 R /Resources << >> >>",
            RawPdf.Stream(content),
        ]));
        return new SkiaRenderer().RenderPage(doc.GetPage(1), new RenderOptions { Dpi = 72 });
    }
}
