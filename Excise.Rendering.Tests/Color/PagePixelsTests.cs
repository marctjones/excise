using Excise.Core.ColorSpaces;
using Excise.Rendering.Paper;
using Excise.Rendering.Transparency;
using SkiaSharp;

namespace Excise.Rendering.Tests.Color;

[Trait("Kind", "Oracle")]
public sealed class PagePixelsTests
{
    private static readonly DeviceCmykColor Ink = new(0.2, 0.4, 0.6, 0.8);

    [Fact]
    public void OutsideACmykGroup_KeepsNoCopy()
    {
        using var bitmap = NewBitmap(3, 2);
        using var canvas = new SKCanvas(bitmap);
        using var pixels = NewPixels(canvas, bitmap, isGroup: false, keepsCmyk: false);

        Assert.False(pixels.KeepsCmyk);
        Assert.False(pixels.WritesDirectly);
        Assert.False(TryFill(pixels, 3, 2));
    }

    [Fact]
    public void DrawContained_TurnsDirectWritingOff_AlsoAfterAFailure()
    {
        using var bitmap = NewBitmap(3, 2);
        using var canvas = new SKCanvas(bitmap);
        using var pixels = NewPixels(canvas, bitmap, isGroup: false, keepsCmyk: true);
        var during = true;

        pixels.DrawContained(null, () => during = pixels.WritesDirectly);
        Assert.False(during);
        Assert.True(pixels.WritesDirectly);

        Assert.Throws<InvalidOperationException>(
            () => pixels.DrawContained(null, () => throw new InvalidOperationException("draw failed")));
        Assert.True(pixels.WritesDirectly);
    }

    [Theory]
    [InlineData(false, 0.2)]
    [InlineData(true, 0.0)]
    public void BeginGroup_OnlyANonIsolatedGroupStartsFromTheParentsInks(bool isIsolated, double expectedCyan)
    {
        using var parentBitmap = NewBitmap(3, 2);
        using var parentCanvas = new SKCanvas(parentBitmap);
        using var parent = NewPixels(parentCanvas, parentBitmap, isGroup: false, keepsCmyk: true);
        Assert.True(TryFill(parent, 3, 2));

        using var bitmap = NewBitmap(3, 2);
        using var canvas = new SKCanvas(bitmap);
        using var group = NewPixels(canvas, bitmap, isGroup: true, keepsCmyk: true);
        group.BeginGroup(parent, new SKRectI(0, 0, 3, 2), isIsolated, isKnockout: true, isContained: false);

        Assert.True(group.IsInKnockoutGroup);
        Assert.False(parent.IsInKnockoutGroup);
        Assert.Equal(expectedCyan, group.InkAt(1, 1).C, 3);
    }

    [Fact]
    public void Mask_IsGrowOnlyAndDisposedWithOwner()
    {
        var coverage = new PathCoverage(antiAlias: true);

        var first = coverage.GetMask(2, 3);
        var reused = coverage.GetMask(1, 1);
        Assert.Same(first, reused);

        var grown = coverage.GetMask(4, 3);
        Assert.NotSame(first, grown);
        Assert.Equal(4, grown.Width);
        Assert.Equal(3, grown.Height);

        coverage.Dispose();
        Assert.Throws<ObjectDisposedException>(() => coverage.GetMask(1, 1));
    }

    /// <summary>
    /// Large areas are shared out over the processors (#2941). Strips are too small for that, so both
    /// ways have to give the same pixels and inks.
    /// </summary>
    [Fact]
    public void ALargeArea_GetsThePixelsThatItsStripsGet()
    {
        const int Width = 700, Height = 500, Strip = 50;
        var (whole, wholeInks) = Paint(Height);
        var (strips, stripInks) = Paint(Strip);

        Assert.Equal(strips, whole);
        Assert.Equal(stripInks, wholeInks);

        static (byte[] Pixels, DeviceCmykColor[] Inks) Paint(int step)
        {
            using var bitmap = NewBitmap(Width, Height);
            using var canvas = new SKCanvas(bitmap);
            using var pixels = NewPixels(canvas, bitmap, isGroup: false, keepsCmyk: true);
            // What Skia has painted, which goes into the inks before the CMYK paint reads them.
            using var fade = new SKPaint
            {
                Shader = SKShader.CreateLinearGradient(
                    new SKPoint(0, 0), new SKPoint(Width, Height), [SKColors.Orange, SKColors.Teal, SKColors.White],
                    SKShaderTileMode.Clamp),
            };
            canvas.DrawRect(0, 0, Width, Height, fade);
            for (var top = 0; top < Height; top += step)
            {
                using var path = new SKPath();
                path.AddRect(new SKRect(0, top, Width, top + step));
                Assert.True(pixels.TryPaintPath(
                    path, new DeviceCmykColor(0.2, 0.6, 0, 0.1), 0.7f, SKBlendMode.Multiply, stroke: null, overprints: false));
            }
            var inks = from y in Enumerable.Range(0, Height) from x in Enumerable.Range(0, Width) select pixels.InkAt(x, y);
            return (bitmap.GetPixelSpan().ToArray(), inks.ToArray());
        }
    }

    private static bool TryFill(PagePixels pixels, int width, int height)
    {
        using var path = new SKPath();
        path.AddRect(new SKRect(0, 0, width, height));
        return pixels.TryPaintPath(path, Ink, 1, SKBlendMode.SrcOver, stroke: null, overprints: false);
    }

    private static SKBitmap NewBitmap(int width, int height)
        => new(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);

    private static PagePixels NewPixels(SKCanvas canvas, SKBitmap bitmap, bool isGroup, bool keepsCmyk)
    {
        canvas.Clear(isGroup ? SKColors.Transparent : SKColors.White);
        return new PagePixels(
            new PageCanvas(canvas),
            bitmap,
            isGroup,
            keepsCmyk,
            new CmykConverter(PdfColorSpace.DeviceCMYK),
            SKColors.White,
            antiAlias: true);
    }
}
