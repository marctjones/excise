using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Rendering.Images.Decoding;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Images;

/// <summary>
/// #1437 asked whether <see cref="SkiaRenderer.RenderPage(PdfPage, RenderOptions)"/>
/// is LOSSY for the shape a scanned page actually has -- one full-page image
/// XObject painted by a single <c>Do</c>, nothing else -- on the theory that
/// recompositing through the graphics pipeline (resample, colour convert,
/// anti-alias) degrades the pixels an OCR engine then has to read, and that a
/// caller therefore needs a separate "hand me the decoded scan" API.
///
/// These tests are that measurement. The ground truth is NOT excise's own
/// decoder: the fixture stream is UNCOMPRESSED, unfiltered RGB24 / 1-bpc gray,
/// so the bytes written into the PDF ARE the pixels, and the comparison is
/// against the byte array this file constructed.
///
/// Measured result (see the assertions): at 1:1 -- the image's native pixel
/// grid mapped onto the same number of device pixels, which is what a 300 DPI
/// render produces for a 300 DPI scan -- the
/// render is BIT-EXACT. Not "close", not "rounding": every channel of every
/// pixel matches, on a 1-pixel checkerboard, which is the pattern a resampling
/// filter cannot survive.
///
/// The rest of the tests pin the rest of the answer, because "lossless" on its
/// own would be misleading in both directions.
///
/// 1:1 is REACHABLE through existing public API -- the image XObject's native
/// pixel size is readable off the page, so a caller derives the DPI that maps
/// it one-to-one. That is what makes the proposed <c>GetImages()</c> redundant
/// rather than merely unnecessary: it would return bytes the caller can
/// already obtain.
///
/// And the pipeline is lossless AT 1:1 ONLY. Below it, every codec averages
/// each device pixel's footprint (#2228): the raw-sample decoders box-filter,
/// a JPEG reduces in the DCT domain and through Skia's filtered resize, and a
/// bitmap that still reaches the device larger than its device size is drawn
/// with mipmaps. The point-sampled reduction this file used to measure dropped
/// thin lines and broke up scanned text where mutool and pdftocairo average.
/// </summary>
[Trait("Kind", "Unit")]
public class FullPageImageRenderFidelityTests
{
    private readonly ITestOutputHelper _output;

    public FullPageImageRenderFidelityTests(ITestOutputHelper output) => _output = output;

    private const int ImageWidth = 300;
    private const int ImageHeight = 400;

    // Page points chosen so the image maps 1:1 at 300 DPI (300 px / (300/72) = 72 pt).
    private const int PageWidthPoints = 72;
    private const int PageHeightPoints = 96;

    /// <summary>
    /// A deliberately resampling-hostile pattern: a 1-pixel checkerboard of
    /// saturated colours over most of the field, plus single-pixel black and
    /// white runs. Any filtering wider than one texel shows up as a delta.
    /// </summary>
    private static byte[] BuildRgbPattern()
    {
        var rgb = new byte[ImageWidth * ImageHeight * 3];
        for (var y = 0; y < ImageHeight; y++)
        {
            for (var x = 0; x < ImageWidth; x++)
            {
                var i = ((y * ImageWidth) + x) * 3;
                if (((x + y) & 1) == 0)
                {
                    // Alternating pixel: pure black.
                    rgb[i] = 0;
                    rgb[i + 1] = 0;
                    rgb[i + 2] = 0;
                }
                else
                {
                    // Alternating pixel: a value that varies across the field so
                    // a shifted sample is distinguishable from a filtered one.
                    rgb[i] = (byte)(x * 7 % 256);
                    rgb[i + 1] = (byte)(y * 11 % 256);
                    rgb[i + 2] = (byte)((x + y) * 3 % 256);
                }
            }
        }

        return rgb;
    }

    [Fact]
    public void FullPageRgbImage_RenderedAtItsNativeResolution_IsPixelIdenticalToTheSourceBytes()
    {
        var rgb = BuildRgbPattern();
        var pdf = BuildImagePdf(
            PageWidthPoints,
            PageHeightPoints,
            $"/Width {ImageWidth} /Height {ImageHeight} /ColorSpace /DeviceRGB /BitsPerComponent 8",
            rgb);

        // Default RenderOptions apart from the DPI: anti-aliasing stays ON,
        // which is what a real caller gets.
        using var bitmap = Render(pdf, dpi: 300);

        bitmap.Width.Should().Be(ImageWidth, "300 DPI over a 72 pt page is exactly the image's pixel width");
        bitmap.Height.Should().Be(ImageHeight);

        var stats = Compare(bitmap, rgb, ImageWidth, ImageHeight);
        _output.WriteLine(
            $"1:1 render, AntiAlias=on: {stats.Identical}/{stats.Total} pixels identical, " +
            $"max per-channel delta {stats.MaxDelta}, non-opaque pixels {stats.NonOpaque}");

        stats.NonOpaque.Should().Be(0, "an opaque image over opaque paper must render fully opaque");
        stats.MaxDelta.Should().Be(0,
            "at 1:1 the graphics pipeline must not alter a single channel -- this is the measurement #1437 asked for");
        stats.Identical.Should().Be(stats.Total);
    }

    [Fact]
    public void FullPageBilevelImage_RenderedAtItsNativeResolution_IsPixelIdenticalToTheSourceBytes()
    {
        // 1 bit per component DeviceGray -- the shape a real bilevel scan has,
        // and the one where any filtering would produce grey where the source
        // has only black and white.
        var rowBytes = (ImageWidth + 7) / 8;
        var packed = new byte[rowBytes * ImageHeight];
        for (var y = 0; y < ImageHeight; y++)
        {
            for (var x = 0; x < ImageWidth; x++)
            {
                // Vertical 1-pixel stripes crossed with horizontal bands.
                var white = ((x & 1) == 0) ^ ((y / 3 & 1) == 0);
                if (white)
                    packed[(y * rowBytes) + (x / 8)] |= (byte)(0x80 >> (x % 8));
            }
        }

        var pdf = BuildImagePdf(
            PageWidthPoints,
            PageHeightPoints,
            $"/Width {ImageWidth} /Height {ImageHeight} /ColorSpace /DeviceGray /BitsPerComponent 1",
            packed);

        using var bitmap = Render(pdf, dpi: 300);
        bitmap.Width.Should().Be(ImageWidth);
        bitmap.Height.Should().Be(ImageHeight);

        var mismatches = 0;
        var greys = 0;
        var pixels = bitmap.Pixels;
        for (var y = 0; y < ImageHeight; y++)
        {
            for (var x = 0; x < ImageWidth; x++)
            {
                var bit = (packed[(y * rowBytes) + (x / 8)] >> (7 - (x % 8))) & 1;
                var expected = bit == 1 ? (byte)255 : (byte)0;
                var actual = pixels[(y * ImageWidth) + x];
                if (actual.Red != expected || actual.Green != expected || actual.Blue != expected)
                    mismatches++;
                if (actual.Red != 0 && actual.Red != 255)
                    greys++;
            }
        }

        _output.WriteLine(
            $"1:1 bilevel render: {mismatches} mismatched pixels of {ImageWidth * ImageHeight}, " +
            $"{greys} pixels that are neither black nor white");

        greys.Should().Be(0, "a bilevel scan rendered 1:1 must stay bilevel -- no filtering-induced grey");
        mismatches.Should().Be(0);
    }

    /// <summary>
    /// The other half of the #1437 answer, and the reason "lossless" alone
    /// would be a misleading close. The pipeline is lossless AT 1:1 ONLY.
    ///
    /// The source here is a 1-pixel black/white checkerboard, so the sampling
    /// kernel is directly readable off the output: an averaging downsample
    /// turns every 2x2 cell into mid-grey, a point sample keeps one of the two
    /// and produces no grey at all. mutool and pdftocairo average (#2228), so
    /// every output pixel is 127 or 128.
    /// </summary>
    [Fact]
    public void FullPageImage_RenderedBelowItsNativeResolution_IsAveraged_NotPointSampled()
    {
        var rgb = new byte[ImageWidth * ImageHeight * 3];
        for (var y = 0; y < ImageHeight; y++)
        {
            for (var x = 0; x < ImageWidth; x++)
            {
                var i = ((y * ImageWidth) + x) * 3;
                var v = ((x + y) & 1) == 0 ? (byte)0 : (byte)255;
                rgb[i] = v;
                rgb[i + 1] = v;
                rgb[i + 2] = v;
            }
        }

        var pdf = BuildImagePdf(
            PageWidthPoints,
            PageHeightPoints,
            $"/Width {ImageWidth} /Height {ImageHeight} /ColorSpace /DeviceRGB /BitsPerComponent 8",
            rgb);

        using var bitmap = Render(pdf, dpi: 150);
        bitmap.Width.Should().Be(ImageWidth / 2);
        bitmap.Height.Should().Be(ImageHeight / 2);

        var blacks = 0;
        var whites = 0;
        var greys = 0;
        foreach (var p in bitmap.Pixels)
        {
            if (p.Red == 0 && p.Green == 0 && p.Blue == 0) blacks++;
            else if (p.Red == 255 && p.Green == 255 && p.Blue == 255) whites++;
            else greys++;
        }

        var total = bitmap.Width * bitmap.Height;
        _output.WriteLine(
            $"2:1 downsample of a 1-px black/white checkerboard: {blacks} black, {whites} white, " +
            $"{greys} intermediate, of {total} output pixels");

        greys.Should().Be(total,
            "an averaging downsample turns every 2x2 checkerboard cell grey, as mutool and pdftocairo do; " +
            "a point sample would discard half the source rows and columns");
        foreach (var p in bitmap.Pixels)
            ((int)p.Red).Should().BeInRange(126, 129);
    }

    /// <summary>
    /// #1438 and #2228 — the minification kernel per codec, measured end to end
    /// against the references. The fixture is 20 px flat bands of two tones; a
    /// pixel between the tones is a band boundary that a device pixel straddles,
    /// so the count is the signature of the kernel. A box filter blends exactly
    /// one column per straddled boundary; a point sample blends none.
    ///
    /// <code>
    ///   dpi  output   mutool  pdftocairo
    ///   300  300x400      0       0     (1:1)
    ///   250  250x334   3340    3442
    ///   200  200x267   2670    2766
    ///   150  150x200      0       0     (2:1, boundaries fall on pixel edges)
    ///   100  100x134   1340    1372
    ///    75   75x100      0       0
    ///    50    50x67    670     686
    ///    36    36x48    576     576     (the ThumbnailCacheService DPI)
    ///    24    24x32    384     384
    /// </code>
    ///
    /// mutool 1.28.5 and pdftocairo 26.09 on the same image as an uncompressed
    /// DeviceRGB stream. The raw/Flate render must land within that range, and
    /// the DCT render of the same image must agree with it: a page must not
    /// render differently at reduced size depending only on how it was
    /// compressed (past 8:1 the JPEG's own 1/8 reduction blends differently, #1821).
    /// Before #2228 the raw path point-sampled and drew 117 at 250 dpi.
    /// </summary>
    [Fact]
    public void MinificationKernel_IsTheReferencesBoxFilter_ForRawAndDct()
    {
        const int bandWidth = 20;
        const byte dark = 24;
        const byte light = 200;

        byte Tone(int x) => (x / bandWidth % 2) == 0 ? dark : light;

        var rgb = new byte[ImageWidth * ImageHeight * 3];
        using var source = new SKBitmap(ImageWidth, ImageHeight, SKColorType.Rgba8888, SKAlphaType.Opaque);
        for (var y = 0; y < ImageHeight; y++)
        {
            for (var x = 0; x < ImageWidth; x++)
            {
                var v = Tone(x);
                var i = ((y * ImageWidth) + x) * 3;
                rgb[i] = rgb[i + 1] = rgb[i + 2] = v;
                source.SetPixel(x, y, new SKColor(v, v, v));
            }
        }

        using var encoded = SKImage.FromBitmap(source).Encode(SKEncodedImageFormat.Jpeg, 100);
        var jpeg = encoded.ToArray();

        var rawPdf = BuildImagePdf(
            PageWidthPoints, PageHeightPoints,
            $"/Width {ImageWidth} /Height {ImageHeight} /ColorSpace /DeviceRGB /BitsPerComponent 8",
            rgb);
        var dctPdf = BuildImagePdf(
            PageWidthPoints, PageHeightPoints,
            $"/Width {ImageWidth} /Height {ImageHeight} /ColorSpace /DeviceRGB " +
            "/BitsPerComponent 8 /Filter /DCTDecode",
            jpeg);

        _output.WriteLine("JPXDecode: unmeasured - no JPEG 2000 encoder on this machine");

        var references = new (int Dpi, int Mutool, int Pdftocairo)[]
        {
            (300, 0, 0), (250, 3340, 3442), (200, 2670, 2766), (150, 0, 0), (100, 1340, 1372),
            (75, 0, 0), (50, 670, 686), (36, 576, 576), (24, 384, 384),
        };
        foreach (var (dpi, mutool, pdftocairo) in references)
        {
            using var raw = Render(rawPdf, dpi: dpi);
            using var dct = Render(dctPdf, dpi: dpi);

            var rawBetween = PixelsBetweenTheTones(raw, dark, light);
            var dctBetween = PixelsBetweenTheTones(dct, dark, light);
            _output.WriteLine(
                $"dpi={dpi} out={raw.Width}x{raw.Height} raw={rawBetween} dct={dctBetween} " +
                $"mutool={mutool} pdftocairo={pdftocairo}");

            var slack = Math.Max(4, pdftocairo / 30);

            // #2354: a draw that reads a shrunk level (8:1 and past here: level 3,
            // whose pixels cover 8 columns, so half the 20-column band edges fall
            // inside one) spreads such an edge over two device pixels. MuPDF
            // subsamples the same way before it scales; its own scale kernel blends
            // less of it into the middle tones. Marc approved the moved pixels; the
            // bound still fails a point sample (no blends) and anything past 1.2x.
            var readsADeepLevel = RawSampleImageDecoder.LevelFor(ImageWidth, ImageHeight, raw.Width, raw.Height) >= 3;
            var upper = readsADeepLevel ? (pdftocairo * 6 / 5) + slack : pdftocairo + slack;
            rawBetween.Should().BeInRange(mutool - slack, upper,
                $"at {dpi} dpi the raw render must box-filter as the references do");

            // #1821: past 8:1 a JPEG decodes at the codec's 1/8 scale (whole 8x8
            // blocks averaged), then resizes the rest of the way, so its blend differs
            // from a box filter at the device grid (720 and 320 here, against 576 and
            // 384). It must still average.
            if (ImageWidth / 8 >= raw.Width)
            {
                dctBetween.Should().BeInRange(pdftocairo / 2, pdftocairo * 2,
                    $"at {dpi} dpi the JPEG's reduced decode must still average band boundaries");
            }
            else
            {
                dctBetween.Should().BeInRange(mutool - slack, pdftocairo + slack,
                    $"at {dpi} dpi the DCT render of the same image must reduce the same way");
            }
        }
    }

    /// <summary>
    /// Pixels whose grey level is neither band tone — the signature of a kernel
    /// that averages. The margin absorbs JPEG's own few units of error without
    /// absorbing a real blend between tones 176 apart.
    /// </summary>
    private static int PixelsBetweenTheTones(SKBitmap bitmap, byte dark, byte light)
    {
        const int margin = 24;
        var between = 0;
        foreach (var p in bitmap.Pixels)
        {
            var v = (p.Red + p.Green + p.Blue) / 3;
            if (Math.Abs(v - dark) > margin && Math.Abs(v - light) > margin)
                between++;
        }

        return between;
    }

    /// <summary>
    /// The codec a real scan actually uses. Everything else in this file is an
    /// unfiltered raw-sample image, which is the cleanest ground truth but is
    /// NOT what #1437's reporter has -- a scanned page is normally DCTDecode.
    /// Asserting the DCT case from the shape of the raw-sample result would be
    /// exactly the inference this codebase keeps getting burned by, so it is
    /// measured.
    ///
    /// The comparison isolates excise's PIPELINE from the JPEG DECODE: ground
    /// truth is the same JPEG bytes decoded directly, so a shared libjpeg
    /// cancels out on both sides and what remains is whatever the renderer
    /// added on top. Any IDCT rounding is common to both and cannot show up as
    /// a delta.
    /// </summary>
    [Fact]
    public void FullPageJpegImage_RenderedAtItsNativeResolution_AddsNothingOnTopOfTheDecode()
    {
        // A smooth gradient with structure -- a plausible scan, and a pattern
        // where any filtering or colour round-trip would show as a delta.
        using var source = new SKBitmap(ImageWidth, ImageHeight, SKColorType.Rgba8888, SKAlphaType.Opaque);
        for (var y = 0; y < ImageHeight; y++)
        {
            for (var x = 0; x < ImageWidth; x++)
            {
                var band = (y / 20 % 2) == 0 ? 40 : 0;
                source.SetPixel(x, y, new SKColor(
                    (byte)Math.Clamp((x * 255 / ImageWidth) + band, 0, 255),
                    (byte)(y * 255 / ImageHeight),
                    (byte)Math.Clamp(255 - (x * 255 / ImageWidth), 0, 255)));
            }
        }

        using var encoded = SKImage.FromBitmap(source).Encode(SKEncodedImageFormat.Jpeg, 100);
        var jpeg = encoded.ToArray();

        var pdf = BuildImagePdf(
            PageWidthPoints,
            PageHeightPoints,
            $"/Width {ImageWidth} /Height {ImageHeight} /ColorSpace /DeviceRGB " +
            "/BitsPerComponent 8 /Filter /DCTDecode",
            jpeg);

        using var rendered = Render(pdf, dpi: 300);
        rendered.Width.Should().Be(ImageWidth);
        rendered.Height.Should().Be(ImageHeight);

        // Ground truth: the same JPEG bytes, decoded outside the renderer.
        using var decoded = SKBitmap.Decode(jpeg);
        decoded.Should().NotBeNull();
        decoded!.Width.Should().Be(ImageWidth);

        var identical = 0;
        var maxDelta = 0;
        for (var y = 0; y < ImageHeight; y++)
        {
            for (var x = 0; x < ImageWidth; x++)
            {
                var a = rendered.GetPixel(x, y);
                var b = decoded.GetPixel(x, y);
                var delta = Math.Max(
                    Math.Abs(a.Red - b.Red),
                    Math.Max(Math.Abs(a.Green - b.Green), Math.Abs(a.Blue - b.Blue)));
                if (delta == 0) identical++;
                if (delta > maxDelta) maxDelta = delta;
            }
        }

        _output.WriteLine(
            $"1:1 DCTDecode render vs direct JPEG decode: {identical}/{ImageWidth * ImageHeight} " +
            $"pixels identical, max per-channel delta {maxDelta}");

        maxDelta.Should().Be(0,
            "at 1:1 the renderer must hand back the decoder's own pixels for a JPEG scan too -- " +
            "this is the codec #1437's reporter actually has");
    }

    /// <summary>
    /// Which columns survive a 2:1 reduction tells the kernel apart: a source
    /// whose EVEN columns are white and ODD columns are black comes out all one
    /// colour under any point sample (the decoder's centre sample kept odd,
    /// Skia's nearest keeps even) and grey only if something averages. mutool
    /// and pdftocairo give grey (#2228). Before it, this measured all black.
    /// </summary>
    [Fact]
    public void Minification_AveragesColumns_NoParitySurvives()
    {
        var rgb = new byte[ImageWidth * ImageHeight * 3];
        for (var y = 0; y < ImageHeight; y++)
        {
            for (var x = 0; x < ImageWidth; x++)
            {
                var i = ((y * ImageWidth) + x) * 3;
                var v = (x & 1) == 0 ? (byte)255 : (byte)0;   // even column white, odd column black
                rgb[i] = v;
                rgb[i + 1] = v;
                rgb[i + 2] = v;
            }
        }

        var pdf = BuildImagePdf(
            PageWidthPoints,
            PageHeightPoints,
            $"/Width {ImageWidth} /Height {ImageHeight} /ColorSpace /DeviceRGB /BitsPerComponent 8",
            rgb);

        using var bitmap = Render(pdf, dpi: 150);
        bitmap.Width.Should().Be(ImageWidth / 2);

        var blacks = 0;
        var whites = 0;
        var greys = 0;
        foreach (var p in bitmap.Pixels)
        {
            if (p.Red == 0 && p.Green == 0 && p.Blue == 0) blacks++;
            else if (p.Red == 255 && p.Green == 255 && p.Blue == 255) whites++;
            else greys++;
        }

        var total = bitmap.Width * bitmap.Height;
        _output.WriteLine(
            $"2:1 downsample of even-white/odd-black columns: {blacks} black, {whites} white, " +
            $"{greys} intermediate, of {total}");

        greys.Should().Be(total,
            "every device pixel covers one white and one black column; averaging them is what the " +
            "references do, and keeping either parity would be a point sample");
    }

    /// <summary>
    /// "Rendering at 1:1 is lossless" is only a useful answer if a caller can
    /// FIND 1:1. This pins that the whole route is public API: read the image
    /// XObject's native pixel size off the page, derive the DPI that maps it
    /// one-to-one, render, get the source bytes back exactly. Nothing internal,
    /// no new surface -- which is why #1437's proposed <c>GetImages()</c> was
    /// closed as moot rather than implemented.
    /// </summary>
    [Fact]
    public void NativePixelSize_IsDiscoverableThroughPublicApi_AndYieldsTheBitExactRender()
    {
        var rgb = BuildRgbPattern();
        var pdf = BuildImagePdf(
            PageWidthPoints,
            PageHeightPoints,
            $"/Width {ImageWidth} /Height {ImageHeight} /ColorSpace /DeviceRGB /BitsPerComponent 8",
            rgb);

        var path = Path.Combine(Path.GetTempPath(), $"excise-imgfidelity-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, pdf);
        try
        {
            using var doc = PdfDocument.Open(path);
            var page = doc.GetPage(1);

            // Public API only.
            var image = (Excise.Objects.Primitives.PdfStream)page.GetXObject("Im0")!;
            var nativeWidth = image.GetDirectInt("Width");
            var nativeHeight = image.GetDirectInt("Height");
            nativeWidth.Should().Be(ImageWidth);
            nativeHeight.Should().Be(ImageHeight);

            var dpi = (int)Math.Round(72.0 * nativeWidth / page.Width);
            _output.WriteLine(
                $"derived 1:1 DPI from public metadata: {nativeWidth}x{nativeHeight} px on " +
                $"{page.Width}x{page.Height} pt -> {dpi} DPI");

            using var bitmap = new SkiaRenderer().RenderPage(page, new RenderOptions { Dpi = dpi });
            var stats = Compare(bitmap, rgb, ImageWidth, ImageHeight);
            stats.MaxDelta.Should().Be(0);
            stats.Identical.Should().Be(stats.Total);
        }
        finally { File.Delete(path); }
    }

    private static (int Identical, int Total, int MaxDelta, int NonOpaque) Compare(
        SKBitmap bitmap, byte[] rgb, int width, int height)
    {
        var identical = 0;
        var maxDelta = 0;
        var nonOpaque = 0;
        var pixels = bitmap.Pixels;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var i = ((y * width) + x) * 3;
                var actual = pixels[(y * width) + x];
                var dr = Math.Abs(actual.Red - rgb[i]);
                var dg = Math.Abs(actual.Green - rgb[i + 1]);
                var db = Math.Abs(actual.Blue - rgb[i + 2]);
                var delta = Math.Max(dr, Math.Max(dg, db));
                if (delta == 0)
                    identical++;
                if (delta > maxDelta)
                    maxDelta = delta;
                if (actual.Alpha != 255)
                    nonOpaque++;
            }
        }

        return (identical, width * height, maxDelta, nonOpaque);
    }

    private static SKBitmap Render(byte[] pdfBytes, int dpi)
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-imgfidelity-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, pdfBytes);
        try
        {
            using var doc = PdfDocument.Open(path);
            return new SkiaRenderer().RenderPage(doc.GetPage(1), new RenderOptions { Dpi = dpi });
        }
        finally { File.Delete(path); }
    }

    /// <summary>
    /// One page, one image XObject, one <c>Do</c> filling it -- structurally
    /// what a scanned page is. The image stream is unfiltered, so its bytes are
    /// the pixels and no decoder sits between the fixture and the assertion.
    /// </summary>
    private static byte[] BuildImagePdf(int pageW, int pageH, string imageDictExtra, byte[] streamData)
    {
        var content = $"q {pageW} 0 0 {pageH} 0 0 cm /Im0 Do Q";
        var objects = new[]
        {
            "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n",
            $"2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 {pageW} {pageH}] >>\nendobj\n",
            "3 0 obj\n<< /Type /Page /Parent 2 0 R /Contents 4 0 R " +
            "/Resources << /XObject << /Im0 5 0 R >> >> >>\nendobj\n",
            $"4 0 obj\n<< /Length {content.Length} >>\nstream\n{content}\nendstream\nendobj\n",
            $"5 0 obj\n<< /Type /XObject /Subtype /Image {imageDictExtra} /Length {streamData.Length} >>\nstream\n",
        };

        var bytes = new List<byte>(Encoding.ASCII.GetBytes("%PDF-1.7\n"));
        var offsets = new List<int>();
        foreach (var o in objects)
        {
            offsets.Add(bytes.Count);
            bytes.AddRange(Encoding.ASCII.GetBytes(o));
            if (o.Contains("/Subtype /Image"))
            {
                bytes.AddRange(streamData);
                bytes.AddRange(Encoding.ASCII.GetBytes("\nendstream\nendobj\n"));
            }
        }

        var sb = new StringBuilder();
        var xref = bytes.Count;
        sb.Append("xref\n0 ").Append(objects.Length + 1).Append("\n0000000000 65535 f \n");
        foreach (var o in offsets) sb.Append(o.ToString("D10")).Append(" 00000 n \n");
        sb.Append("trailer\n<< /Size ").Append(objects.Length + 1)
          .Append(" /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF");
        bytes.AddRange(Encoding.ASCII.GetBytes(sb.ToString()));
        return bytes.ToArray();
    }
}
