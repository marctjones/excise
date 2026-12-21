using System.IO.Compression;
using System.Text;
using AwesomeAssertions;
using Excise.Core.ColorSpaces;
using Excise.Core.Document;
using Excise.Core.Primitives;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Images;

/// <summary>
/// #2352: a band render reduces and converts only the target pixels its clip can
/// show. The bitmap keeps the whole target size and draws where it always drew, so
/// what these pin is that every filled pixel is the byte the whole decode gives,
/// on each reduction path, and that a band render is the matching crop of the
/// full-page render.
/// </summary>
[Trait("Kind", "Unit")]
public class BandDecodeWindowTests
{
    /// <summary>
    /// Through the source reduction (below 2:1) and through a level (2:1 and
    /// smaller), for the source-space CMYK average, a grey table, an Indexed
    /// palette and a packed 4 bpc table, with windows on an edge and inside.
    /// </summary>
    [Theory]
    [InlineData("DeviceCMYK", 8, 4, 300, 220, 200, 150, 13, 40, 120, 97)]
    [InlineData("DeviceCMYK", 8, 4, 600, 600, 100, 100, 0, 0, 37, 100)]
    [InlineData("DeviceGray", 8, 1, 333, 241, 290, 201, 150, 3, 290, 77)]
    [InlineData("DeviceGray", 8, 1, 640, 480, 150, 110, 5, 60, 149, 61)]
    [InlineData("Indexed", 8, 1, 400, 300, 310, 260, 100, 100, 200, 180)]
    [InlineData("Indexed", 8, 1, 800, 600, 190, 140, 70, 0, 190, 140)]
    [InlineData("DeviceGray", 4, 1, 330, 300, 230, 170, 1, 1, 50, 169)]
    public void AWindowedDecode_FillsTheWindowWithTheWholeDecodesBytes_AndLeavesTheRestClear(
        string space, int bitsPerComponent, int components, int width, int height,
        int targetWidth, int targetHeight, int left, int top, int right, int bottom)
    {
        using var document = PdfDocument.CreateNew();
        var rowBytes = ((width * components * bitsPerComponent) + 7) / 8;
        var request = new RawSampleImageDecodeRequest(
            Samples: Random(rowBytes * height, seed: width + targetWidth),
            Width: width,
            Height: height,
            BitsPerComponent: bitsPerComponent,
            ColorSpace: space switch
            {
                "DeviceGray" => PdfColorSpace.DeviceGray,
                "Indexed" => IndexedRgb(document),
                _ => PdfColorSpace.DeviceCMYK,
            },
            ComponentsPerPixel: components,
            DecodeArray: null,
            ColorKeyMask: null,
            TargetWidth: targetWidth,
            TargetHeight: targetHeight);
        var window = new SKRectI(left, top, right, bottom);

        using var whole = RawSampleImageDecoder.DecodeForDraw(request);
        using var windowed = RawSampleImageDecoder.DecodeForDraw(request with { TargetWindow = window });

        whole.Should().NotBeNull();
        windowed.Should().NotBeNull();
        (windowed!.Width, windowed.Height).Should().Be((targetWidth, targetHeight), "the bitmap keeps the whole grid");
        var wholeBytes = whole!.Bytes;
        var windowedBytes = windowed.Bytes;
        for (var y = 0; y < targetHeight; y++)
        {
            for (var x = 0; x < targetWidth; x++)
            {
                var i = ((y * targetWidth) + x) * 4;
                var expected = window.Contains(x, y)
                    ? wholeBytes.AsSpan(i, 4).ToArray()
                    : new byte[4];
                windowedBytes.AsSpan(i, 4).ToArray().Should().Equal(expected, $"pixel ({x}, {y})");
            }
        }
    }

    /// <summary>
    /// A band over part of an image is the crop of the full-page render, kept
    /// (the viewer, which reads kept levels) and released (the CLI), for a draw
    /// through a level and one below 2:1. At 72 dpi with whole-point clips the
    /// band's pixel grid is the page's, so the bytes must match exactly.
    /// </summary>
    [Theory]
    [InlineData(600, false)]
    [InlineData(600, true)]
    [InlineData(150, false)]
    [InlineData(150, true)]
    public void ABandRender_IsTheCropOfTheFullPageRender(int side, bool release)
    {
        var bytes = ImageDocument(side, Random(side * side * 4, seed: side));
        using var fullDocument = PdfDocument.Open(bytes);
        using var full = Render(fullDocument, release, clip: null);

        // Bands that cut the image (drawn at 50..150 pt) on each side and inside it.
        foreach (var clip in new[]
                 {
                     new SKRect(0, 0, 200, 87), new SKRect(0, 113, 200, 200),
                     new SKRect(0, 0, 71, 200), new SKRect(90, 60, 130, 140),
                 })
        {
            using var document = PdfDocument.Open(bytes);
            using var band = Render(document, release, clip);

            // PDF y runs up: the clip's device rows start at 200 - Bottom.
            var deviceLeft = (int)clip.Left;
            var deviceTop = 200 - (int)clip.Bottom;
            (band.Width, band.Height).Should().Be(((int)clip.Width, (int)clip.Height));
            for (var y = 0; y < band.Height; y++)
            {
                for (var x = 0; x < band.Width; x++)
                {
                    band.GetPixel(x, y).Should().Be(
                        full.GetPixel(deviceLeft + x, deviceTop + y), $"band {clip} pixel ({x}, {y})");
                }
            }
        }
    }

    private static SKBitmap Render(PdfDocument document, bool release, SKRect? clip)
        => new SkiaRenderer().RenderPage(document.Pages[0], new RenderOptions
        {
            Dpi = 72,
            AntiAlias = false,
            ClipRect = clip,
            ReleaseDecodedImageSamples = release,
            ImageSampleStreamSink = release ? null : new HashSet<PdfStream>(ReferenceEqualityComparer.Instance),
        });

    /// <summary>A side x side CMYK image drawn 100 pt square at (50, 50) on a 200 pt page.</summary>
    private static byte[] ImageDocument(int side, byte[] cmyk)
    {
        using var doc = PdfDocument.CreateNew();
        var dict = new PdfDictionary();
        dict.SetName("Type", "XObject");
        dict.SetName("Subtype", "Image");
        dict.SetInt("Width", side);
        dict.SetInt("Height", side);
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
