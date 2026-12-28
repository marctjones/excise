using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Rendering.Images;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Images;

/// <summary>
/// #2197: an image with an <c>/SMask</c> placed by a rotated CTM. A 90° rotation
/// has no scale terms (ScaleX = ScaleY = 0), and the mask's sampling size was
/// measured from them, so the mask collapsed to a single sample and the image
/// drew either unmasked or not at all. Expected pixels are computed from the
/// geometry below, not taken from excise.
/// </summary>
[Trait("Kind", "Unit")]
public class RotatedSoftMaskImageTests : IDisposable
{
    private const int Size = 80;

    private readonly List<string> _temp = new();

    [Fact]
    public void QuarterTurnRotation_MeasuresTheImageAxesInDeviceSpace()
    {
        // The canvas matrix at draw time: CTM [0 100 -100 0 ...] times the
        // 1/width pixel pre-scale, at 1 device pixel per unit.
        var matrix = new SKMatrix(0, -100f / 20, 150, 100f / 20, 0, 50, 0, 0, 1);

        var target = ImagePainter.EstimateImageSoftMaskTargetSize(matrix, 20, 20, 20, 20, 20, 20);

        target.Should().Be((20, 20),
            "each image axis spans 100 device pixels, so the 20-sample mask is kept whole; "
            + "an axis-aligned measure reads 0x0 under a quarter turn (#2197)");
    }

    [Theory]
    [InlineData("0 40 -40 0 120 80")]     // 90°
    [InlineData("0 -40 40 0 80 120")]     // 270°
    [InlineData("40 0 0 40 80 80")]       // unrotated control
    public void SoftMaskShape_SurvivesARotatedPlacement(string ctm)
    {
        using var page = Render(ctm);

        // Map image-space points (u along the image's x axis, v up from its
        // bottom row) through the CTM to device pixels at 72 dpi.
        var m = ctm.Split(' ').Select(double.Parse).ToArray();
        SKPointI Device(double u, double v)
        {
            var x = m[0] * u + m[2] * v + m[4];
            var y = m[1] * u + m[3] * v + m[5];
            return new SKPointI((int)Math.Floor(x), (int)Math.Floor(200 - y));
        }

        foreach (var v in new[] { 0.25, 0.5, 0.75 })
        {
            var revealed = Device(0.25, v);
            var hidden = Device(0.75, v);
            var r = page.GetPixel(revealed.X, revealed.Y);
            var h = page.GetPixel(hidden.X, hidden.Y);

            r.Should().Be(new SKColor(255, 0, 0, 255),
                $"the mask is 1 over the image's left half, so ({revealed.X},{revealed.Y}) shows the red image");
            h.Should().Be(SKColors.White,
                $"the mask is 0 over the image's right half, so ({hidden.X},{hidden.Y}) stays the white page");
        }
    }

    /// <summary>
    /// 200x200 white page. An 80x80 DeviceRGB image, red everywhere, with an
    /// 80x80 DeviceGray <c>/SMask</c> that is 255 in columns 0-39 and 0 in
    /// columns 40-79, drawn 40 pt across with the given CTM: a downscale, as
    /// in the reported document, so the decoded grid differs from the mask's.
    /// </summary>
    private SKBitmap Render(string ctm)
    {
        var image = new StringBuilder();
        var mask = new StringBuilder();
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                image.Append("ff0000");
                mask.Append(x < Size / 2 ? "ff" : "00");
            }
        }
        image.Append('>');
        mask.Append('>');

        var content = $"q {ctm} cm /Im1 Do Q\n";
        var objects = new List<string>
        {
            "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n",
            "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 200 200] >>\nendobj\n",
            "3 0 obj\n<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources "
                + "<< /XObject << /Im1 5 0 R >> >> >>\nendobj\n",
            $"4 0 obj\n<< /Length {content.Length} >>\nstream\n{content}\nendstream\nendobj\n",
            $"5 0 obj\n<< /Type /XObject /Subtype /Image /Width {Size} /Height {Size} /BitsPerComponent 8 "
                + "/ColorSpace /DeviceRGB /Interpolate true /SMask 6 0 R /Filter /ASCIIHexDecode "
                + $"/Length {image.Length} >>\nstream\n{image}\nendstream\nendobj\n",
            $"6 0 obj\n<< /Type /XObject /Subtype /Image /Width {Size} /Height {Size} /BitsPerComponent 8 "
                + "/ColorSpace /DeviceGray /Filter /ASCIIHexDecode "
                + $"/Length {mask.Length} >>\nstream\n{mask}\nendstream\nendobj\n",
        };

        var sb = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        foreach (var o in objects) { offsets.Add(sb.Length); sb.Append(o); }
        var xref = sb.Length;
        sb.Append("xref\n0 ").Append(objects.Count + 1).Append("\n0000000000 65535 f \n");
        foreach (var o in offsets) sb.Append(o.ToString("D10")).Append(" 00000 n \n");
        sb.Append("trailer\n<< /Size ").Append(objects.Count + 1)
          .Append(" /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF\n");

        var path = Path.Combine(Path.GetTempPath(), $"excise-2197-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, Encoding.ASCII.GetBytes(sb.ToString()));
        _temp.Add(path);

        using var doc = PdfDocument.Open(path);
        return new SkiaRenderer().RenderPage(doc.GetPage(1),
            new RenderOptions { Dpi = 72, AntiAlias = false, BackgroundColor = SKColors.White });
    }

    public void Dispose()
    {
        foreach (var p in _temp) { try { File.Delete(p); } catch { } }
        GC.SuppressFinalize(this);
    }
}
