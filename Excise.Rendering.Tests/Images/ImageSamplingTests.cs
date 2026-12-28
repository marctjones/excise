using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Rendering.Images;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Images;

/// <summary>
/// #2227 and #2228: how image pixels reach the device. Expected values are
/// mutool 1.28.5 and pdftocairo 26.09 renders of these exact files at 72 dpi
/// (Ghostscript 10.08 agrees on every enlargement row). None are excise output.
/// </summary>
[Trait("Kind", "Unit")]
public class ImageSamplingTests
{
    // A 4x4 checker of 0 and 255 drawn 16 pt square: 4x enlargement at 72 dpi.
    // Device row 2 (inside source row 0), columns 0-15. mutool and pdftocairo
    // both give exactly this; Ghostscript is within 6.
    private static readonly int[] InterpolatedCheckerRow = [31, 31, 55, 103, 151, 199, 199, 151, 103, 55, 55, 103, 151, 199, 223, 223];

    [Fact]
    public void Enlarged_WithInterpolateTrue_IsSmoothedLikeTheReferences()
    {
        using var bitmap = Render(GrayImagePdf(4, 4, Checker4(), 16, "/Interpolate true"), release: false);
        var row = Enumerable.Range(0, 16).Select(x => (int)bitmap.GetPixel(x, 2).Red).ToArray();

        for (var x = 0; x < 16; x++)
            row[x].Should().BeInRange(InterpolatedCheckerRow[x] - 12, InterpolatedCheckerRow[x] + 12, $"column {x} of {string.Join(",", row)}");
    }

    [Theory]
    [InlineData("/Interpolate false")]
    [InlineData("")]
    public void Enlarged_WithoutInterpolate_KeepsHardSampleEdges(string interpolate)
    {
        using var bitmap = Render(GrayImagePdf(4, 4, Checker4(), 16, interpolate), release: false);
        var row = Enumerable.Range(0, 16).Select(x => (int)bitmap.GetPixel(x, 2).Red).ToArray();

        // All four renderers agree: four black, four white, repeated.
        row.Should().Equal(0, 0, 0, 0, 255, 255, 255, 255, 0, 0, 0, 0, 255, 255, 255, 255);
    }

    /// <summary>
    /// #2228's repro end to end: 400 px of 1-px lines every 4 px drawn 100 pt
    /// wide. mutool and pdftocairo 191; point sampling drew 255. Both decode
    /// routes: the viewer materialises samples, the CLI streams them (F2).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Reduced_ThinLinesAreAveragedNotDropped(bool release)
    {
        var samples = Enumerable.Range(0, 400 * 400).Select(i => (byte)(i % 4 == 0 ? 0 : 255)).ToArray();
        using var bitmap = Render(GrayImagePdf(400, 400, samples, 100, "", flate: true), release);

        for (var x = 0; x < 100; x++)
            ((int)bitmap.GetPixel(x, 50).Red).Should().BeInRange(186, 196, $"column {x}: the references draw 191");
    }

    [Theory]
    // 1:1 and within a device pixel of it: copy pixels.
    [InlineData(1f, 1f, 0f, 100, false, SKFilterMode.Nearest, SKMipmapMode.None)]
    [InlineData(0.996f, 0.996f, 0f, 100, true, SKFilterMode.Nearest, SKMipmapMode.None)]
    // Reduced on either axis: average.
    [InlineData(0.5f, 0.5f, 0f, 100, false, SKFilterMode.Linear, SKMipmapMode.Linear)]
    [InlineData(1f, 0.5f, 0f, 100, false, SKFilterMode.Linear, SKMipmapMode.Linear)]
    // Rotated 90 degrees and halved: the axis lengths count, not the box.
    [InlineData(0f, 0f, 0.5f, 100, false, SKFilterMode.Linear, SKMipmapMode.Linear)]
    // Enlarged: nearest unless /Interpolate true.
    [InlineData(4f, 4f, 0f, 100, false, SKFilterMode.Nearest, SKMipmapMode.None)]
    [InlineData(4f, 4f, 0f, 100, true, SKFilterMode.Linear, SKMipmapMode.None)]
    [InlineData(0f, 0f, 4f, 100, true, SKFilterMode.Linear, SKMipmapMode.None)]
    public void SamplingRule(
        float scaleX, float scaleY, float skew, int size, bool interpolate, SKFilterMode filter, SKMipmapMode mipmap)
    {
        var matrix = new SKMatrix { ScaleX = scaleX, ScaleY = scaleY, SkewX = -skew, SkewY = skew, Persp2 = 1 };
        var sampling = ImagePainter.ImageSampling(matrix, size, size, new SKRect(0, 0, size, size), interpolate);

        sampling.Filter.Should().Be(filter);
        sampling.Mipmap.Should().Be(mipmap);
    }

    /// <summary>
    /// #2228 for a stencil mask: 400 px of 1-px painted lines every 4 px,
    /// filled red and drawn 100 pt wide, with the default /Decode and with
    /// /Decode [1 0] (the painting sample inverted). mutool draws green and
    /// blue 182-192, pdftocairo 191-192; Ghostscript point-samples it away.
    /// Point sampling drew pure red or pure white columns.
    /// </summary>
    [Theory]
    [InlineData((byte)0x77, "")]
    [InlineData((byte)0x88, "/Decode [1 0] ")]
    public void Reduced_StencilMask_IsCoverageAveraged(byte rowByte, string decode)
    {
        var samples = Enumerable.Repeat(rowByte, 50 * 400).ToArray();
        using var bitmap = Render(ImagePdf(
            $"/Width 400 /Height 400 /ImageMask true {decode}", samples, 100, "1 0 0 rg ", flate: true), release: false);

        for (var x = 0; x < 100; x++)
        {
            var pixel = bitmap.GetPixel(x, 50);
            ((int)pixel.Red).Should().Be(255, $"column {x}");
            ((int)pixel.Green).Should().BeInRange(180, 196, $"column {x}: the references draw 182-192");
            ((int)pixel.Blue).Should().BeInRange(180, 196, $"column {x}: the references draw 182-192");
        }
    }

    private static byte[] Checker4()
        => Enumerable.Range(0, 16).Select(i => (byte)(((i % 4) + (i / 4)) % 2 == 0 ? 0 : 255)).ToArray();

    private static SKBitmap Render(byte[] pdf, bool release)
    {
        using var doc = PdfDocument.Open(pdf);
        return new SkiaRenderer().RenderPage(doc.GetPage(1), new RenderOptions
        {
            Dpi = 72,
            BackgroundColor = SKColors.White,
            ReleaseDecodedImageSamples = release,
        });
    }

    private static byte[] GrayImagePdf(int width, int height, byte[] samples, int size, string extra, bool flate = false)
        => ImagePdf($"/Width {width} /Height {height} /ColorSpace /DeviceGray /BitsPerComponent 8 {extra}", samples, size, "", flate);

    private static byte[] ImagePdf(string imageEntries, byte[] samples, int size, string contentPrefix, bool flate = false)
    {
        var data = samples;
        var filter = "";
        if (flate)
        {
            using var output = new MemoryStream();
            using (var z = new System.IO.Compression.ZLibStream(output, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
                z.Write(samples);
            data = output.ToArray();
            filter = " /Filter /FlateDecode";
        }

        var content = $"q {contentPrefix}{size} 0 0 {size} 0 0 cm /Im1 Do Q\n";
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {size} {size}] /Contents 4 0 R " +
                "/Resources << /XObject << /Im1 5 0 R >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            $"<< /Type /XObject /Subtype /Image {imageEntries}{filter} /Length {data.Length} >>\nstream\n" +
                Encoding.Latin1.GetString(data) + "\nendstream",
        };

        var sb = new StringBuilder("%PDF-1.4\n");
        var offsets = new int[objects.Length];
        for (var i = 0; i < objects.Length; i++)
        {
            offsets[i] = sb.Length;
            sb.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }

        var xref = sb.Length;
        sb.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            sb.Append($"{offset:D10} 00000 n \n");
        sb.Append($"trailer\n<< /Root 1 0 R /Size {objects.Length + 1} >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(sb.ToString());
    }
}
