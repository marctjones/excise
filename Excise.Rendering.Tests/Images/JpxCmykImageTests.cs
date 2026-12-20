using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Images;

/// <summary>
/// #2270: a JPXDecode image in DeviceCMYK whose JP2 header carries a <c>colr</c>
/// box with EnumCS 12 (CMYK), as InDesign writes them (govdocs1 000142). Handed
/// the JP2 file, opj_decompress converted CMYK to RGB itself with the naive
/// formula and excise drew that RGB, 8-14 levels off the DeviceCMYK conversion
/// every vector fill uses. ISO 32000-2 §7.4.9: the image dictionary's
/// <c>/ColorSpace</c> overrides the JPX colour information, so the four samples
/// are DeviceCMYK values and draw as a <c>k</c> fill of the same values draws.
/// <para>The codestream is a 16 x 16 flat CMYK (51, 26, 153, 26) written by
/// opj_compress 2.5.4 (lossless, 2 resolutions); the JP2 boxes around it are
/// built here. opj_decompress's naive conversion of it is (183, 205, 91).</para>
/// </summary>
[Trait("Kind", "Unit")]
public sealed class JpxCmykImageTests
{
    private const int Tolerance = 3;

    [Fact]
    public void Jp2WithCmykColrBox_DrawsAsTheSameDeviceCmykFill()
    {
        var jp2 = Jp2WithCmykColrBox(Convert.FromBase64String(Excise.TestSupport.JpxColourFixtures.FlatCmykCodestreamBase64), 16, 16);

        using var document = PdfDocument.Open(Pdf(jp2));
        using var bitmap = new SkiaRenderer().RenderPage(
            document.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        var fill = bitmap.GetPixel(25, 50);
        var image = bitmap.GetPixel(75, 50);
        fill.Should().NotBe(SKColors.White, "the vector fill must be drawn");
        image.Red.Should().BeCloseTo(fill.Red, Tolerance, $"image {image}, fill {fill}");
        image.Green.Should().BeCloseTo(fill.Green, Tolerance, $"image {image}, fill {fill}");
        image.Blue.Should().BeCloseTo(fill.Blue, Tolerance, $"image {image}, fill {fill}");
    }

    // #2348: a render that keeps samples (the viewer) keeps the JPX codec output
    // with the stream, so a band or zoom re-render does not run the codec again,
    // and draws exactly what a fresh decode draws.
    [Fact]
    public void AKeepingRender_KeepsTheCodecOutput_AndARerenderDrawsWhatAFreshDecodeDraws()
    {
        var pdf = Pdf(Jp2WithCmykColrBox(Convert.FromBase64String(Excise.TestSupport.JpxColourFixtures.FlatCmykCodestreamBase64), 16, 16));

        using var document = PdfDocument.Open(pdf);
        var page = document.GetPage(1);
        var image = page.GetXObject("Im0").Should().BeOfType<Excise.Core.Primitives.PdfStream>().Subject;
        var keep = new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White, ReleaseDecodedImageSamples = false };
        using (new SkiaRenderer().RenderPage(page, keep)) { }
        // Bare codestream (no sYCC, no palette), 4 components, no reduction at 16 x 16.
        JpxCodecOutputCache.TryGet(image, image.EncodedData, new JpxCodecOutputCache.Key(Bare: true, ReduceFactor: 0, DesiredComponents: 4))
            .Should().NotBeNull("the viewer's next render must find the codec output under the stream's own bytes");

        using var rerender = new SkiaRenderer().RenderPage(page, keep with { Dpi = 144 });
        using var freshDocument = PdfDocument.Open(pdf);
        using var fresh = new SkiaRenderer().RenderPage(
            freshDocument.GetPage(1),
            new RenderOptions { Dpi = 144, BackgroundColor = SKColors.White });
        rerender.Bytes.Should().Equal(fresh.Bytes);
    }

    // #2355: a small JPX image is decoded at full resolution at every zoom, so the
    // kept codec output serves every zoom level; and a keeping render starts the
    // codec for the page's JPX images before it draws, even one outside its band.
    [Fact]
    public void AKeepingRender_DecodesASmallJpxAtFullResolution_AndPrefetchesOneOutsideItsBand()
    {
        var pdf = Pdf(Jp2WithCmykColrBox(Convert.FromBase64String(Excise.TestSupport.JpxColourFixtures.FlatCmykCodestreamBase64), 16, 16));
        var fullResolution = new JpxCodecOutputCache.Key(Bare: true, ReduceFactor: 0, DesiredComponents: 4);

        using (var document = PdfDocument.Open(pdf))
        {
            var page = document.GetPage(1);
            var image = page.GetXObject("Im0").Should().BeOfType<Excise.Core.Primitives.PdfStream>().Subject;
            // 2 dpi draws the 16 x 16 image about 1 x 3 pixels: the codec's own
            // reduction (to 4 x 4) would have been asked for.
            using (new SkiaRenderer().RenderPage(page, new RenderOptions
            {
                Dpi = 2,
                BackgroundColor = SKColors.White,
                ReleaseDecodedImageSamples = false,
            })) { }
            JpxCodecOutputCache.TryGet(image, image.EncodedData, fullResolution)
                .Should().NotBeNull("a small image's codec call must not depend on the zoom");
        }

        using (var document = PdfDocument.Open(pdf))
        {
            var page = document.GetPage(1);
            var image = page.GetXObject("Im0").Should().BeOfType<Excise.Core.Primitives.PdfStream>().Subject;
            // A band in the page's corner, away from the image, which #2343 skips.
            using (new SkiaRenderer().RenderPage(page, new RenderOptions
            {
                Dpi = 72,
                BackgroundColor = SKColors.White,
                ReleaseDecodedImageSamples = false,
                ClipRect = new SKRect(0, 0, 4, 4),
            })) { }
            SpinWait.SpinUntil(() => JpxCodecOutputCache.TryGet(image, image.EncodedData, fullResolution) != null,
                TimeSpan.FromSeconds(30)).Should().BeTrue("the render started the codec for every JPX image of the page");
        }
    }

    [Fact]
    public void AReleasingRender_DoesNotKeepTheCodecOutput()
    {
        using var document = PdfDocument.Open(Pdf(Jp2WithCmykColrBox(Convert.FromBase64String(Excise.TestSupport.JpxColourFixtures.FlatCmykCodestreamBase64), 16, 16)));
        var page = document.GetPage(1);
        var image = page.GetXObject("Im0").Should().BeOfType<Excise.Core.Primitives.PdfStream>().Subject;
        using (new SkiaRenderer().RenderPage(page, new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White })) { }
        JpxCodecOutputCache.Contains(image).Should().BeFalse("the CLI, thumbnails and print keep nothing");
    }

    [Fact]
    public void TheKeptCodecOutput_IsServedOnlyForTheSameBytesAndRequest_AndAsACopy()
    {
        var owner = new Excise.Core.Primitives.PdfStream(new Excise.Core.Primitives.PdfDictionary(), [1, 2, 3]);
        var bytes = new byte[] { 9, 9, 9 };
        var key = new JpxCodecOutputCache.Key(Bare: true, ReduceFactor: 1, DesiredComponents: 4);
        var definitions = new[] { new Excise.Core.Filters.Jpx.JpxComponentDefinition(0, 0, 1) };
        JpxCodecOutputCache.Store(owner, bytes, key, new Excise.Core.Filters.Jpx.JpxImage
        {
            Width = 1,
            Height = 1,
            Components = 1,
            BitsPerComponent = 8,
            ComponentData = [[7]],
            ComponentDefinitions = definitions,
        });

        var hit = JpxCodecOutputCache.TryGet(owner, bytes, key);
        hit.Should().NotBeNull();
        hit!.ComponentDefinitions = [];
        JpxCodecOutputCache.TryGet(owner, bytes, key)!.ComponentDefinitions.Should().Equal(definitions,
            "the decoder reassigns the definitions on the image it is handed");

        JpxCodecOutputCache.TryGet(owner, [9, 9, 9], key).Should().BeNull("replaced bytes (a redaction) are a different array");
        JpxCodecOutputCache.TryGet(owner, bytes, key with { ReduceFactor = 0 }).Should().BeNull();
        JpxCodecOutputCache.TryGet(null, bytes, key).Should().BeNull();

        JpxCodecOutputCache.Forget(owner);
        JpxCodecOutputCache.TryGet(owner, bytes, key).Should().BeNull();
    }

    /// <summary>JP2 signature, ftyp, jp2h (ihdr: 4 components, 8 bpc; colr: method 1, EnumCS 12), jp2c.</summary>
    private static byte[] Jp2WithCmykColrBox(byte[] codestream, int width, int height)
    {
        using var output = new MemoryStream();
        output.Write([0x00, 0x00, 0x00, 0x0C, (byte)'j', (byte)'P', 0x20, 0x20, 0x0D, 0x0A, 0x87, 0x0A]);
        Box(output, "ftyp", [.. Ascii("jp2 "), 0, 0, 0, 0, .. Ascii("jp2 ")]);
        var ihdr = BoxBytes("ihdr", [.. U32(height), .. U32(width), 0, 4, 7, 7, 0, 0]);
        var colr = BoxBytes("colr", [1, 0, 0, .. U32(12)]);
        Box(output, "jp2h", [.. ihdr, .. colr]);
        Box(output, "jp2c", codestream);
        return output.ToArray();

        static void Box(Stream stream, string type, byte[] payload) => stream.Write(BoxBytes(type, payload));

        static byte[] BoxBytes(string type, byte[] payload)
            => [.. U32(8 + payload.Length), .. Ascii(type), .. payload];

        static byte[] U32(int value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];
    }

    /// <summary>
    /// A 100 x 100 pt page: the CMYK sample values as a <c>k</c> fill over
    /// (10,10)-(40,90) and the JPX image over (60,10)-(90,90).
    /// </summary>
    private static byte[] Pdf(byte[] jp2)
    {
        var cmyk = string.Join(" ", new[] { 51, 26, 153, 26 }.Select(v => (v / 255.0).ToString("0.######", System.Globalization.CultureInfo.InvariantCulture)));
        var content = Ascii($"{cmyk} k 10 10 30 80 re f q 30 0 0 80 60 10 cm /Im0 Do Q");
        var objects = new List<byte[]>
        {
            Ascii("<< /Type /Catalog /Pages 2 0 R >>"),
            Ascii("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            Ascii("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] " +
                  "/Resources << /XObject << /Im0 5 0 R >> >> /Contents 4 0 R >>"),
            Stream($"<< /Length {content.Length} >>", content),
            Stream("<< /Type /XObject /Subtype /Image /Width 16 /Height 16 /BitsPerComponent 8 " +
                   $"/ColorSpace /DeviceCMYK /Filter /JPXDecode /Length {jp2.Length} >>", jp2),
        };

        using var output = new MemoryStream();
        output.Write(Ascii("%PDF-1.7\n"));
        var offsets = new List<long>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(output.Position);
            output.Write(Ascii($"{i + 1} 0 obj\n"));
            output.Write(objects[i]);
            output.Write(Ascii("\nendobj\n"));
        }

        var xref = output.Position;
        output.Write(Ascii($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n"));
        foreach (var offset in offsets)
            output.Write(Ascii($"{offset:D10} 00000 n \n"));
        output.Write(Ascii($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n"));
        return output.ToArray();

        static byte[] Stream(string dictionary, byte[] data)
            => [.. Ascii(dictionary + "\nstream\n"), .. data, .. Ascii("\nendstream")];
    }

    private static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);
}
