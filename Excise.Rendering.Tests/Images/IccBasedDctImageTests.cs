using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Images;

/// <summary>
/// #2269: a DCTDecode image in an ICCBased RGB space. DCTDecode is a filter
/// (ISO 32000-2 §7.4.8): its output is component samples, which the image's
/// <c>/ColorSpace</c> interprets as it does a Flate image's (§8.9.5). excise drew
/// the JPEG's own RGB and skipped the profile; freeculture's cover red came out
/// as the raw (240,1,33) where mutool, pdftocairo, PDFium and Ghostscript draw
/// (237,64,51).
/// <para>The fixture profile is a matrix/TRC RGB profile with the sRGB primaries
/// (adapted to D50) and LINEAR tone curves, so a sample s means linear light s and
/// the colour drawn is the sRGB encoding of s, computed here from the sRGB
/// transfer function, not by excise.</para>
/// </summary>
[Trait("Kind", "Unit")]
public sealed class IccBasedDctImageTests
{
    private const int Tolerance = 4;

    [Theory]
    [InlineData(false)] // JFIF YCbCr: Skia's generic decode
    [InlineData(true)]  // Adobe transform 0: excise's libjpeg RGB path
    public void LinearProfile_SamplesAreConvertedThroughTheProfile(bool adobeRgb)
    {
        var jpeg = ColorantDctFixture.FlatJpeg(ColorantDctFixture.Rgb, adobeRgb);

        using var bitmap = ColorantDctFixture.Render(Pdf(jpeg, JpxColourFixtures.LinearSrgbPrimariesProfile()));

        var (x, y) = ColorantDctFixture.Device(8, 8);
        var drawn = ColorantDctFixture.Rgb3(bitmap.GetPixel(x, y));
        var expected = (
            SrgbEncode(ColorantDctFixture.Rgb[0]),
            SrgbEncode(ColorantDctFixture.Rgb[1]),
            SrgbEncode(ColorantDctFixture.Rgb[2]));
        drawn.R.Should().BeCloseTo(expected.Item1, Tolerance, $"drawn {drawn}, expected {expected}");
        drawn.G.Should().BeCloseTo(expected.Item2, Tolerance, $"drawn {drawn}, expected {expected}");
        drawn.B.Should().BeCloseTo(expected.Item3, Tolerance, $"drawn {drawn}, expected {expected}");
    }

    private static int SrgbEncode(byte sample)
    {
        var linear = sample / 255.0;
        var encoded = linear <= 0.0031308 ? 12.92 * linear : (1.055 * Math.Pow(linear, 1 / 2.4)) - 0.055;
        return (int)Math.Round(encoded * 255);
    }

    /// <summary>The <see cref="ColorantDctFixture"/> page, with the profile as object 6.</summary>
    private static byte[] Pdf(byte[] jpeg, byte[] profile)
    {
        var content = Ascii("q 80 0 0 80 10 10 cm /Im0 Do Q");
        var size = ColorantDctFixture.Size;
        var objects = new List<byte[]>
        {
            Ascii("<< /Type /Catalog /Pages 2 0 R >>"),
            Ascii("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            Ascii("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] " +
                  "/Resources << /XObject << /Im0 5 0 R >> >> /Contents 4 0 R >>"),
            Stream($"<< /Length {content.Length} >>", content),
            Stream($"<< /Type /XObject /Subtype /Image /Width {size} /Height {size} /BitsPerComponent 8 " +
                   $"/ColorSpace [/ICCBased 6 0 R] /Filter /DCTDecode /Length {jpeg.Length} >>", jpeg),
            Stream($"<< /N 3 /Alternate /DeviceRGB /Length {profile.Length} >>", profile),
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
