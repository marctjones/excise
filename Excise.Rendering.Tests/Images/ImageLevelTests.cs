using System.IO.Compression;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Objects.ColorSpaces;
using Excise.Objects.Primitives;
using Excise.Rendering.Images.Decoding;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Images;

/// <summary>
/// #2354: a draw at about 2:1 or smaller reads a shrunk level of the image. What these pin:
/// the pixel rule (an odd edge pixel weighs half; below 2:1 nothing changes), that
/// the bytes never depend on what is kept (built from the array, from a stream, at
/// once or a level at a time), that the viewer keeps levels and lets the full-size
/// samples go, and that a rewritten image (a redaction) is never drawn from stale
/// levels.
/// </summary>
[Trait("Kind", "Unit")]
public class ImageLevelTests
{
    [Theory]
    [InlineData(100, 100, 48, 48, 1)]
    [InlineData(100, 100, 49, 48, 0)] // the level must stay two pixels larger than the target
    [InlineData(100, 100, 23, 23, 2)]
    [InlineData(100, 100, 24, 23, 1)]
    [InlineData(300, 400, 36, 48, 2)] // 8.3:1, but level 3 (37 wide) is not 38: MuPDF reads level 2 too
    [InlineData(1000, 10, 3, 3, 1)]
    [InlineData(100_000, 100_000, 10, 10, 6)] // no deeper than 64:1
    [InlineData(100, 100, 100, 100, 0)]
    public void TheLevelRead_IsMuPdfsSubsampleFactor(int sw, int sh, int tw, int th, int expected)
        => RawSampleImageDecoder.LevelFor(sw, sh, tw, th).Should().Be(expected);

    [Fact]
    public void AnOddEdgePixel_WeighsHalf_SoTheAverageIsTheSourceAverage()
    {
        // Seven columns, the last 210 and the rest 0, drawn as one pixel. Level 1
        // holds 0, 0, 0 and 210, the last covering one column; weighing it half
        // gives 30, the true mean (a full weight would give 52).
        var samples = new byte[7 * 6];
        for (var row = 0; row < 6; row++)
            samples[(row * 7) + 6] = 210;
        var request = new RawSampleImageDecodeRequest(
            samples, 7, 6, 8, PdfColorSpace.DeviceGray, 1, null, null, TargetWidth: 1, TargetHeight: 1);
        RawSampleImageDecoder.LevelFor(7, 6, 1, 1).Should().Be(1);

        using var bitmap = RawSampleImageDecoder.TryDecodeThroughLevels(request);

        bitmap!.GetPixel(0, 0).Should().Be(new SKColor(30, 30, 30));
    }

    /// <summary>
    /// Level 1 against a plain reading of the rule, written here without the
    /// decoder's vector or table shortcuts: each level pixel is the rounded mean of
    /// the source pixels it covers (four, two at an odd edge, one at the corner),
    /// over raw samples for CMYK and over the palette's colours for Indexed.
    /// </summary>
    [Theory]
    [InlineData("DeviceCMYK")]
    [InlineData("Indexed")]
    public void LevelOne_IsTheRoundedMeanOfTheSourcePixelsEachLevelPixelCovers(string space)
    {
        using var document = PdfDocument.CreateNew();
        const int width = 37, height = 23;
        var indexed = space == "Indexed";
        var colorSpace = indexed ? IndexedRgb(document) : PdfColorSpace.DeviceCMYK;
        var comps = indexed ? 1 : 4;
        var samples = Random(width * height * comps, seed: 17);
        var request = new RawSampleImageDecodeRequest(samples, width, height, 8, colorSpace, comps, null, null);

        var levels = RawSampleImageDecoder.BuildLevels(request, 1)!;
        const int channels = 4;
        var level = levels.Get(1);

        var levelWidth = (width + 1) / 2;
        for (var ly = 0; ly < (height + 1) / 2; ly++)
        {
            for (var lx = 0; lx < levelWidth; lx++)
            {
                for (var c = 0; c < channels; c++)
                {
                    int sum = 0, count = 0;
                    for (var sy = ly * 2; sy < Math.Min(height, (ly * 2) + 2); sy++)
                    {
                        for (var sx = lx * 2; sx < Math.Min(width, (lx * 2) + 2); sx++)
                        {
                            var sample = samples[(((sy * width) + sx) * comps) + (indexed ? 0 : c)];
                            sum += indexed ? PaletteByte(sample, c) : sample;
                            count++;
                        }
                    }

                    level[(((ly * levelWidth) + lx) * channels) + c].Should().Be((byte)((sum + (count / 2)) / count),
                        $"level pixel ({lx},{ly}) channel {c}");
                }
            }
        }
    }

    // IndexedRgb's palette, premultiplied and opaque.
    private static int PaletteByte(byte index, int channel) => channel switch
    {
        0 => (index * 37) % 256,
        1 => ((index * 91) + 13) % 256,
        2 => 255 - ((index * 53) % 256),
        _ => 255,
    };

    [Fact]
    public void ADrawBelowTwoToOne_ReducesFromTheSource_AsBefore()
    {
        var samples = Random(30 * 30 * 4, seed: 1);
        var request = new RawSampleImageDecodeRequest(
            samples, 30, 30, 8, PdfColorSpace.DeviceCMYK, 4, null, null, TargetWidth: 20, TargetHeight: 20);

        RawSampleImageDecoder.TryDecodeThroughLevels(request).Should().BeNull();
        using var direct = RawSampleImageDecoder.Decode(request);
        using var drawn = RawSampleImageDecoder.DecodeForDraw(request);
        drawn!.Bytes.Should().Equal(direct!.Bytes);
    }

    public static IEnumerable<object[]> Formats()
    {
        yield return ["DeviceCMYK", 8, 4];
        yield return ["DeviceRGB", 8, 3];
        yield return ["DeviceGray", 8, 1];
        yield return ["DeviceRGB", 16, 3];
        yield return ["Indexed", 8, 1];
        yield return ["DeviceGray", 4, 1]; // fewer than 8 bits a pixel: no levels, the direct path
    }

    /// <summary>
    /// The CLI streams, the viewer keeps level 1 and builds deeper levels on use, a
    /// one-shot materialised draw builds what it needs: all three must agree. The
    /// sides are odd, so partly covered last rows and columns are crossed, and the CMYK
    /// and 16-bit images are larger than one streamed chunk, so chunk seams are too.
    /// </summary>
    [Theory]
    [MemberData(nameof(Formats))]
    public void ThePixels_DoNotDependOnHowTheLevelsWereBuilt(string space, int bpc, int comps)
    {
        using var document = PdfDocument.CreateNew();
        var colorSpace = space == "Indexed" ? IndexedRgb(document) : ColorSpace(space);
        const int width = 1501, height = 1601;
        var rowBytes = ((width * comps * bpc) + 7) / 8;
        var samples = Random(rowBytes * height, seed: comps * 31 + bpc);
        var request = new RawSampleImageDecodeRequest(
            samples, width, height, bpc, colorSpace, comps, null, null, TargetWidth: 173, TargetHeight: 91);
        RawSampleImageDecoder.LevelFor(width, height, 173, 91).Should().Be(3);

        using var drawn = RawSampleImageDecoder.DecodeForDraw(request);
        using var streamed = RawSampleImageDecoder.DecodeStreamedSubsampled(new MemoryStream(samples), request with { Samples = [] });
        streamed!.Bytes.Should().Equal(drawn!.Bytes, "the streamed draw reads the same level");

        var levelOne = RawSampleImageDecoder.BuildLevels(request, 1);
        if (bpc * comps < 8)
        {
            levelOne.Should().BeNull("an RGBA level would hold more than the samples");
            return;
        }

        using var fromKept = RawSampleImageDecoder.DecodeFromLevels(levelOne!, request with { Samples = [] }, 3, 173, 91);
        fromKept!.Bytes.Should().Equal(drawn.Bytes, "levels 2 and 3 built later from a kept level 1");
    }

    [Fact]
    public void TheViewer_KeepsLevels_LetsTheSamplesGo_AndDrawsWhatACliRenderDraws()
    {
        var bytes = LargeImageDocument(Random(Side * Side * 4, seed: 5));

        using var viewer = PdfDocument.Open(bytes);
        var image = ImageOf(viewer);
        using var first = Render(viewer, release: false);

        image.IsDecoded.Should().BeFalse("level 1 exists, so the full-size samples were released");
        ImageLevelCache.BytesOf(image).Should().BeGreaterThan(0).And.BeLessThan(Side * Side * 4 / 3);

        using var second = Render(viewer, release: false);
        image.IsDecoded.Should().BeFalse("a draw at about 2:1 or smaller never inflates them again");
        second.Bytes.Should().Equal(first.Bytes);

        using var cli = PdfDocument.Open(bytes);
        using var streamed = Render(cli, release: true);
        streamed.Bytes.Should().Equal(first.Bytes, "kept or not, the pixels are the level rule's");
    }

    /// <summary>
    /// A redaction rewrites an image's samples through SetDecodedData and keeps the
    /// encoded bytes. Levels built from the old samples must not survive it: the
    /// viewer would go on showing the image the user just redacted. Oracle: a
    /// document built with the new samples from the start.
    /// </summary>
    [Fact]
    public void ARewrittenImage_IsNeverDrawnFromLevelsOfItsOldSamples()
    {
        var original = Random(Side * Side * 4, seed: 9);
        var rewritten = new byte[original.Length]; // all zero: white in CMYK

        using var viewer = PdfDocument.Open(LargeImageDocument(original));
        var image = ImageOf(viewer);
        using var before = Render(viewer, release: false);
        ImageLevelCache.BytesOf(image).Should().BeGreaterThan(0);

        image.SetDecodedData(rewritten);
        using var after = Render(viewer, release: false);

        using var oracleDocument = PdfDocument.Open(LargeImageDocument(rewritten));
        using var oracle = Render(oracleDocument, release: true);
        after.Bytes.Should().Equal(oracle.Bytes);
        after.Bytes.Should().NotEqual(before.Bytes);
        image.DecodedData.Should().BeSameAs(rewritten, "a rewritten stream is never released");
    }

    private const int Side = 600;

    private static SKBitmap Render(PdfDocument document, bool release)
        => new SkiaRenderer().RenderPage(document.Pages[0], new RenderOptions
        {
            Dpi = 72,
            ReleaseDecodedImageSamples = release,
            ImageSampleStreamSink = release ? null : new HashSet<PdfStream>(ReferenceEqualityComparer.Instance),
        });

    private static PdfStream ImageOf(PdfDocument document)
    {
        var resources = (PdfDictionary)document.Resolve(document.Pages[0].Dictionary["Resources"])!;
        var xobjects = (PdfDictionary)document.Resolve(resources["XObject"])!;
        return (PdfStream)document.Resolve(xobjects["Im0"])!;
    }

    /// <summary>A 600x600 CMYK image drawn 100 pt square at 72 dpi: level 2.</summary>
    private static byte[] LargeImageDocument(byte[] cmyk)
    {
        using var doc = PdfDocument.CreateNew();
        var dict = new PdfDictionary();
        dict.SetName("Type", "XObject");
        dict.SetName("Subtype", "Image");
        dict.SetInt("Width", Side);
        dict.SetInt("Height", Side);
        dict.SetInt("BitsPerComponent", 8);
        dict.SetName("ColorSpace", "DeviceCMYK");
        dict.SetName("Filter", "FlateDecode");
        var imageRef = doc.AddIndirectObject(new PdfStream(dict, Flate(cmyk)));

        var page = doc.Pages.AddBlank(200, 200);
        var xobjects = new PdfDictionary();
        xobjects["Im0"] = imageRef;
        var resources = new PdfDictionary();
        resources["XObject"] = xobjects;
        page.Dictionary["Resources"] = resources;
        page.SetContentStreamBytes(Encoding.ASCII.GetBytes("q 100 0 0 100 50 50 cm /Im0 Do Q"));
        return doc.SaveToBytes();
    }

    private static PdfColorSpace ColorSpace(string name) => name switch
    {
        "DeviceGray" => PdfColorSpace.DeviceGray,
        "DeviceRGB" => PdfColorSpace.DeviceRGB,
        _ => PdfColorSpace.DeviceCMYK,
    };

    private static PdfColorSpace IndexedRgb(PdfDocument document)
    {
        var lookup = new byte[256 * 3];
        for (var i = 0; i < 256; i++)
        {
            lookup[i * 3] = (byte)((i * 37) % 256);
            lookup[(i * 3) + 1] = (byte)((i * 91 + 13) % 256);
            lookup[(i * 3) + 2] = (byte)(255 - ((i * 53) % 256));
        }

        return PdfColorSpace.Parse(
            new PdfArray(new PdfName("Indexed"), new PdfName("DeviceRGB"), new PdfInteger(255), new PdfString(lookup, isHex: true)),
            document);
    }

    private static byte[] Random(int length, int seed)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    private static byte[] Flate(byte[] data)
    {
        using var output = new MemoryStream();
        using (var z = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true))
            z.Write(data);
        return output.ToArray();
    }
}
