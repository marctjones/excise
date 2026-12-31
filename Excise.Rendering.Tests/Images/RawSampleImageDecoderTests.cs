using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Objects.ColorSpaces;
using Excise.Objects.Primitives;
using Excise.Rendering.Images.Decoding;
using Excise.Rendering.Skia;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Images;

[Trait("Kind", "Unit")]
public sealed class RawSampleImageDecoderTests
{
    [Fact]
    public void DeviceRgbSamplesAreCopiedWithoutAContext()
    {
        using var bitmap = RawSampleImageDecoder.Decode(new RawSampleImageDecodeRequest(
            Samples: new byte[] { 255, 0, 0, 0, 255, 0 },
            Width: 2,
            Height: 1,
            BitsPerComponent: 8,
            ColorSpace: PdfColorSpace.DeviceRGB,
            ComponentsPerPixel: 3,
            DecodeArray: null,
            ColorKeyMask: null));

        bitmap.Should().NotBeNull();
        bitmap!.GetPixel(0, 0).Should().Be(SKColors.Red);
        bitmap.GetPixel(1, 0).Should().Be(new SKColor(0, 255, 0));
    }

    [Fact]
    public void DeviceCmykSamplesUseTheColorSpaceLattice()
    {
        using var bitmap = RawSampleImageDecoder.Decode(new RawSampleImageDecodeRequest(
            Samples: new byte[] { 0, 0, 0, 255 },
            Width: 1,
            Height: 1,
            BitsPerComponent: 8,
            ColorSpace: PdfColorSpace.DeviceCMYK,
            ComponentsPerPixel: 4,
            DecodeArray: null,
            ColorKeyMask: null));

        bitmap.Should().NotBeNull();
        var pixel = bitmap!.GetPixel(0, 0);
        var (red, green, blue) = PdfColorSpace.DeviceCMYK.ToRgb([0, 0, 0, 1]);
        pixel.Red.Should().Be((byte)Math.Clamp(red * 255, 0, 255));
        pixel.Green.Should().Be((byte)Math.Clamp(green * 255, 0, 255));
        pixel.Blue.Should().Be((byte)Math.Clamp(blue * 255, 0, 255));
        pixel.Alpha.Should().Be(255);
    }

    [Fact]
    public void DecodeArrayIsAppliedWithoutAContext()
    {
        using var bitmap = RawSampleImageDecoder.Decode(new RawSampleImageDecodeRequest(
            Samples: new byte[] { 0 },
            Width: 1,
            Height: 1,
            BitsPerComponent: 8,
            ColorSpace: PdfColorSpace.DeviceGray,
            ComponentsPerPixel: 1,
            DecodeArray: new[] { 1.0, 0.0 },
            ColorKeyMask: null));

        bitmap.Should().NotBeNull();
        bitmap!.GetPixel(0, 0).Should().Be(SKColors.White);
    }

    [Fact]
    public void ColorKeyMaskUsesRawSamplesBeforeColorConversion()
    {
        using var bitmap = RawSampleImageDecoder.Decode(new RawSampleImageDecodeRequest(
            Samples: new byte[] { 255, 0, 0, 0, 255, 0 },
            Width: 2,
            Height: 1,
            BitsPerComponent: 8,
            ColorSpace: PdfColorSpace.DeviceRGB,
            ComponentsPerPixel: 3,
            DecodeArray: null,
            ColorKeyMask: new[] { 255, 255, 0, 0, 0, 0 }));

        bitmap.Should().NotBeNull();
        bitmap!.GetPixel(0, 0).Alpha.Should().Be(0);
        bitmap.GetPixel(1, 0).Should().Be(new SKColor(0, 255, 0));
    }

    [Fact]
    public void PackedFourBitSamplesAreUnpackedPerRow()
    {
        using var bitmap = RawSampleImageDecoder.Decode(new RawSampleImageDecodeRequest(
            Samples: new byte[] { 0x0f },
            Width: 2,
            Height: 1,
            BitsPerComponent: 4,
            ColorSpace: PdfColorSpace.DeviceGray,
            ComponentsPerPixel: 1,
            DecodeArray: null,
            ColorKeyMask: null));

        bitmap.Should().NotBeNull();
        bitmap!.GetPixel(0, 0).Should().Be(SKColors.Black);
        bitmap.GetPixel(1, 0).Should().Be(SKColors.White);
    }

    [Fact]
    public void OneBitRowsHonorBytePadding()
    {
        using var bitmap = RawSampleImageDecoder.Decode(new RawSampleImageDecodeRequest(
            Samples: new byte[] { 0b0000_0000, 0b1000_0000 },
            Width: 1,
            Height: 2,
            BitsPerComponent: 1,
            ColorSpace: PdfColorSpace.DeviceGray,
            ComponentsPerPixel: 1,
            DecodeArray: null,
            ColorKeyMask: null));

        bitmap.Should().NotBeNull();
        bitmap!.GetPixel(0, 0).Should().Be(SKColors.Black);
        bitmap.GetPixel(0, 1).Should().Be(SKColors.White);
    }

    /// <summary>
    /// #2228: #2228's repro, 400 px of 1-px black lines every 4 px reduced to
    /// 100 px. mutool and pdftocairo draw 191 (the area average, 3/4 white);
    /// point sampling drew 255 because every picked sample missed the lines.
    /// Gray at 8 and 1 bpc.
    /// </summary>
    [Theory]
    [InlineData(8)]
    [InlineData(1)]
    public void Reduction_AveragesTheFootprint_ThinLinesBecomeGrey(int bitsPerComponent)
    {
        const int source = 400;
        var samples = bitsPerComponent == 8
            ? Enumerable.Range(0, source * 4).Select(i => (byte)(i % 4 == 0 ? 0 : 255)).ToArray()
            : Enumerable.Repeat((byte)0b0111_0111, source / 8 * 4).ToArray();

        using var bitmap = RawSampleImageDecoder.Decode(new RawSampleImageDecodeRequest(
            Samples: samples,
            Width: source,
            Height: 4,
            BitsPerComponent: bitsPerComponent,
            ColorSpace: PdfColorSpace.DeviceGray,
            ComponentsPerPixel: 1,
            DecodeArray: null,
            ColorKeyMask: null,
            TargetWidth: 100,
            TargetHeight: 1));

        bitmap.Should().NotBeNull();
        for (var x = 0; x < 100; x++)
            ((int)bitmap!.GetPixel(x, 0).Red).Should().BeInRange(189, 193, $"column {x}: the references draw 191");
    }

    /// <summary>
    /// #2228: a footprint wider than <see cref="RawSampleImageDecoder.MaxAreaTapsPerAxis"/>
    /// is still averaged, from jittered samples (the cost bound, #1403). 1-px lines
    /// every 4 px reduced 32:1: evenly spaced taps every 2 px would never touch a
    /// line and draw 255; the true average is 191.
    /// </summary>
    /// <summary>
    /// #2350: the reduction sums each source column down the footprint's rows and
    /// applies the column taps once per target row, instead of once per source row.
    /// Integer sums in another order: every byte must equal the per-tap reduction,
    /// for the CMYK source-space average (SIMD over the raw bytes), an 8 bpc table
    /// (a direct byte read) and a packed one, at ratios that straddle pixels and
    /// up to the 16:1 dense limit, with a row past the end of the data.
    /// </summary>
    [Theory]
    [InlineData(4, 8, 300, 37, 100, 13)]
    [InlineData(4, 8, 301, 40, 19, 3)]
    [InlineData(4, 8, 64, 64, 63, 61)]
    [InlineData(1, 8, 333, 41, 101, 7)]
    [InlineData(1, 8, 256, 32, 16, 2)]
    [InlineData(1, 4, 330, 30, 97, 11)]
    public void Reduction_SeparableColumnSums_EqualThePerTapReduction(
        int components, int bitsPerComponent, int width, int height, int targetWidth, int targetHeight)
    {
        var random = new Random(2350 + width + targetWidth);
        var rowBytes = (width * components * bitsPerComponent + 7) / 8;
        // One row short: the last source row reads past the end of the data.
        var samples = new byte[rowBytes * (height - 1)];
        random.NextBytes(samples);
        var request = new RawSampleImageDecodeRequest(
            Samples: samples,
            Width: width,
            Height: height,
            BitsPerComponent: bitsPerComponent,
            ColorSpace: components == 4 ? PdfColorSpace.DeviceCMYK : PdfColorSpace.DeviceGray,
            ComponentsPerPixel: components,
            DecodeArray: null,
            ColorKeyMask: null,
            TargetWidth: targetWidth,
            TargetHeight: targetHeight);

        using var separable = RawSampleImageDecoder.Decode(request);
        byte[] perTapBytes;
        RawSampleImageDecoder.PerTapReductionForTests.Value = true;
        try
        {
            using var perTap = RawSampleImageDecoder.Decode(request);
            perTapBytes = perTap!.Bytes;
        }
        finally
        {
            RawSampleImageDecoder.PerTapReductionForTests.Value = false;
        }

        separable.Should().NotBeNull();
        (separable!.Width, separable.Height).Should().Be((targetWidth, targetHeight));
        separable.Bytes.Should().Equal(perTapBytes);
    }

    /// <summary>
    /// A reduction converts every source pixel it averages (#2228), so the reader keeps
    /// the full-size CMYK path's colour cache (#2070): a 256x256 checker of two CMYK
    /// colours, where no pixel equals its left neighbour, converts each colour once,
    /// not 65,536 times. Without the cache 3.22 rendered Altona's CMYK pages at 2-3x
    /// the CPU of 3.21 on every zoom.
    /// </summary>
    [Fact]
    public void Reduction_OfCmyk_ConvertsEachDistinctColourOnce()
    {
        const int source = 256;
        var samples = new byte[source * source * 4];
        for (var y = 0; y < source; y++)
        {
            for (var x = 0; x < source; x++)
            {
                var offset = ((y * source) + x) * 4;
                if (((x + y) & 1) == 0)
                    samples[offset] = 255; // cyan
                else
                    samples[offset + 2] = 255; // yellow
            }
        }

        // A colour key that masks nothing keeps this on the convert-then-average
        // path (#2306 averages unkeyed CMYK before converting).
        var conversions = RawSampleImageDecoder.CountReaderConversions();
        using var bitmap = RawSampleImageDecoder.Decode(new RawSampleImageDecodeRequest(
            samples, source, source, 8, PdfColorSpace.DeviceCMYK, 4, DecodeArray: null,
            ColorKeyMask: [0, 0, 1, 1, 0, 0, 1, 1],
            TargetWidth: 32, TargetHeight: 32));

        conversions.Value.Should().BeInRange(2, 64, "each band converts the two colours once and looks them up after");
        var (cr, cg, cb) = PdfColorSpace.DeviceCMYK.ToRgb([1, 0, 0, 0]);
        var (yr, yg, yb) = PdfColorSpace.DeviceCMYK.ToRgb([0, 0, 1, 0]);
        var pixel = bitmap!.GetPixel(13, 7);
        ((double)pixel.Red).Should().BeApproximately(((cr + yr) / 2) * 255, 3);
        ((double)pixel.Green).Should().BeApproximately(((cg + yg) / 2) * 255, 3);
        ((double)pixel.Blue).Should().BeApproximately(((cb + yb) / 2) * 255, 3);
    }

    /// <summary>
    /// #2306: an unkeyed 8-bpc CMYK reduction averages the samples over each
    /// footprint and converts the average once, as mutool's fz_subsample_pixmap
    /// does. A cyan/yellow checkerboard averages to (128, 0, 128, 0) everywhere,
    /// so every target pixel is that one colour and it is converted once per band.
    /// </summary>
    [Fact]
    public void Reduction_OfCmyk_AveragesSamplesThenConvertsOnce()
    {
        const int source = 256;
        var samples = new byte[source * source * 4];
        for (var y = 0; y < source; y++)
        {
            for (var x = 0; x < source; x++)
            {
                var offset = ((y * source) + x) * 4;
                if (((x + y) & 1) == 0)
                    samples[offset] = 255; // cyan
                else
                    samples[offset + 2] = 255; // yellow
            }
        }

        var conversions = RawSampleImageDecoder.CountReaderConversions();
        using var bitmap = RawSampleImageDecoder.Decode(new RawSampleImageDecodeRequest(
            samples, source, source, 8, PdfColorSpace.DeviceCMYK, 4, DecodeArray: null, ColorKeyMask: null,
            TargetWidth: 32, TargetHeight: 32));

        conversions.Value.Should().BeInRange(1, 32, "every footprint averages to the same CMYK value");
        var expected = ImageColorConverter.For(PdfColorSpace.DeviceCMYK)!.ToRgb([128 / 255.0, 0, 128 / 255.0, 0]);
        foreach (var (x, y) in new[] { (0, 0), (13, 7), (31, 31) })
        {
            var pixel = bitmap!.GetPixel(x, y);
            (pixel.Red, pixel.Green, pixel.Blue, pixel.Alpha).Should().Be((expected.R, expected.G, expected.B, (byte)255));
        }
    }

    /// <summary>
    /// #2306: a footprint partly past the end of truncated data is that share
    /// opaque black, as the convert-then-average path draws it, not CMYK zero (white).
    /// </summary>
    [Fact]
    public void Reduction_OfTruncatedCmyk_FillsMissingShareWithBlack()
    {
        const int source = 64;
        var samples = new byte[source * (source / 2) * 4]; // top half only, all CMYK zero (white)

        using var bitmap = RawSampleImageDecoder.Decode(new RawSampleImageDecodeRequest(
            samples, source, source, 8, PdfColorSpace.DeviceCMYK, 4, DecodeArray: null, ColorKeyMask: null,
            TargetWidth: 8, TargetHeight: 8));

        var white = ImageColorConverter.For(PdfColorSpace.DeviceCMYK)!.ToRgb([0.0, 0, 0, 0]);
        bitmap!.GetPixel(3, 1).Red.Should().Be(white.R);
        bitmap.GetPixel(3, 6).Should().Be(new SKColor(0, 0, 0, 255));
    }

    /// <summary>
    /// #2310: converting an opaque decoded JPEG bitmap in place gives exactly the
    /// bytes of copying its samples out and decoding them, for RGBA and BGRA and
    /// for one and three components.
    /// </summary>
    [Theory]
    [InlineData(SKColorType.Rgba8888, 3)]
    [InlineData(SKColorType.Bgra8888, 3)]
    [InlineData(SKColorType.Bgra8888, 1)]
    public void InterpretInPlace_MatchesTheCopyingDecode(SKColorType colorType, int components)
    {
        using var document = Excise.Core.Document.PdfDocument.CreateNew();
        var whitePoint = new Excise.Objects.Primitives.PdfArray();
        foreach (var v in new[] { 0.9642, 1.0, 0.8249 })
            whitePoint.Add(v);
        var parameters = new Excise.Objects.Primitives.PdfDictionary { ["WhitePoint"] = whitePoint };
        if (components == 3)
        {
            var gamma = new Excise.Objects.Primitives.PdfArray();
            foreach (var v in new[] { 1.8, 2.2, 1.0 })
                gamma.Add(v);
            parameters["Gamma"] = gamma;
        }
        else
        {
            parameters["Gamma"] = new Excise.Objects.Primitives.PdfReal(2.2);
        }

        var array = new Excise.Objects.Primitives.PdfArray();
        array.Add((Excise.Objects.Primitives.PdfObject)new Excise.Objects.Primitives.PdfName(components == 3 ? "CalRGB" : "CalGray"));
        array.Add((Excise.Objects.Primitives.PdfObject)parameters);
        var space = PdfColorSpace.Parse(array, document);

        const int width = 61, height = 37;
        var random = new Random(2310);
        var samples = new byte[width * height * components];
        random.NextBytes(samples);
        using var bitmap = new SKBitmap(width, height, colorType, SKAlphaType.Premul);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var i = ((y * width) + x) * components;
                bitmap.SetPixel(x, y, components == 3
                    ? new SKColor(samples[i], samples[i + 1], samples[i + 2], 255)
                    : new SKColor(samples[i], samples[i], samples[i], 255));
            }
        }

        using var expected = RawSampleImageDecoder.Decode(new RawSampleImageDecodeRequest(
            samples, width, height, 8, space, components, DecodeArray: null, ColorKeyMask: null));

        RawSampleImageDecoder.TryInterpretOpaqueInPlace(bitmap, space, components, CancellationToken.None)
            .Should().BeTrue();
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
                bitmap.GetPixel(x, y).Should().Be(expected!.GetPixel(x, y), $"pixel ({x}, {y})");
        }
    }

    [Fact]
    public void InterpretInPlace_RefusesATranslucentBitmapAndLeavesItAlone()
    {
        using var bitmap = new SKBitmap(4, 4, SKColorType.Rgba8888, SKAlphaType.Premul);
        bitmap.Erase(new SKColor(10, 20, 30, 255));
        bitmap.SetPixel(3, 3, new SKColor(10, 20, 30, 128));

        RawSampleImageDecoder.TryInterpretOpaqueInPlace(bitmap, PdfColorSpace.DeviceCMYK, 3, CancellationToken.None)
            .Should().BeFalse("CMYK is not a grey or RGB space");
        var lab = PdfColorSpace.FromName("Lab");
        RawSampleImageDecoder.TryInterpretOpaqueInPlace(bitmap, lab, 3, CancellationToken.None)
            .Should().BeFalse("one pixel is not opaque");
        bitmap.GetPixel(0, 0).Should().Be(new SKColor(10, 20, 30, 255));
    }

    [Fact]
    public void Reduction_PastTheTapBound_StillAverages()
    {
        const int source = 3200;
        var samples = Enumerable.Range(0, source).Select(i => (byte)(i % 4 == 0 ? 0 : 255)).ToArray();

        using var bitmap = RawSampleImageDecoder.Decode(new RawSampleImageDecodeRequest(
            samples, source, 1, 8, PdfColorSpace.DeviceGray, 1, DecodeArray: null, ColorKeyMask: null,
            TargetWidth: 100, TargetHeight: 1));

        var mean = Enumerable.Range(0, 100).Average(x => (double)bitmap!.GetPixel(x, 0).Red);
        mean.Should().BeInRange(181, 201, "the taps must see the lines in proportion, not miss them");
    }

    /// <summary>
    /// The average is over COLOURS, after the palette lookup: an Indexed sample is a
    /// palette index, and the mean of indices 0 and 2 is entry 1, an unrelated colour.
    /// Red and blue average to purple whatever entry 1 holds.
    /// </summary>
    [Fact]
    public void Reduction_OfAnIndexedImage_AveragesPaletteColoursNotIndices()
    {
        using var document = Excise.Core.Document.PdfDocument.CreateNew();
        var indexed = PdfColorSpace.Parse(
            new Excise.Objects.Primitives.PdfArray(
                new Excise.Objects.Primitives.PdfName("Indexed"),
                new Excise.Objects.Primitives.PdfName("DeviceRGB"),
                new Excise.Objects.Primitives.PdfInteger(2),
                new Excise.Objects.Primitives.PdfString(new byte[] { 255, 0, 0, 0, 255, 0, 0, 0, 255 }, isHex: true)),
            document);

        using var bitmap = RawSampleImageDecoder.Decode(new RawSampleImageDecodeRequest(
            Samples: new byte[] { 0, 2, 2, 0 },
            Width: 2,
            Height: 2,
            BitsPerComponent: 8,
            ColorSpace: indexed,
            ComponentsPerPixel: 1,
            DecodeArray: null,
            ColorKeyMask: null,
            TargetWidth: 1,
            TargetHeight: 1));

        var pixel = bitmap!.GetPixel(0, 0);
        ((int)pixel.Red).Should().BeInRange(127, 128);
        ((int)pixel.Green).Should().Be(0, "palette entry 1 (green) must not appear");
        ((int)pixel.Blue).Should().BeInRange(127, 128);
    }

    /// <summary>
    /// A colour-keyed pixel (§8.9.6.4) contributes transparency to the average, so
    /// half a footprint keyed out is half transparent, premultiplied.
    /// </summary>
    [Fact]
    public void Reduction_WithAColourKey_AveragesCoverage()
    {
        using var bitmap = RawSampleImageDecoder.Decode(new RawSampleImageDecodeRequest(
            Samples: new byte[] { 0, 200 },
            Width: 2,
            Height: 1,
            BitsPerComponent: 8,
            ColorSpace: PdfColorSpace.DeviceGray,
            ComponentsPerPixel: 1,
            DecodeArray: null,
            ColorKeyMask: [200, 200],
            TargetWidth: 1,
            TargetHeight: 1));

        var premultiplied = SkiaBitmapPixelBuffer.GetWritableSpan(bitmap!).ToArray();
        premultiplied.Should().Equal(new byte[] { 0, 0, 0, 128 }, "black at half coverage; the keyed grey adds nothing");
    }

    [Fact]
    public void TargetAtOrAboveSourceSizeDecodesAtFullSourceResolution()
    {
        // A target equal to (or larger than) the source must never trigger
        // subsampling and must never upscale past the source grid — pins the
        // clamp-to-source behaviour that keeps a full-resolution render
        // (e.g. an image at its own native DPI) byte-identical to omitting
        // TargetWidth/TargetHeight entirely.
        var samples = new byte[] { 255, 0, 0, 0, 255, 0 };
        RawSampleImageDecodeRequest Request(int? targetWidth, int? targetHeight) => new(
            Samples: samples,
            Width: 2,
            Height: 1,
            BitsPerComponent: 8,
            ColorSpace: PdfColorSpace.DeviceRGB,
            ComponentsPerPixel: 3,
            DecodeArray: null,
            ColorKeyMask: null,
            TargetWidth: targetWidth,
            TargetHeight: targetHeight);

        using var withoutTarget = RawSampleImageDecoder.Decode(Request(null, null));
        using var equalTarget = RawSampleImageDecoder.Decode(Request(2, 1));
        using var largerTarget = RawSampleImageDecoder.Decode(Request(500, 500));

        withoutTarget.Should().NotBeNull();
        equalTarget.Should().NotBeNull();
        largerTarget.Should().NotBeNull();

        equalTarget!.Width.Should().Be(2);
        equalTarget.Height.Should().Be(1);
        largerTarget!.Width.Should().Be(2, "a larger target must clamp to the source width, never upscale");
        largerTarget.Height.Should().Be(1, "a larger target must clamp to the source height, never upscale");

        equalTarget.GetPixel(0, 0).Should().Be(withoutTarget!.GetPixel(0, 0));
        equalTarget.GetPixel(1, 0).Should().Be(withoutTarget.GetPixel(1, 0));
        largerTarget.GetPixel(0, 0).Should().Be(withoutTarget.GetPixel(0, 0));
        largerTarget.GetPixel(1, 0).Should().Be(withoutTarget.GetPixel(1, 0));
    }

    // ---- #1470: identity /Decode on Indexed images ----------------------

    private static PdfColorSpace CreateIndexedRgb(Excise.Core.Document.PdfDocument document, int hival)
    {
        // A deliberately non-monotonic palette so a wrong index is visible.
        var lookup = new byte[(hival + 1) * 3];
        for (var i = 0; i <= hival; i++)
        {
            lookup[i * 3] = (byte)((i * 37) % 256);
            lookup[(i * 3) + 1] = (byte)((i * 91 + 13) % 256);
            lookup[(i * 3) + 2] = (byte)(255 - ((i * 53) % 256));
        }

        return PdfColorSpace.Parse(
            new Excise.Objects.Primitives.PdfArray(
                new Excise.Objects.Primitives.PdfName("Indexed"),
                new Excise.Objects.Primitives.PdfName("DeviceRGB"),
                new Excise.Objects.Primitives.PdfInteger(hival),
                new Excise.Objects.Primitives.PdfString(lookup, isHex: true)),
            document);
    }

    private static byte[] PixelBytes(SKBitmap bitmap)
        => SkiaBitmapPixelBuffer.GetWritableSpan(bitmap).ToArray();

    [Fact]
    public void IdentityDecodeOnIndexed8BitIsPixelIdenticalToNoDecode()
    {
        using var document = Excise.Core.Document.PdfDocument.CreateNew();
        var indexed = CreateIndexedRgb(document, 255);
        var samples = new byte[16 * 16];
        for (var i = 0; i < samples.Length; i++)
            samples[i] = (byte)i;

        RawSampleImageDecodeRequest Request(double[]? decode) => new(
            Samples: samples,
            Width: 16,
            Height: 16,
            BitsPerComponent: 8,
            ColorSpace: indexed,
            ComponentsPerPixel: 1,
            DecodeArray: decode,
            ColorKeyMask: null);

        RawSampleImageDecoder.IsIdentityIndexedDecodeArray(indexed, 8, [0, 255])
            .Should().BeTrue("[0 255] is the Indexed 8-bit default and must take the palette-table path");

        using var withoutDecode = RawSampleImageDecoder.Decode(Request(null));
        using var withIdentity = RawSampleImageDecoder.Decode(Request([0, 255]));

        withoutDecode.Should().NotBeNull();
        withIdentity.Should().NotBeNull();
        PixelBytes(withIdentity!).Should().Equal(PixelBytes(withoutDecode!));
    }

    [Fact]
    public void IdentityDecodeOnIndexed4BitIsPixelIdenticalToNoDecode()
    {
        using var document = Excise.Core.Document.PdfDocument.CreateNew();
        var indexed = CreateIndexedRgb(document, 15);
        // 15 pixels cycling through the 4-bit indices, packed two to a byte;
        // an odd width so every row carries a padding nibble.
        const int width = 5;
        const int height = 3;
        var samples = new byte[((width * 4) + 7) / 8 * height];
        var index = 0;
        for (var row = 0; row < height; row++)
        {
            var rowStart = row * (((width * 4) + 7) / 8);
            for (var column = 0; column < width; column++)
            {
                var bit = column * 4;
                samples[rowStart + (bit / 8)] |= (byte)((index++ % 16) << (4 - (bit % 8)));
            }
        }

        RawSampleImageDecodeRequest Request(double[]? decode) => new(
            Samples: samples,
            Width: width,
            Height: height,
            BitsPerComponent: 4,
            ColorSpace: indexed,
            ComponentsPerPixel: 1,
            DecodeArray: decode,
            ColorKeyMask: null);

        RawSampleImageDecoder.IsIdentityIndexedDecodeArray(indexed, 4, [0, 15])
            .Should().BeTrue("[0 15] is the Indexed 4-bit default and must take the palette-table path");

        using var withoutDecode = RawSampleImageDecoder.Decode(Request(null));
        using var withIdentity = RawSampleImageDecoder.Decode(Request([0, 15]));

        withoutDecode.Should().NotBeNull();
        withIdentity.Should().NotBeNull();
        PixelBytes(withIdentity!).Should().Equal(PixelBytes(withoutDecode!));
    }

    [Fact]
    public void NonIdentityOrNonIndexedDecodeKeepsTheGeneralPath()
    {
        using var document = Excise.Core.Document.PdfDocument.CreateNew();
        var indexed = CreateIndexedRgb(document, 255);

        // Non-identity arrays on Indexed.
        RawSampleImageDecoder.IsIdentityIndexedDecodeArray(indexed, 8, [255, 0]).Should().BeFalse();
        RawSampleImageDecoder.IsIdentityIndexedDecodeArray(indexed, 8, [0, 15]).Should().BeFalse(
            "[0 15] is only the default at 4 bpc");
        RawSampleImageDecoder.IsIdentityIndexedDecodeArray(indexed, 4, [0, 255]).Should().BeFalse(
            "[0 255] is not the default at 4 bpc");
        RawSampleImageDecoder.IsIdentityIndexedDecodeArray(indexed, 8, [0, 255, 0, 255]).Should().BeFalse(
            "only an exactly two-element array is recognised");
        RawSampleImageDecoder.IsIdentityIndexedDecodeArray(indexed, 8, [0, 254.99999]).Should().BeFalse(
            "the comparison is exact, not tolerant");
        RawSampleImageDecoder.IsIdentityIndexedDecodeArray(indexed, 16, [0, 65535]).Should().BeFalse(
            "only bpc <= 8 is recognised");
        RawSampleImageDecoder.IsIdentityIndexedDecodeArray(indexed, 8, null).Should().BeFalse();

        // Identity arrays on continuous colour spaces stay on the general path.
        RawSampleImageDecoder.IsIdentityIndexedDecodeArray(PdfColorSpace.DeviceGray, 8, [0, 255]).Should().BeFalse();
        RawSampleImageDecoder.IsIdentityIndexedDecodeArray(PdfColorSpace.DeviceGray, 8, [0, 1]).Should().BeFalse();
        RawSampleImageDecoder.IsIdentityIndexedDecodeArray(PdfColorSpace.DeviceRGB, 8, [0, 1, 0, 1, 0, 1]).Should().BeFalse();

        // And a non-identity Indexed array is still honoured: [255 0] reverses
        // the index, so pixel 0 must read palette entry 255, not entry 0.
        var samples = new byte[] { 0, 255 };
        using var reversed = RawSampleImageDecoder.Decode(new RawSampleImageDecodeRequest(
            Samples: samples,
            Width: 2,
            Height: 1,
            BitsPerComponent: 8,
            ColorSpace: indexed,
            ComponentsPerPixel: 1,
            DecodeArray: [255, 0],
            ColorKeyMask: null));
        using var plain = RawSampleImageDecoder.Decode(new RawSampleImageDecodeRequest(
            Samples: samples,
            Width: 2,
            Height: 1,
            BitsPerComponent: 8,
            ColorSpace: indexed,
            ComponentsPerPixel: 1,
            DecodeArray: null,
            ColorKeyMask: null));

        reversed.Should().NotBeNull();
        plain.Should().NotBeNull();
        reversed!.GetPixel(0, 0).Should().Be(plain!.GetPixel(1, 0));
        reversed.GetPixel(1, 0).Should().Be(plain.GetPixel(0, 0));
    }

    [Fact]
    public void CancellationIsPropagatedInsteadOfReportedAsMalformedData()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var act = () => RawSampleImageDecoder.Decode(new RawSampleImageDecodeRequest(
            Samples: new byte[] { 0 },
            Width: 1,
            Height: 1,
            BitsPerComponent: 8,
            ColorSpace: PdfColorSpace.DeviceGray,
            ComponentsPerPixel: 1,
            DecodeArray: null,
            ColorKeyMask: null,
            CancellationToken: cancellation.Token));

        act.Should().Throw<OperationCanceledException>();
    }
}
