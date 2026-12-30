using System.IO.Compression;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Images;

/// <summary>
/// #2651: an image that states far more samples than its data holds is not given the room it
/// states, and the refusal is reported. A small stencil with its end missing is still drawn.
/// </summary>
[Trait("Kind", "Unit")]
public class ShortImageDataTests
{
    [Theory]
    [InlineData("/ImageMask true", 8192, 4096, false)]
    [InlineData("/ImageMask true", 64, 64, true)]
    [InlineData("/ColorSpace /DeviceGray", 20000, 20000, false)]
    public void DataShorterThanStated(string kind, int width, int height, bool drawn)
    {
        var diagnostics = new List<string>();
        using var doc = PdfDocument.Open(OneImage(kind, width, height, new byte[64]));
        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White, Diagnostics = diagnostics });

        (bitmap.GetPixel(100, 5).Green < 40).Should().Be(drawn);
        // Not a solid block, which looks like a redaction.
        bitmap.GetPixel(100, 100).Green.Should().Be(255, "the data lacks these rows");
        diagnostics.Any(d => d.Contains("nothing drawn", StringComparison.Ordinal)).Should().Be(!drawn);
    }

    private static byte[] OneImage(string kind, int width, int height, byte[] samples)
    {
        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(samples);
        const string content = "0 g q 200 0 0 200 0 0 cm /Im1 Do Q";
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R /Resources << /XObject << /Im1 5 0 R >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            $"<< /Type /XObject /Subtype /Image /Width {width} /Height {height} {kind} /BitsPerComponent 1 " +
                $"/Filter /FlateDecode /Length {packed.Length} >>\nstream\n{Encoding.Latin1.GetString(packed.ToArray())}\nendstream",
        ];

        var sb = new StringBuilder("%PDF-1.4\n");
        var table = new StringBuilder($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        for (var i = 0; i < objects.Length; i++)
        {
            table.Append($"{sb.Length:D10} 00000 n \n");
            sb.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = sb.Length;
        sb.Append(table).Append($"trailer\n<< /Root 1 0 R /Size {objects.Length + 1} >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(sb.ToString());
    }
}
