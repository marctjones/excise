using AwesomeAssertions;
using Excise.Rendering.Images.Decoding;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Images;

[Trait("Kind", "Unit")]
public sealed class EncodedImageDecoderTests
{
    [Fact]
    public void EmptyAndMalformedPayloadsAreRefused()
    {
        EncodedImageDecoder.Decode(new EncodedImageDecodeRequest(null)).Should().BeNull();
        EncodedImageDecoder.Decode(new EncodedImageDecodeRequest(Array.Empty<byte>())).Should().BeNull();
        EncodedImageDecoder.Decode(new EncodedImageDecodeRequest(new byte[] { 1, 2, 3, 4 })).Should().BeNull();
    }

    // #2711: data that only claims to be a JPEG never reaches another decoder.
    [Theory]
    [InlineData(SKEncodedImageFormat.Png)]
    [InlineData(SKEncodedImageFormat.Webp)]
    public void DataThatIsNotAJpegIsRefused(SKEncodedImageFormat format)
    {
        using var source = new SKBitmap(64, 64, SKColorType.Rgba8888, SKAlphaType.Premul);
        source.Erase(SKColors.Red);
        using var image = SKImage.FromBitmap(source);
        var bytes = image.Encode(format, quality: 100).ToArray();
        using (var readable = SKBitmap.Decode(bytes))
            readable.Should().NotBeNull("the data itself is a valid picture");

        EncodedImageDecoder.Decode(new EncodedImageDecodeRequest(bytes)).Should().BeNull();
        EncodedImageDecoder.Decode(new EncodedImageDecodeRequest(bytes, new SKSizeI(8, 8))).Should().BeNull();
        EncodedImageDecoder.ReducedSize(bytes, new SKSizeI(8, 8)).Should().BeNull();
        EncodedImageDecoder.DecodeGraySamplesAtScale(bytes, 64, 64, 1, CancellationToken.None).Should().BeNull();
        JpegPictureDecoder.DecodeRgb(bytes, 64 * 64).Should().BeNull();
    }

    [Fact]
    public void CancellationIsPropagatedInsteadOfReportedAsMalformedData()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var act = () => EncodedImageDecoder.Decode(new EncodedImageDecodeRequest(
            new byte[] { 1, 2, 3, 4 },
            CancellationToken: cancellation.Token));

        act.Should().Throw<OperationCanceledException>();
    }
    // ── #1821: a JPEG must decode at a REDUCED size, not fall back to full size ────────────
    //
    // A JPEG decodes at 1/2, 1/4 and 1/8. Decoding a 2480x2630 plate whole to draw it ~200 px wide
    // cost 3.4 s and 376 MB. The size the caller asked for is a HINT; the assertion is on what came back.

    private static byte[] Jpeg(int width, int height, SKColor color)
    {
        using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        bitmap.Erase(color);
        using var image = SKImage.FromBitmap(bitmap);
        return image.Encode(SKEncodedImageFormat.Jpeg, 95).ToArray();
    }

    [Theory]
    [InlineData(100, 80, 250, 200)]     // 1/8 still covers the target
    [InlineData(300, 240, 500, 400)]    // 1/8 (250) is too small, 1/4 covers it
    [InlineData(600, 480, 1000, 800)]   // only 1/2 covers it
    public void JpegDecodesAtTheDeepestReductionThatStillCoversTheTarget(
        int targetW, int targetH, int expectedW, int expectedH)
    {
        var jpeg = Jpeg(2000, 1600, new SKColor(200, 30, 60));

        using var decoded = EncodedImageDecoder.Decode(
            new EncodedImageDecodeRequest(jpeg, new SKSizeI(targetW, targetH)));

        decoded.Should().NotBeNull();
        decoded!.Width.Should().Be(expectedW,
            "the size asked for must not decode the whole image");
        decoded.Height.Should().Be(expectedH);
        decoded.Width.Should().BeGreaterThanOrEqualTo(targetW, "a reduction must never fall below the target");
        decoded.Height.Should().BeGreaterThanOrEqualTo(targetH);
    }

    [Fact]
    public void ReducedJpegKeepsItsColour()
    {
        var jpeg = Jpeg(2000, 1600, new SKColor(200, 30, 60));

        using var reduced = EncodedImageDecoder.Decode(
            new EncodedImageDecodeRequest(jpeg, new SKSizeI(100, 80)));
        using var full = SKBitmap.Decode(jpeg);

        reduced.Should().NotBeNull();
        var a = reduced!.GetPixel(reduced.Width / 2, reduced.Height / 2);
        var b = full.GetPixel(full.Width / 2, full.Height / 2);
        ((int)a.Red).Should().BeCloseTo(b.Red, 3);
        ((int)a.Green).Should().BeCloseTo(b.Green, 3);
        ((int)a.Blue).Should().BeCloseTo(b.Blue, 3);
    }

    [Fact]
    public void JpegIsNeverUpscaledOrReducedBelowTheTarget()
    {
        var jpeg = Jpeg(2000, 1600, new SKColor(10, 120, 200));

        // Target as large as the source, and one no supported reduction can cover: the decode
        // must not shrink below what the caller needs, so it keeps the previous behaviour.
        foreach (var target in new[] { new SKSizeI(2000, 1600), new SKSizeI(1500, 1200) })
        {
            using var decoded = EncodedImageDecoder.Decode(new EncodedImageDecodeRequest(jpeg, target));
            decoded.Should().NotBeNull();
            decoded!.Width.Should().BeGreaterThanOrEqualTo(target.Width);
            decoded.Height.Should().BeGreaterThanOrEqualTo(target.Height);
        }
    }

    /// <summary>Excise draws a JPEG with the colours that libjpeg-turbo gives, which SkiaSharp carries.</summary>
    [Theory]
    [InlineData("arithmetic-420")]
    [InlineData("baseline-411")]
    [InlineData("cmyk")]
    [InlineData("gray")]
    [InlineData("progressive-420")]
    [InlineData("rgb-untransformed")]
    [InlineData("ycck-420-progressive")]
    public void APictureHasThePixelsThatSkiaSharpGives(string name)
    {
        var jpeg = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Images", "libjpeg", name + ".jpg"));
        using var expected = SKBitmap.Decode(jpeg);

        using var actual = EncodedImageDecoder.Decode(new EncodedImageDecodeRequest(jpeg));
        var picture = JpegPictureDecoder.DecodeRgb(jpeg, long.MaxValue);

        actual!.Pixels.Should().Equal(expected.Pixels);
        picture!.Value.Rgb.Should().Equal(expected.Pixels.SelectMany(p => new[] { p.Red, p.Green, p.Blue }));
        JpegPictureDecoder.DecodeRgb(jpeg, expected.Pixels.Length - 1).Should().BeNull("it has more pixels than allowed");
    }

    [Fact]
    public void AProgressiveJpegCutShortIsDrawnAsFarAsItGoes()
    {
        var jpeg = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Images", "libjpeg", "progressive-420-truncated.jpg"));

        using var decoded = EncodedImageDecoder.Decode(new EncodedImageDecodeRequest(jpeg));

        decoded.Should().NotBeNull();
        decoded!.Pixels.Distinct().Count().Should().BeGreaterThan(16, "it shows the picture and not one flat colour");
    }

    [Fact]
    public void GrayscaleJpegAlsoReduces()
    {
        using var gray = new SKBitmap(2000, 1600, SKColorType.Gray8, SKAlphaType.Opaque);
        gray.Erase(new SKColor(128, 128, 128));
        using var image = SKImage.FromBitmap(gray);
        var jpeg = image.Encode(SKEncodedImageFormat.Jpeg, 95).ToArray();

        using var decoded = EncodedImageDecoder.Decode(
            new EncodedImageDecodeRequest(jpeg, new SKSizeI(100, 80)));

        decoded.Should().NotBeNull();
        decoded!.Width.Should().Be(250);
        var p = decoded.GetPixel(10, 10);
        ((int)p.Red).Should().BeCloseTo(128, 4);
    }
}
