using AwesomeAssertions;
using BitMiracle.LibJpeg.Classic;
using Excise.Core.ColorSpaces;
using Excise.Core.Parsing;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Images;

/// <summary>
/// #2187: a valid JPEG whose full-size decode is past the #2104 decode ceiling
/// is decoded at the largest scale that fits (libjpeg <c>scale_denom</c>,
/// Skia's <c>GetScaledDimensions</c>) instead of being refused, so a large
/// scan still draws. The ceiling stays a bomb guard: a JPEG that cannot fit
/// even at 1/8, a multi-scan JPEG (whose coefficient buffers are full size at
/// any scale) and a JPEG too short for its SOF are still refused.
///
/// <para>The JPEGs are real, written at test time, and the ceiling is lowered
/// through the request's <c>MaxDecodedBytes</c> seam so nothing allocates
/// hundreds of megabytes. Expected colours are the encoded quadrant colours.</para>
/// </summary>
[Trait("Kind", "Unit")]
public class CeilingReducedJpegDecodeTests
{
    private const int Size = 256;

    internal static readonly byte[][] RgbQuadrants =
    [
        [220, 30, 40], [30, 180, 60],
        [40, 60, 200], [250, 250, 250],
    ];

    internal static readonly byte[][] CmykQuadrants =
    [
        [255, 0, 0, 0], [0, 255, 0, 0],
        [0, 0, 255, 0], [0, 0, 0, 0],
    ];

    [Fact]
    public void LibJpegRgb_PastTheCeiling_DecodesAtTheLargestScaleThatFits()
    {
        var jpeg = EncodeQuadrants(J_COLOR_SPACE.JCS_RGB, RgbQuadrants, progressive: false);

        // 1/2 (128 x 128 x 3 = 49,152 bytes) is over; 1/4 (64 x 64 x 3) fits.
        using var bitmap = DctImageDecoder.Decode(RgbRequest(jpeg, maxDecodedBytes: 64 * 64 * 3), out _, out var reduced);

        bitmap.Should().NotBeNull("a valid JPEG past the ceiling is decoded smaller, not refused (#2187)");
        reduced.Should().BeTrue("the caller reports a ceiling-reduced decode");
        bitmap!.Width.Should().Be(64);
        bitmap.Height.Should().Be(64, "the reduced decode is kept, not enlarged back to the 256 x 256 target");
        AssertQuadrants(bitmap, RgbQuadrants);
    }

    /// <summary>
    /// #2222: LibJpeg.NET's own scaled IDCT returns zeros, so an ordinary
    /// zoomed-out draw of a libjpeg-path JPEG (well inside the ceiling) came out
    /// black (Adobe RGB), a flat colour (YCbCr) or white (CMYK).
    /// </summary>
    [Theory]
    [InlineData(128)]
    [InlineData(64)]
    [InlineData(32)]
    public void LibJpegReducedDraw_KeepsTheImage(int target)
    {
        var adobeRgb = EncodeQuadrants(J_COLOR_SPACE.JCS_RGB, RgbQuadrants, progressive: false);
        var ycc = EncodeQuadrants(J_COLOR_SPACE.JCS_RGB, RgbQuadrants, progressive: false, adobeRgb: false);

        using var fromAdobeRgb = DctImageDecoder.Decode(new DctImageDecodeRequest(
            adobeRgb, Size, Size, target, target, "DeviceRGB", 0, null, null, null, CancellationToken.None), out _);
        using var fromYcc = DctImageDecoder.Decode(new DctImageDecodeRequest(
            ycc, Size, Size, target, target, "DeviceRGB", 1, null, null, null, CancellationToken.None), out _);

        fromAdobeRgb.Should().NotBeNull();
        fromYcc.Should().NotBeNull();
        fromAdobeRgb!.Width.Should().Be(target);
        AssertQuadrants(fromAdobeRgb, RgbQuadrants);
        AssertQuadrants(fromYcc!, RgbQuadrants);
    }

    [Fact]
    public void LibJpegCmyk_PastTheCeiling_DecodesAtHalfScale()
    {
        var jpeg = EncodeQuadrants(J_COLOR_SPACE.JCS_CMYK, CmykQuadrants, progressive: false);

        using var full = DctImageDecoder.Decode(CmykRequest(jpeg, maxDecodedBytes: Size * Size * 4), out _, out var fullFlag);
        using var reduced = DctImageDecoder.Decode(
            CmykRequest(jpeg, maxDecodedBytes: Size * Size * 4 - 1), out _, out var reducedFlag);

        fullFlag.Should().BeFalse("within the ceiling nothing is reported");
        reducedFlag.Should().BeTrue("the caller reports a ceiling-reduced decode");
        full.Should().NotBeNull();
        full!.Width.Should().Be(Size, "a CMYK JPEG within the ceiling still decodes at full size");
        reduced.Should().NotBeNull("a CMYK JPEG past the ceiling is decoded smaller, not refused (#2187)");
        reduced!.Width.Should().Be(Size / 2);
        reduced.Height.Should().Be(Size / 2);
    }

    [Fact]
    public void SkiaDecode_PastTheCeiling_DecodesAtTheLargestScaleThatFits()
    {
        var jpeg = EncodeQuadrants(J_COLOR_SPACE.JCS_RGB, RgbQuadrants, progressive: false, adobeRgb: false);

        using var bitmap = EncodedImageDecoder.Decode(
            new EncodedImageDecodeRequest(jpeg, MaxDecodedBytes: (Size / 2) * (Size / 2) * 4), out var reduced);
        using var control = EncodedImageDecoder.Decode(new EncodedImageDecodeRequest(jpeg), out var controlReduced);

        bitmap.Should().NotBeNull("a valid JPEG past the ceiling is decoded smaller, not refused (#2187)");
        reduced.Should().BeTrue("the caller reports a ceiling-reduced decode");
        controlReduced.Should().BeFalse("within the ceiling nothing is reported");
        control!.Width.Should().Be(Size);
        bitmap!.Width.Should().Be(Size / 2);
        bitmap.Height.Should().Be(Size / 2);
        AssertQuadrants(bitmap, RgbQuadrants);
    }

    [Fact]
    public void NoScaleFits_IsStillRefused()
    {
        var jpeg = EncodeQuadrants(J_COLOR_SPACE.JCS_RGB, RgbQuadrants, progressive: false, adobeRgb: false);

        // 1/8 is 32 x 32: 3,072 bytes for libjpeg, 4,096 for Skia.
        var viaLibJpeg = () => DctImageDecoder.Decode(RgbRequest(jpeg, maxDecodedBytes: 3_000), out _);
        var viaSkia = () => EncodedImageDecoder.Decode(new EncodedImageDecodeRequest(jpeg, MaxDecodedBytes: 4_000));

        viaLibJpeg.Should().Throw<PdfParseException>().Where(ex => ex.IsResourceGuard);
        viaSkia.Should().Throw<PdfParseException>().Where(ex => ex.IsResourceGuard);
    }

    /// <summary>
    /// A progressive JPEG allocates whole-image coefficient buffers at the
    /// SOF's full geometry in <c>jpeg_start_decompress</c>, whatever the output
    /// scale, so a reduced scale would not keep the allocation under the
    /// ceiling: it is refused as before.
    /// </summary>
    [Fact]
    public void ProgressiveJpegPastTheCeiling_IsStillRefused()
    {
        var jpeg = EncodeQuadrants(J_COLOR_SPACE.JCS_RGB, RgbQuadrants, progressive: true, adobeRgb: false);
        var limit = (Size / 2) * (Size / 2) * 4;

        var viaLibJpeg = () => DctImageDecoder.Decode(RgbRequest(jpeg, maxDecodedBytes: limit), out _);
        var viaSkia = () => EncodedImageDecoder.Decode(new EncodedImageDecodeRequest(jpeg, MaxDecodedBytes: limit));

        viaLibJpeg.Should().Throw<PdfParseException>().Where(ex => ex.IsResourceGuard);
        viaSkia.Should().Throw<PdfParseException>().Where(ex => ex.IsResourceGuard);
    }

    [Theory]
    [InlineData(8_000, 8_000, 1_000, false)]     // 1,000,000 blocks need >= 250,000 bytes
    [InlineData(8_000, 8_000, 250_000, true)]
    [InlineData(60_000, 60_000, 700, false)]     // the #2104 bomb fixture's shape
    public void DeclaredGeometry_NeedsTwoBitsPerBlock(int width, int height, long length, bool plausible)
        => DctImageDecoder.CanHoldDeclaredImage(length, width, height).Should().Be(plausible);

    private static DctImageDecodeRequest RgbRequest(byte[] jpeg, long maxDecodedBytes)
        => new(jpeg, Size, Size, Size, Size, "DeviceRGB", 0, null, null, null, CancellationToken.None, maxDecodedBytes);

    internal static DctImageDecodeRequest CmykRequest(byte[] jpeg, long maxDecodedBytes)
        => new(jpeg, Size, Size, Size, Size, "DeviceCMYK", 0, PdfColorSpace.DeviceCMYK, null, null,
            CancellationToken.None, maxDecodedBytes);

    private static void AssertQuadrants(SKBitmap bitmap, byte[][] expected)
    {
        var w = bitmap.Width;
        var h = bitmap.Height;
        var centres = new[] { (w / 4, h / 4), (3 * w / 4, h / 4), (w / 4, 3 * h / 4), (3 * w / 4, 3 * h / 4) };
        for (var q = 0; q < 4; q++)
        {
            var (x, y) = centres[q];
            var actual = bitmap.GetPixel(x, y);
            ((int)actual.Red).Should().BeCloseTo(expected[q][0], 8, $"quadrant {q} red at ({x},{y})");
            ((int)actual.Green).Should().BeCloseTo(expected[q][1], 8, $"quadrant {q} green at ({x},{y})");
            ((int)actual.Blue).Should().BeCloseTo(expected[q][2], 8, $"quadrant {q} blue at ({x},{y})");
        }
    }

    /// <summary>
    /// A <see cref="Size"/>-square JPEG of four flat quadrants, written by
    /// libjpeg. RGB is stored as RGB under an Adobe transform-0 marker unless
    /// <paramref name="adobeRgb"/> is false (then the usual YCbCr); CMYK is
    /// stored as given, which libjpeg marks Adobe transform 0.
    /// </summary>
    internal static byte[] EncodeQuadrants(J_COLOR_SPACE space, byte[][] quadrants, bool progressive, bool adobeRgb = true)
    {
        var components = quadrants[0].Length;
        var compressor = new jpeg_compress_struct();
        using var output = new MemoryStream();
        compressor.jpeg_stdio_dest(output);
        compressor.Image_width = Size;
        compressor.Image_height = Size;
        compressor.Input_components = components;
        compressor.In_color_space = space;
        compressor.jpeg_set_defaults();
        if (space == J_COLOR_SPACE.JCS_CMYK || adobeRgb)
            compressor.jpeg_set_colorspace(space);
        compressor.jpeg_set_quality(95, true);
        if (progressive)
            compressor.jpeg_simple_progression();
        compressor.jpeg_start_compress(true);
        var row = new[] { new byte[Size * components] };
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                var q = (y < Size / 2 ? 0 : 2) + (x < Size / 2 ? 0 : 1);
                Array.Copy(quadrants[q], 0, row[0], x * components, components);
            }
            compressor.jpeg_write_scanlines(row, 1);
        }
        compressor.jpeg_finish_compress();
        return output.ToArray();
    }
}
