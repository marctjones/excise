using Excise.Rendering.Images;
using Excise.Rendering.Resources;
using AwesomeAssertions;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Images;

[Trait("Kind", "Unit")]
public class ImageSoftMaskPixelBufferTests
{
    [Fact]
    public void MatchingImageAndMaskGrids_UseTwoSamplesPerDevicePixelForAThumbnail()
    {
        var target = ImagePainter.EstimateImageSoftMaskTargetSize(
            SKMatrix.CreateScale(0.025f, 0.025f), 2048, 2048, 2048, 2048, 2048, 2048);

        target.Should().Be((104, 104), "matching source grids must not force full-resolution composition (#1821)");
    }

    [Fact]
    public void MatchingImageAndMaskGrids_PreserveNativeResolutionWhenUpscaling()
    {
        var target = ImagePainter.EstimateImageSoftMaskTargetSize(
            SKMatrix.CreateScale(2, 2), 64, 64, 64, 64, 64, 64);

        target.Should().Be((64, 64), "the quality floor must not expand the native source grid");
    }

    [Theory]
    [InlineData(SKColorType.Rgba8888, SKAlphaType.Premul)]
    [InlineData(SKColorType.Bgra8888, SKAlphaType.Premul)]
    [InlineData(SKColorType.Rgba8888, SKAlphaType.Unpremul)]
    [InlineData(SKColorType.Bgra8888, SKAlphaType.Unpremul)]
    public void Composition_PreservesChannelOrderAndStraightAlpha(SKColorType type, SKAlphaType alphaType)
    {
        using var source = new SKBitmap(2, 2, type, alphaType);
        source.SetPixel(0, 0, new SKColor(128, 64, 32, 128));
        source.SetPixel(1, 0, new SKColor(32, 64, 128, 255));
        source.SetPixel(0, 1, SKColors.Red);
        source.SetPixel(1, 1, SKColors.Blue);

        using var result = SoftMaskedImage.CreateSoftMaskedImageBitmap(
            source, new SoftMaskAlpha([128, 255, 0, 255], 2, 2));

        result.Should().NotBeNull();
        result!.GetPixel(0, 0).Should().Be(new SKColor(128, 64, 32, 64));
        result.GetPixel(1, 0).Should().Be(new SKColor(32, 64, 128, 255));
        result.GetPixel(0, 1).Alpha.Should().Be(0);
        result.GetPixel(1, 1).Should().Be(SKColors.Blue);
    }

    /// <summary>
    /// #2357: the straight-RGBA loop and the general loop give the same bytes. Each grid
    /// is resampled independently (§8.9.5), so the mask is finer on one axis and the image
    /// on the other, and the expected value is worked per pixel from the nearest-sample rule.
    /// </summary>
    [Theory]
    [InlineData(SKColorType.Rgba8888, SKAlphaType.Opaque)]
    [InlineData(SKColorType.Bgra8888, SKAlphaType.Opaque)]
    [InlineData(SKColorType.Rgba8888, SKAlphaType.Unpremul)]
    [InlineData(SKColorType.Bgra8888, SKAlphaType.Unpremul)]
    [InlineData(SKColorType.Rgba8888, SKAlphaType.Premul)]
    public void Composition_ResamplesBothGridsToTheFinerOne(SKColorType type, SKAlphaType alphaType)
    {
        const int sourceWidth = 7, sourceHeight = 3, maskWidth = 3, maskHeight = 5;
        var random = new Random(2357);
        using var source = new SKBitmap(sourceWidth, sourceHeight, type, alphaType);
        var colors = new SKColor[sourceWidth, sourceHeight];
        for (var y = 0; y < sourceHeight; y++)
        {
            for (var x = 0; x < sourceWidth; x++)
            {
                var alpha = alphaType == SKAlphaType.Unpremul ? (byte)random.Next(256) : (byte)255;
                colors[x, y] = new SKColor((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256), alpha);
                source.SetPixel(x, y, colors[x, y]);
            }
        }

        var maskData = new byte[maskWidth * maskHeight];
        random.NextBytes(maskData);

        using var result = SoftMaskedImage.CreateSoftMaskedImageBitmap(
            source, new SoftMaskAlpha(maskData, maskWidth, maskHeight));

        result.Should().NotBeNull();
        result!.Width.Should().Be(sourceWidth);
        result.Height.Should().Be(maskHeight);
        for (var y = 0; y < maskHeight; y++)
        {
            for (var x = 0; x < sourceWidth; x++)
            {
                var color = colors[Nearest(x, sourceWidth, sourceWidth), Nearest(y, maskHeight, sourceHeight)];
                var maskAlpha = maskData[(Nearest(y, maskHeight, maskHeight) * maskWidth) + Nearest(x, sourceWidth, maskWidth)];
                var expected = color.WithAlpha((byte)(((color.Alpha * maskAlpha) + 127) / 255));
                result.GetPixel(x, y).Should().Be(expected, $"pixel ({x}, {y})");
            }
        }

        static int Nearest(int target, int targetSize, int sourceSize)
            => Math.Clamp((int)((target + 0.5) * sourceSize / targetSize), 0, sourceSize - 1);
    }

    [Fact]
    public void ThumbnailComposition_DoesNotAllocateAWholeSourcePixelArray()
    {
        // #1821: a small output must not copy a 16 MiB source into a managed SKColor[].
        using var source = new SKBitmap(2048, 2048, SKColorType.Rgba8888, SKAlphaType.Opaque);
        source.Erase(SKColors.Red);
        var mask = new SoftMaskAlpha(Enumerable.Repeat((byte)128, 64 * 64).ToArray(), 64, 64);
        using var warmup = SoftMaskedImage.CreateSoftMaskedImageBitmap(source, mask);

        var before = GC.GetAllocatedBytesForCurrentThread();
        using var result = SoftMaskedImage.CreateSoftMaskedImageBitmap(source, mask);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        result.Should().NotBeNull();
        result!.GetPixel(20, 20).Should().Be(new SKColor(255, 0, 0, 128));
        allocated.Should().BeLessThan(64 * 1024, "pixel buffers should stay in native bitmap memory");
    }
}
