using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Images;

/// <summary>
/// #2245: a downscaled image with an <c>/SMask</c> placed by a mirrored CTM (<c>d &lt; 0</c> or
/// <c>a &lt; 0</c>). The masked bitmap is drawn in device space as an axis-aligned box, which lost the
/// mirroring: the image came out upside down while the same image without a mask drew correctly
/// (safedocs 0011718 p2, Illustrator export, every picture placed with a negative <c>d</c>).
/// Expected pixels come from the geometry below, not from excise.
/// </summary>
[Trait("Kind", "Unit")]
public class MirroredSoftMaskImageTests : IDisposable
{
    private const int Size = 240;

    private readonly List<string> _temp = new();

    private static readonly SKColor Red = new(255, 0, 0, 255);
    private static readonly SKColor Blue = new(0, 0, 255, 255);

    [Theory]
    // ctm, then the colour expected near the TOP of the 20x20 box (device y 90..110 of 200) in the revealed half.
    [InlineData("20 0 0 20 90 90", true, true)]      // upright: top row (red) at the top, mask reveals the left half
    [InlineData("20 0 0 -20 90 110", false, true)]   // d < 0: image flipped, so blue is on top
    [InlineData("-20 0 0 20 110 90", true, false)]   // a < 0: image mirrored, so the revealed half is on the right
    public void MaskedImage_HonoursMirroringOfTheCtm(string ctm, bool redOnTop, bool revealedOnLeft)
    {
        using var page = Render(ctm);

        var topColour = redOnTop ? Red : Blue;
        var bottomColour = redOnTop ? Blue : Red;
        // Box device bounds: x 90..110, y 90..110.
        var revealedX = revealedOnLeft ? 95 : 105;
        var hiddenX = revealedOnLeft ? 105 : 95;

        page.GetPixel(revealedX, 95).Should().Be(topColour, "the top quarter of the revealed half");
        page.GetPixel(revealedX, 105).Should().Be(bottomColour, "the bottom quarter of the revealed half");
        page.GetPixel(hiddenX, 95).Should().Be(SKColors.White, "the mask hides this half");
        page.GetPixel(hiddenX, 105).Should().Be(SKColors.White, "the mask hides this half");
    }

    /// <summary>
    /// 200x200 white page. A 240x240 DeviceRGB image, the top half red and the bottom half blue, with a 240x240
    /// DeviceGray <c>/SMask</c> that is 255 in the left half and 0 in the right half, drawn 20 pt across:
    /// a downscale, so the masked bitmap is smaller than the decoded image and takes the device-space path.
    /// </summary>
    private SKBitmap Render(string ctm)
    {
        var image = new StringBuilder();
        var mask = new StringBuilder();
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                image.Append(y < Size / 2 ? "ff0000" : "0000ff");
                mask.Append(x < Size / 2 ? "ff" : "00");
            }
        }
        image.Append('>');
        mask.Append('>');

        var content = $"q {ctm} cm /Im1 Do Q\n";
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 200 200] >>",
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /XObject << /Im1 5 0 R >> >> >>",
            RawPdf.Stream(content),
            RawPdf.Stream($"{image}", $"/Type /XObject /Subtype /Image /Width {Size} /Height {Size} /BitsPerComponent 8 "
                + "/ColorSpace /DeviceRGB /SMask 6 0 R /Filter /ASCIIHexDecode"),
            RawPdf.Stream($"{mask}", $"/Type /XObject /Subtype /Image /Width {Size} /Height {Size} /BitsPerComponent 8 "
                + "/ColorSpace /DeviceGray /Filter /ASCIIHexDecode"),
        };

        var path = Path.Combine(Path.GetTempPath(), $"excise-2245-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, RawPdf.FromObjects(objects));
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
