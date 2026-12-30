using AwesomeAssertions;
using BitMiracle.LibJpeg.Classic;
using Excise.Core.Document;
using Excise.Objects.ColorSpaces;
using Excise.Objects.Parsing;
using Excise.Objects.Primitives;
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

        // #2225: refused, but as a valid image the renderer draws a placeholder for.
        viaLibJpeg.Should().Throw<PdfParseException>().Where(ex => ex.IsResourceGuard)
            .Which.Should().Match<PdfParseException>(ex => DctImageDecoder.UnreducibleReason(ex) == "progressive or multi-scan");
        viaSkia.Should().Throw<PdfParseException>().Where(ex => ex.IsResourceGuard)
            .Which.Should().Match<PdfParseException>(ex => DctImageDecoder.UnreducibleReason(ex) == "progressive or multi-scan");
    }

    /// <summary>
    /// #2225: a progressive JPEG's whole-image coefficient buffers (2 bytes per
    /// sample at full size) are allocated whatever the output scale. A 4:4:4
    /// RGB one holds twice its output in coefficients. With the ceiling
    /// between the two, the output fits, and the JPEG decodes as it did before
    /// #2225, on the libjpeg path and on Skia's reduced-scale path (a real
    /// 10000 x 10000 one draws on both binaries).
    /// </summary>
    [Fact]
    public void ProgressiveJpegWhoseOutputFits_StillDecodesDespiteItsCoefficientBuffers()
    {
        var jpeg = EncodeQuadrants(J_COLOR_SPACE.JCS_RGB, RgbQuadrants, progressive: true, adobeRgb: true);
        const long limit = 300_000; // output 196,608 (libjpeg) / 262,144 (Skia); coefficients 393,216

        using var viaLibJpeg = DctImageDecoder.Decode(RgbRequest(jpeg, maxDecodedBytes: limit), out _);
        using var viaSkiaReduced = EncodedImageDecoder.Decode(
            new EncodedImageDecodeRequest(jpeg, new SKSizeI(32, 32), MaxDecodedBytes: limit));

        viaLibJpeg.Should().NotBeNull();
        viaSkiaReduced.Should().NotBeNull();
        AssertQuadrants(viaLibJpeg!, RgbQuadrants);
    }

    /// <summary>
    /// #2225, Skia's full-size fallback: a 4:2:0 progressive JPEG whose
    /// coefficient buffers (196,608 bytes) fit but whose 4-byte output
    /// (262,144) does not cannot be decoded at a reduced cost either; refused
    /// with the reason the placeholder needs.
    /// </summary>
    [Fact]
    public void SkiaFullSizeDecode_ProgressiveOutputPastTheCeiling_IsRefusedAsUnreducible()
    {
        var jpeg = EncodeQuadrants(J_COLOR_SPACE.JCS_RGB, RgbQuadrants, progressive: true, adobeRgb: false);

        var viaSkia = () => EncodedImageDecoder.Decode(new EncodedImageDecodeRequest(jpeg, MaxDecodedBytes: 200_000));

        viaSkia.Should().Throw<PdfParseException>().Where(ex => ex.IsResourceGuard)
            .Which.Should().Match<PdfParseException>(ex => DctImageDecoder.UnreducibleReason(ex) == "progressive or multi-scan");
    }

    /// <summary>
    /// The same shape as a bomb: a progressive stream far too short to hold
    /// one bit per block of the geometry its SOF declares, whose coefficient
    /// buffers are past the ceiling while its output is not. Refused plainly
    /// (no placeholder) before anything is allocated, on both paths. Skia's
    /// reduced-scale decode used to allocate the buffers: a 545-byte JPEG
    /// declaring 16000 x 16000 took 814 MB.
    /// </summary>
    [Fact]
    public void ShortProgressiveJpegWithCoefficientBuffersPastTheCeiling_IsAPlainRefusal()
    {
        var jpeg = PatchFrameDimensions(
            EncodeQuadrants(J_COLOR_SPACE.JCS_RGB, RgbQuadrants, progressive: true, adobeRgb: true), 0xC2, 2_000, 2_000);
        jpeg.Length.Should().BeLessThan(250 * 250 / 8, "precondition: under one bit per block");
        const long limit = 20_000_000; // output 12 MB (libjpeg) / 16 MB (Skia); coefficients 24 MB

        var viaLibJpeg = () => DctImageDecoder.Decode(RgbRequest(jpeg, maxDecodedBytes: limit), out _);
        var viaSkiaReduced = () => EncodedImageDecoder.Decode(
            new EncodedImageDecodeRequest(jpeg, new SKSizeI(32, 32), MaxDecodedBytes: limit));

        viaLibJpeg.Should().Throw<PdfParseException>().Where(ex => ex.IsResourceGuard)
            .Which.Should().Match<PdfParseException>(ex => DctImageDecoder.UnreducibleReason(ex) == null);
        viaSkiaReduced.Should().Throw<PdfParseException>().Where(ex => ex.IsResourceGuard)
            .Which.Should().Match<PdfParseException>(ex => DctImageDecoder.UnreducibleReason(ex) == null);
    }

    /// <summary>
    /// #2225: an arithmetic-coded JPEG has no bits-per-block floor, so a
    /// reduced decode cannot be bounded in time: refused, with the reason the
    /// renderer's placeholder needs. Detected from the frame header (SOF9);
    /// within the ceiling nothing changes.
    /// </summary>
    [Fact]
    public void ArithmeticCodedJpegPastTheCeiling_IsRefusedAsUnreducible()
    {
        var jpeg = PatchFrameMarker(
            EncodeQuadrants(J_COLOR_SPACE.JCS_RGB, RgbQuadrants, progressive: false, adobeRgb: false), 0xC0, 0xC9);
        DctImageDecoder.IsArithmeticCoded(jpeg).Should().BeTrue();

        var viaLibJpeg = () => DctImageDecoder.Decode(RgbRequest(jpeg, maxDecodedBytes: 64 * 64 * 3), out _);

        viaLibJpeg.Should().Throw<PdfParseException>().Where(ex => ex.IsResourceGuard)
            .Which.Should().Match<PdfParseException>(ex => DctImageDecoder.UnreducibleReason(ex) == "arithmetic-coded");
    }

    /// <summary>
    /// A progressive JPEG too short to hold one bit per block of what its SOF
    /// declares is a bomb, not an image: a plain refusal, no placeholder.
    /// </summary>
    [Fact]
    public void ProgressiveBomb_IsAPlainRefusal()
    {
        var jpeg = PatchFrameDimensions(
            EncodeQuadrants(J_COLOR_SPACE.JCS_RGB, RgbQuadrants, progressive: true, adobeRgb: false), 0xC2, 8_000, 8_000);
        jpeg.Length.Should().BeLessThan(8_000 / 8 * (8_000 / 8) / 8, "precondition: under one bit per block");

        var viaLibJpeg = () => DctImageDecoder.Decode(RgbRequest(jpeg, maxDecodedBytes: 8_000L * 8_000 * 3 - 1), out _);

        viaLibJpeg.Should().Throw<PdfParseException>().Where(ex => ex.IsResourceGuard)
            .Which.Should().Match<PdfParseException>(ex => DctImageDecoder.UnreducibleReason(ex) == null);
    }

    /// <summary>
    /// #2225: an Indexed DCT image past the ceiling decodes at a reduced scale
    /// by POINT sampling: palette indices cannot be averaged. Columns alternate
    /// index 40 and 200, so an average would read index 120.
    /// </summary>
    [Fact]
    public void IndexedJpegPastTheCeiling_IsPointSampledAtAReducedScale()
    {
        var jpeg = EncodeGray((x, _) => x % 2 == 0 ? (byte)40 : (byte)200);
        var palette = new byte[256 * 3];
        for (var i = 0; i < 256; i++)
            (palette[i * 3], palette[(i * 3) + 1], palette[(i * 3) + 2]) = ((byte)i, (byte)(255 - i), 128);
        using var document = Excise.Core.Document.PdfDocument.CreateNew();
        var indexed = PdfColorSpace.Parse(
            Arr(new PdfName("Indexed"), new PdfName("DeviceRGB"), new PdfInteger(255), new PdfString(palette)),
            document);

        using var bitmap = DctImageDecoder.DecodeColorantSamples(
            new DctColorantDecodeRequest(jpeg, Size, Size, Size, Size, indexed, null, null, null,
                CancellationToken.None, MaxDecodedBytes: Size * Size - 1),
            out _, out var reduced);

        reduced.Should().BeTrue("the caller reports a ceiling-reduced decode");
        bitmap.Should().NotBeNull("an Indexed JPEG past the ceiling is decoded smaller, not refused (#2225)");
        bitmap!.Width.Should().Be(Size / 2);
        foreach (var (x, y) in new[] { (5, 5), (64, 64), (100, 20) })
            ((int)bitmap.GetPixel(x, y).Red).Should().BeCloseTo(40, 12, "even columns' index, never an average");
    }

    /// <summary>
    /// #2223 + #2187: a DeviceN DCT image past the ceiling is box-reduced like
    /// any other colour image, then tint-transformed.
    /// </summary>
    [Fact]
    public void DeviceNJpegPastTheCeiling_DecodesAtAReducedScale()
    {
        var jpeg = EncodeQuadrants(J_COLOR_SPACE.JCS_RGB, RgbQuadrants, progressive: false);
        using var document = Excise.Core.Document.PdfDocument.CreateNew();
        var deviceN = PermutingDeviceN(document);

        using var bitmap = DctImageDecoder.DecodeColorantSamples(
            new DctColorantDecodeRequest(jpeg, Size, Size, Size, Size, deviceN, null, null, null,
                CancellationToken.None, MaxDecodedBytes: 64 * 64 * 3),
            out _, out var reduced);

        reduced.Should().BeTrue();
        bitmap.Should().NotBeNull();
        bitmap!.Width.Should().Be(64);
        AssertQuadrants(bitmap, RgbQuadrants.Select(q => new[] { q[2], q[0], q[1] }).ToArray());
    }

    /// <summary>
    /// #2223: a DeviceN DCT image drawn smaller than its size keeps its
    /// tint-transformed colours.
    /// </summary>
    [Theory]
    [InlineData(128)]
    [InlineData(32)]
    public void DeviceNJpegDrawnSmall_KeepsTheTintTransformedColours(int target)
    {
        var jpeg = EncodeQuadrants(J_COLOR_SPACE.JCS_RGB, RgbQuadrants, progressive: false);
        using var document = Excise.Core.Document.PdfDocument.CreateNew();

        using var bitmap = DctImageDecoder.DecodeColorantSamples(
            new DctColorantDecodeRequest(jpeg, Size, Size, target, target, PermutingDeviceN(document), null, null, null,
                CancellationToken.None),
            out _, out var reduced);

        reduced.Should().BeFalse("within the ceiling nothing is reported");
        bitmap.Should().NotBeNull();
        bitmap!.Width.Should().Be(target);
        AssertQuadrants(bitmap, RgbQuadrants.Select(q => new[] { q[2], q[0], q[1] }).ToArray());
    }

    /// <summary>
    /// #2307: a one-component Separation JPEG drawn at a quarter of its size,
    /// within the ceiling, decodes at 1/4 (natively, through libjpeg-turbo's
    /// scaled IDCT) and averages the TINTS before the tint transform: columns
    /// alternating tint 40 and 200 read as tint 120, so (56, 56, 0) through the
    /// non-linear <c>{dup mul dup 0}</c>; averaging after the transform would give
    /// 82. Nothing is reported as ceiling-reduced.
    /// </summary>
    [Fact]
    public void SeparationJpegDrawnSmall_AveragesTintsAtAReducedScale()
    {
        var jpeg = EncodeGray((x, _) => x % 2 == 0 ? (byte)40 : (byte)200);
        using var document = Excise.Core.Document.PdfDocument.CreateNew();
        var function = new PdfStream(new PdfDictionary
        {
            ["FunctionType"] = new PdfInteger(4),
            ["Domain"] = Arr(new PdfInteger(0), new PdfInteger(1)),
            ["Range"] = UnitCube(),
        }, System.Text.Encoding.ASCII.GetBytes("{ dup mul dup 0 }"));
        var separation = PdfColorSpace.Parse(
            Arr(new PdfName("Separation"), new PdfName("Spot"), new PdfName("DeviceRGB"), document.AddIndirectObject(function)),
            document);

        using var bitmap = DctImageDecoder.DecodeColorantSamples(
            new DctColorantDecodeRequest(jpeg, Size, Size, Size / 4, Size / 4, separation, null, null, null,
                CancellationToken.None),
            out var failure, out var reduced);

        failure.Should().Be(DctImageDecoder.DctDecodeFailure.None);
        reduced.Should().BeFalse("within the ceiling nothing is reported");
        bitmap.Should().NotBeNull();
        bitmap!.Width.Should().Be(Size / 4);
        foreach (var (x, y) in new[] { (3, 3), (Size / 8, Size / 8), ((Size / 4) - 4, 10) })
        {
            var pixel = bitmap.GetPixel(x, y);
            ((int)pixel.Red).Should().BeCloseTo(56, 4, "the mean tint squared; the mean of the squares would be 82");
            ((int)pixel.Green).Should().BeCloseTo(56, 4);
            ((int)pixel.Blue).Should().Be(0);
        }
    }

    /// <summary>
    /// #2307: a colour-keyed Separation JPEG drawn small is NOT averaged before
    /// the key is tested. Columns alternate tint 40 and 200 with /Mask [30 50]:
    /// every other column is keyed out, so each reduced pixel is half covered.
    /// Averaging tints first would read 120, outside the range, and draw it
    /// fully opaque.
    /// </summary>
    [Fact]
    public void ColourKeyedSeparationJpegDrawnSmall_KeysEachSampleBeforeAveraging()
    {
        var jpeg = EncodeGray((x, _) => x % 2 == 0 ? (byte)40 : (byte)200);
        using var document = Excise.Core.Document.PdfDocument.CreateNew();
        var function = new PdfStream(new PdfDictionary
        {
            ["FunctionType"] = new PdfInteger(4),
            ["Domain"] = Arr(new PdfInteger(0), new PdfInteger(1)),
            ["Range"] = UnitCube(),
        }, System.Text.Encoding.ASCII.GetBytes("{ dup 0.5 mul 0 }"));
        var separation = PdfColorSpace.Parse(
            Arr(new PdfName("Separation"), new PdfName("Spot"), new PdfName("DeviceRGB"), document.AddIndirectObject(function)),
            document);

        using var bitmap = DctImageDecoder.DecodeColorantSamples(
            new DctColorantDecodeRequest(jpeg, Size, Size, Size / 4, Size / 4, separation, null, null, [30, 50],
                CancellationToken.None),
            out _, out _);

        bitmap.Should().NotBeNull();
        foreach (var (x, y) in new[] { (3, 3), (Size / 8, Size / 8) })
            ((int)bitmap!.GetPixel(x, y).Alpha).Should().BeCloseTo(128, 16, "half of each footprint is keyed out");
    }

    /// <summary>
    /// #2307: the native reduced decode serves a greyscale JPEG whose geometry
    /// matches, and nothing else (a colour JPEG or another size takes libjpeg).
    /// </summary>
    [Fact]
    public void GraySamplesReducedScale_OnlyForAMatchingGreyscaleJpeg()
    {
        var gray = EncodeGray((x, _) => x % 2 == 0 ? (byte)40 : (byte)200);
        var decoded = EncodedImageDecoder.DecodeGraySamplesAtScale(gray, Size, Size, 4);
        decoded.Should().NotBeNull();
        (decoded!.Value.Width, decoded.Value.Height).Should().Be((Size / 4, Size / 4));
        decoded.Value.Samples.Average(b => (double)b).Should().BeApproximately(120, 3);

        EncodedImageDecoder.DecodeGraySamplesAtScale(gray, Size, Size + 1, 4).Should().BeNull();
        var rgb = EncodeQuadrants(J_COLOR_SPACE.JCS_RGB, RgbQuadrants, progressive: false);
        EncodedImageDecoder.DecodeGraySamplesAtScale(rgb, Size, Size, 4).Should().BeNull();
    }

    /// <summary>
    /// #2517: a one-component JPEG read at full size goes through libjpeg-turbo too,
    /// and gives the same bytes LibJpeg.NET's full-size decode does (both run the
    /// integer IDCT), baseline and progressive, at a quality that exercises it.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GraySamplesAtFullScale_MatchLibJpegByteForByte(bool progressive)
    {
        var noise = new Random(2517);
        var values = new byte[Size * Size];
        noise.NextBytes(values);
        var jpeg = EncodeGray((x, y) => (byte)((values[(y * Size) + x] / 4) + (x * 3 % 128) + (y % 64)), quality: 75, progressive);

        var native = EncodedImageDecoder.DecodeGraySamplesAtScale(jpeg, Size, Size, 1);

        native.Should().NotBeNull();
        (native!.Value.Width, native.Value.Height).Should().Be((Size, Size));
        native.Value.Samples.Should().Equal(DecodeWithLibJpeg(jpeg));
    }

    /// <summary>
    /// #2517: a Separation JPEG drawn at its own size reads its tints natively; with
    /// the identity tint transform into DeviceGray the drawn grey is the tint
    /// LibJpeg.NET decodes, sample for sample.
    /// </summary>
    [Fact]
    public void SeparationJpegAtFullSize_DrawsTheTintsLibJpegDecodes()
    {
        var jpeg = EncodeGray((x, y) => (byte)((x * 7) ^ (y * 13)), quality: 80);
        using var document = Excise.Core.Document.PdfDocument.CreateNew();
        var function = new PdfStream(new PdfDictionary
        {
            ["FunctionType"] = new PdfInteger(4),
            ["Domain"] = Arr(new PdfInteger(0), new PdfInteger(1)),
            ["Range"] = Arr(new PdfInteger(0), new PdfInteger(1)),
        }, System.Text.Encoding.ASCII.GetBytes("{ 1 exch sub }"));
        var separation = PdfColorSpace.Parse(
            Arr(new PdfName("Separation"), new PdfName("Spot"), new PdfName("DeviceGray"), document.AddIndirectObject(function)),
            document);

        using var bitmap = DctImageDecoder.DecodeColorantSamples(
            new DctColorantDecodeRequest(jpeg, Size, Size, Size, Size, separation, null, null, null,
                CancellationToken.None),
            out var failure, out var reduced);

        failure.Should().Be(DctImageDecoder.DctDecodeFailure.None);
        reduced.Should().BeFalse();
        bitmap.Should().NotBeNull();
        var tints = DecodeWithLibJpeg(jpeg);
        foreach (var (x, y) in new[] { (0, 0), (5, 9), (Size / 2, Size / 3), (Size - 1, Size - 1), (77, 201) })
            ((int)bitmap!.GetPixel(x, y).Red).Should().BeCloseTo(255 - tints[(y * Size) + x], 1, $"tint at ({x},{y})");
    }

    private static byte[] DecodeWithLibJpeg(byte[] jpeg)
    {
        var decompressor = new jpeg_decompress_struct();
        using var input = new MemoryStream(jpeg);
        decompressor.jpeg_stdio_src(input);
        decompressor.jpeg_read_header(true);
        decompressor.jpeg_start_decompress();
        var samples = new byte[Size * Size];
        var row = new[] { new byte[Size] };
        for (var y = 0; y < Size; y++)
        {
            decompressor.jpeg_read_scanlines(row, 1);
            Buffer.BlockCopy(row[0], 0, samples, y * Size, Size);
        }
        decompressor.jpeg_finish_decompress();
        decompressor.jpeg_destroy();
        return samples;
    }

    /// <summary>DeviceN [/A /B /C] into DeviceRGB through <c>{3 1 roll}</c>: (a, b, c) -> (c, a, b).</summary>
    private static PdfColorSpace PermutingDeviceN(Excise.Core.Document.PdfDocument document)
    {
        var function = new PdfStream(new PdfDictionary
        {
            ["FunctionType"] = new PdfInteger(4),
            ["Domain"] = UnitCube(),
            ["Range"] = UnitCube(),
        }, System.Text.Encoding.ASCII.GetBytes("{ 3 1 roll }"));
        return PdfColorSpace.Parse(
            Arr(
                new PdfName("DeviceN"),
                Arr(new PdfName("A"), new PdfName("B"), new PdfName("C")),
                new PdfName("DeviceRGB"),
                document.AddIndirectObject(function)),
            document);
    }

    [Theory]
    [InlineData(8_000, 8_000, 1_000, false)]     // 1,000,000 blocks need >= 250,000 bytes
    [InlineData(8_000, 8_000, 250_000, true)]
    [InlineData(60_000, 60_000, 700, false)]     // the #2104 bomb fixture's shape
    public void DeclaredGeometry_NeedsTwoBitsPerBlock(int width, int height, long length, bool plausible)
        => DctImageDecoder.CanHoldDeclaredImage(length, width, height).Should().Be(plausible);

    private static PdfArray Arr(params PdfObject[] items)
    {
        var array = new PdfArray();
        foreach (var item in items)
            array.Add(item);
        return array;
    }

    private static PdfArray UnitCube()
        => Arr(new PdfInteger(0), new PdfInteger(1), new PdfInteger(0), new PdfInteger(1), new PdfInteger(0), new PdfInteger(1));

    /// <summary>A <see cref="Size"/>-square greyscale baseline JPEG, sample by sample.</summary>
    private static byte[] EncodeGray(Func<int, int, byte> sample, int quality = 100, bool progressive = false)
    {
        var compressor = new jpeg_compress_struct();
        using var output = new MemoryStream();
        compressor.jpeg_stdio_dest(output);
        compressor.Image_width = Size;
        compressor.Image_height = Size;
        compressor.Input_components = 1;
        compressor.In_color_space = J_COLOR_SPACE.JCS_GRAYSCALE;
        compressor.jpeg_set_defaults();
        compressor.jpeg_set_quality(quality, true);
        if (progressive)
            compressor.jpeg_simple_progression();
        compressor.jpeg_start_compress(true);
        var row = new[] { new byte[Size] };
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
                row[0][x] = sample(x, y);
            compressor.jpeg_write_scanlines(row, 1);
        }
        compressor.jpeg_finish_compress();
        return output.ToArray();
    }

    /// <summary>Rewrites the first frame marker <c>FF from</c> to <c>FF to</c>.</summary>
    internal static byte[] PatchFrameMarker(byte[] jpeg, byte from, byte to)
    {
        var patched = (byte[])jpeg.Clone();
        for (var i = 2; i + 1 < patched.Length; i++)
        {
            if (patched[i] == 0xFF && patched[i + 1] == from)
            {
                patched[i + 1] = to;
                return patched;
            }
        }

        throw new InvalidOperationException($"precondition: no FF {from:X2} frame marker");
    }

    /// <summary>Rewrites the Y and X fields of the frame header <c>FF marker</c>.</summary>
    internal static byte[] PatchFrameDimensions(byte[] jpeg, byte marker, int width, int height)
    {
        var patched = (byte[])jpeg.Clone();
        for (var i = 2; i + 8 < patched.Length; i++)
        {
            if (patched[i] != 0xFF || patched[i + 1] != marker)
                continue;

            // FF Cn, Lf (2), P (1), Y (2), X (2)
            patched[i + 5] = (byte)(height >> 8);
            patched[i + 6] = (byte)height;
            patched[i + 7] = (byte)(width >> 8);
            patched[i + 8] = (byte)width;
            return patched;
        }

        throw new InvalidOperationException($"precondition: no FF {marker:X2} frame header");
    }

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
