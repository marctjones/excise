using AwesomeAssertions;
using Excise.Core.Document;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Renderer;

/// <summary>Drawing at any scale, and exact pixels of a page (#2780).</summary>
[Trait("Kind", "Unit")]
public class ScaleAndPixelRectTests
{
    [Theory]
    [InlineData(1.0, 612, 792)]
    [InlineData(2.6667, 1633, 2113)]
    [InlineData(0.31, 190, 246)]
    [InlineData(0.01, 7, 8)]
    public void Scale_GivesTheSizeThatNoWholeDpiGives(double scale, int width, int height)
    {
        using var document = PdfDocument.CreateNew();
        document.Pages.AddBlank(612, 792);

        using var bitmap = new SkiaRenderer().RenderPage(document.GetPage(1), new RenderOptions { Scale = scale });

        (bitmap.Width, bitmap.Height).Should().Be((width, height));
    }

    [Fact]
    public void Scale_DrawsWhatTheSameDpiDraws()
    {
        using var document = OpenSample("usgs-fs-2020-3001-north-slope-oil-gas-assessment.pdf");

        using var byDpi = new SkiaRenderer().RenderPage(document.GetPage(2), new RenderOptions { Dpi = 108 });
        using var byScale = new SkiaRenderer().RenderPage(document.GetPage(2), new RenderOptions { Scale = 1.5 });

        DifferentPixels(byDpi, byScale, SKPointI.Empty).Should().Be(0);
    }

    [Theory]
    [InlineData("usgs-fs-2020-3001-north-slope-oil-gas-assessment.pdf", 1, 0)]
    [InlineData("usgs-fs-2020-3001-north-slope-oil-gas-assessment.pdf", 2, 90)]
    [InlineData("multilingual-noto-cjk.pdf", 1, 0)]
    [InlineData("birth-certificate-request-scrambled.pdf", 1, 270)]
    public void PixelRect_DrawsThatPartOfTheWholePage(string file, int pageNumber, int rotation)
    {
        using var document = OpenSample(file);
        var page = document.GetPage(pageNumber);
        page.Rotation = rotation;
        var options = new RenderOptions { Scale = 1.2345 };
        using var whole = new SkiaRenderer().RenderPage(page, options);

        int different = 0;
        for (var top = 0; top < whole.Height; top += 400)
        {
            for (var left = 0; left < whole.Width; left += 400)
            {
                using var tile = new SkiaRenderer().RenderPage(
                    page, options with { PixelRect = SKRectI.Create(left, top, 400, 400) });
                (tile.Width, tile.Height).Should().Be((400, 400));
                different += DifferentPixels(whole, tile, new SKPointI(left, top));
            }
        }

        // Skia rounds a glyph's or a small dot's place from the canvas origin, so a few edge pixels differ.
        // A dense rotated map (USGS page 2) reaches just under 1%.
        (different / (double)(whole.Width * whole.Height)).Should().BeLessThan(0.01);
    }

    [Fact]
    public void PixelRect_PastThePage_IsBackground()
    {
        using var document = PdfDocument.CreateNew();
        var page = document.Pages.AddBlank(100, 100);
        page.SetContentStreamBytes("0 0 1 rg -50 -50 300 300 re f"u8.ToArray());

        using var tile = new SkiaRenderer().RenderPage(
            page, new RenderOptions { Scale = 1, PixelRect = SKRectI.Create(90, -10, 20, 20) });

        tile.GetPixel(5, 5).Should().Be(SKColors.White);
        tile.GetPixel(9, 10).Should().Be(SKColors.Blue);
        tile.GetPixel(10, 10).Should().Be(SKColors.White);
    }

    [Fact]
    public void PixelRect_WithClipRect_IsRefused()
    {
        using var document = PdfDocument.CreateNew();
        var page = document.Pages.AddBlank();

        var render = () => new SkiaRenderer().RenderPage(page, new RenderOptions
        {
            ClipRect = new SKRect(0, 0, 10, 10),
            PixelRect = SKRectI.Create(0, 0, 10, 10),
        });

        render.Should().Throw<ArgumentException>();
    }

    /// <summary>How many pixels of <paramref name="tile"/> are not as in <paramref name="whole"/>, or not white past it.</summary>
    private static int DifferentPixels(SKBitmap whole, SKBitmap tile, SKPointI offset)
    {
        var (wholePixels, tilePixels) = (whole.Pixels, tile.Pixels);
        int different = 0;
        for (var y = 0; y < tile.Height; y++)
        {
            for (var x = 0; x < tile.Width; x++)
            {
                int wx = x + offset.X, wy = y + offset.Y;
                var expected = wx < whole.Width && wy < whole.Height ? wholePixels[wy * whole.Width + wx] : SKColors.White;
                if (tilePixels[y * tile.Width + x] != expected)
                    different++;
            }
        }
        return different;
    }

    private static PdfDocument OpenSample(string file) =>
        PdfDocument.Open(TestRepoLayout.FindFile("test-pdfs", "sample-pdfs", file)!);
}
