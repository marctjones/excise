using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Images;

/// <summary>
/// #2268: an image whose <c>/SMask</c> carries <c>/Matte</c> (ISO 32000-2
/// §11.6.5.3). The image samples were preblended with the matte colour,
/// <c>c' = m + α(c − m)</c>, and must be un-premultiplied before compositing.
/// excise composited <c>c'</c> as it stood, so PowerPoint picture reflections
/// (Matte [0 0 0]) drew as a grey band (safedocs 0017129 p7).
/// <para>A flat DeviceRGB image, colour c = (200, 100, 50), mask value 128, over
/// the white page. The preblended samples and the expected composite
/// <c>α·c + (1 − α)·255</c> are computed here from the formula.</para>
/// </summary>
[Trait("Kind", "Unit")]
public sealed class SoftMaskMatteTests
{
    private const int Size = 4;
    private const int MaskValue = 128;
    private const int Tolerance = 3;
    private static readonly int[] Colour = [200, 100, 50];

    [Theory]
    [InlineData(0)]
    [InlineData(255)]
    public void PreblendedImage_IsUnpremultipliedByTheMatte(int matte)
    {
        var alpha = MaskValue / 255.0;
        var preblended = Colour.Select(c => (byte)Math.Round(matte + (alpha * (c - matte)))).ToArray();

        using var bitmap = Render(Pdf(preblended, $"/Matte [{matte / 255.0:0.###} {matte / 255.0:0.###} {matte / 255.0:0.###}]"));

        var drawn = bitmap.GetPixel(50, 50);
        var expected = Colour.Select(c => (int)Math.Round((alpha * c) + ((1 - alpha) * 255))).ToArray();
        drawn.Red.Should().BeCloseTo((byte)expected[0], Tolerance, $"drawn {drawn}");
        drawn.Green.Should().BeCloseTo((byte)expected[1], Tolerance, $"drawn {drawn}");
        drawn.Blue.Should().BeCloseTo((byte)expected[2], Tolerance, $"drawn {drawn}");
    }

    [Fact]
    public void WithoutMatte_SamplesAreCompositedAsTheyStand()
    {
        var alpha = MaskValue / 255.0;
        using var bitmap = Render(Pdf(Colour.Select(c => (byte)c).ToArray(), string.Empty));

        var drawn = bitmap.GetPixel(50, 50);
        var expected = Colour.Select(c => (int)Math.Round((alpha * c) + ((1 - alpha) * 255))).ToArray();
        drawn.Red.Should().BeCloseTo((byte)expected[0], Tolerance, $"drawn {drawn}");
        drawn.Green.Should().BeCloseTo((byte)expected[1], Tolerance, $"drawn {drawn}");
        drawn.Blue.Should().BeCloseTo((byte)expected[2], Tolerance, $"drawn {drawn}");
    }

    private static SKBitmap Render(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        return new SkiaRenderer().RenderPage(
            document.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });
    }

    /// <summary>A 100 x 100 pt page with the image over (10,10)-(90,90); unfiltered samples.</summary>
    private static byte[] Pdf(byte[] rgb, string matte)
    {
        var samples = Enumerable.Range(0, Size * Size).SelectMany(_ => rgb).ToArray();
        var mask = Enumerable.Repeat((byte)MaskValue, Size * Size).ToArray();
        var content = Ascii("q 80 0 0 80 10 10 cm /Im0 Do Q");
        var objects = new List<byte[]>
        {
            Ascii("<< /Type /Catalog /Pages 2 0 R >>"),
            Ascii("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            Ascii("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] " +
                  "/Resources << /XObject << /Im0 5 0 R >> >> /Contents 4 0 R >>"),
            Stream($"<< /Length {content.Length} >>", content),
            Stream($"<< /Type /XObject /Subtype /Image /Width {Size} /Height {Size} /BitsPerComponent 8 " +
                   $"/ColorSpace /DeviceRGB /SMask 6 0 R /Length {samples.Length} >>", samples),
            Stream($"<< /Type /XObject /Subtype /Image /Width {Size} /Height {Size} /BitsPerComponent 8 " +
                   $"/ColorSpace /DeviceGray {matte} /Length {mask.Length} >>", mask),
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
