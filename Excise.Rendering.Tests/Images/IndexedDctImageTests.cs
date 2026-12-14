using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Rendering.Differential;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Images;

/// <summary>
/// #2182 — a DCTDecode image whose /ColorSpace is Indexed. The decoded bytes
/// are palette indices (ISO 32000-2 §8.6.6.3); excise used to hand the JPEG to
/// Skia's generic decode, which paints the JPEG's own colours and never reads
/// the lookup table.
/// </summary>
internal static class IndexedDctFixture
{
    /// <summary>Palette entry i is (i, 255 - i, 128): any index is readable from R.</summary>
    internal static (byte R, byte G, byte B) Entry(int index) => ((byte)index, (byte)(255 - index), 128);

    internal static byte[] Palette()
    {
        var lookup = new byte[256 * 3];
        for (var i = 0; i < 256; i++)
            (lookup[i * 3], lookup[(i * 3) + 1], lookup[(i * 3) + 2]) = Entry(i);
        return lookup;
    }

    internal static byte[] FlatJpeg(SKColorType colorType, SKColor color)
    {
        using var bitmap = new SKBitmap(8, 8, colorType, SKAlphaType.Opaque);
        bitmap.Erase(color);
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, quality: 100);
        return encoded.ToArray();
    }

    /// <summary>A 100 x 100 pt page with an 8 x 8 Indexed DCT image drawn over (10,10)-(90,90).</summary>
    internal static byte[] Pdf(byte[] jpeg)
    {
        var palette = Palette();
        var content = Encoding.ASCII.GetBytes("q 80 0 0 80 10 10 cm /Im0 Do Q");
        var objects = new List<byte[]>
        {
            Ascii("<< /Type /Catalog /Pages 2 0 R >>"),
            Ascii("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            Ascii("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] " +
                  "/Resources << /XObject << /Im0 5 0 R >> >> /Contents 4 0 R >>"),
            Stream($"<< /Length {content.Length} >>", content),
            Stream("<< /Type /XObject /Subtype /Image /Width 8 /Height 8 /BitsPerComponent 8 " +
                   $"/ColorSpace [/Indexed /DeviceRGB 255 6 0 R] /Filter /DCTDecode /Length {jpeg.Length} >>", jpeg),
            Stream($"<< /Length {palette.Length} >>", palette),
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

        static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);

        static byte[] Stream(string dictionary, byte[] data)
            => [.. Ascii(dictionary + "\nstream\n"), .. data, .. Ascii("\nendstream")];
    }

    internal static SKBitmap Render(byte[] pdf, int dpi)
    {
        using var document = PdfDocument.Open(pdf);
        return new SkiaRenderer().RenderPage(
            document.GetPage(1),
            new RenderOptions { Dpi = dpi, BackgroundColor = SKColors.White });
    }
}

[Trait("Kind", "Unit")]
public sealed class IndexedDctImageTests
{
    [Fact]
    public void SingleComponentJpegSampleIsThePaletteIndex()
    {
        var jpeg = IndexedDctFixture.FlatJpeg(SKColorType.Gray8, new SKColor(77, 77, 77));

        // The index is whatever an independent JPEG decoder (Skia's) reads
        // out of the codestream, so quantisation cannot make the test lie.
        using var reference = SKBitmap.Decode(jpeg);
        reference.Should().NotBeNull();
        var index = reference!.GetPixel(4, 4).Red;
        index.Should().BeInRange((byte)70, (byte)84, "the flat grey JPEG decodes near the sample it was written with");

        using var rendered = IndexedDctFixture.Render(IndexedDctFixture.Pdf(jpeg), dpi: 72);
        var pixel = rendered.GetPixel(50, 50);
        var expected = IndexedDctFixture.Entry(index);

        // Before #2182 this drew the JPEG's own grey, (77, 77, 77).
        (pixel.Red, pixel.Green, pixel.Blue).Should().Be(expected,
            "§8.6.6.3: the decoded DCT sample is an index into the lookup table");
    }
}

[Trait("Kind", "Oracle")]
public sealed class IndexedDctImageOracleTests
{
    /// <summary>
    /// A 3-component JPEG under a 1-component Indexed space. mutool,
    /// Ghostscript and pdftocairo all consume the decoded interleaved byte
    /// stream sequentially as indices (R, G, B, R, … — visible as stripes),
    /// which is what a filter's output means. Compare pixel for pixel across
    /// the image row with mutool.
    /// </summary>
    [Fact]
    public void ThreeComponentJpegBytesAreConsumedAsIndicesLikeMutool()
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        var jpeg = IndexedDctFixture.FlatJpeg(SKColorType.Rgba8888, new SKColor(200, 100, 50));
        var pdf = IndexedDctFixture.Pdf(jpeg);
        var path = Path.Combine(Path.GetTempPath(), $"excise-2182-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, pdf);
        try
        {
            using var excise = IndexedDctFixture.Render(pdf, dpi: 72);
            using var mutool = MutoolReferenceRenderer.RenderPage(path, 1, 72);
            mutool.Should().NotBeNull();

            // Sample the centre of each of the 8 image columns on one row.
            for (var column = 0; column < 8; column++)
            {
                var x = 15 + (column * 10);
                var exciseRgb = Rgb(excise.GetPixel(x, 50));
                var mutoolRgb = Rgb(mutool!.GetPixel(x, 50));
                exciseRgb.Should().Be(mutoolRgb, $"image column {column} (device x {x})");
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>The issue's fixture: a 1x1 Indexed DeviceRGB DCT image whose sample is 0.</summary>
    [Fact]
    public void VeraPdfOneByOneIndexedDctDrawsPaletteEntryZero()
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        var path = TestRepoLayout.FindFile(
            "test-pdfs", "verapdf-corpus", "veraPDF-corpus-master", "PDF_A-2b", "6.2 Graphics",
            "6.2.4.3 Uncalibrated -Device colour spaces", "veraPDF test suite 6-2-4-3-t01-fail-k.pdf");
        Assert.SkipWhen(path == null, "veraPDF corpus not present (scripts/check-test-prereqs.sh).");

        using var document = PdfDocument.Open(path!);
        using var excise = new SkiaRenderer().RenderPage(
            document.GetPage(1), new RenderOptions { Dpi = 150, BackgroundColor = SKColors.White });
        using var mutool = MutoolReferenceRenderer.RenderPage(path!, 1, 150);
        mutool.Should().NotBeNull();

        // Palette entry 0 of object 13 is e7 ed f3.
        Rgb(excise.GetPixel(85, 78)).Should().Be(((byte)231, (byte)237, (byte)243));
        Rgb(excise.GetPixel(85, 78)).Should().Be(Rgb(mutool!.GetPixel(85, 78)));
    }

    private static (byte R, byte G, byte B) Rgb(SKColor color) => (color.Red, color.Green, color.Blue);
}
