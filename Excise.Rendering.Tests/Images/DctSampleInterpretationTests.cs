using AwesomeAssertions;
using Excise.Core.Document;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Images;

/// <summary>
/// #2283: a DCTDecode image's samples are read through the image dictionary as a
/// Flate image's are: <c>/Decode</c> (ISO 32000-2 §8.9.5.2), the <c>/Mask</c> colour
/// key (§8.9.6.4), then the <c>/ColorSpace</c>. DCTDecode is a filter (§7.4.8); the
/// grey and RGB decode paths drew the JPEG's own bytes and ignored both entries.
/// <para>Expected values: the flat samples (200, 100, 50) and grey 120 at 72 dpi,
/// as mutool, pdftocairo, Ghostscript and PDFium draw them (measured for the #2279
/// image-colour design note). Lab with an explicit <c>/Decode</c>: Ghostscript
/// ignores it; the other three agree. A masked pixel shows the white page.</para>
/// </summary>
[Trait("Kind", "Unit")]
public sealed class DctSampleInterpretationTests
{
    private const int Tolerance = 4;
    private static readonly byte[] Grey = [120];

    private const string Lab = "[/Lab << /WhitePoint [0.9642 1 0.8249] /Range [-128 127 -128 127] >>]";
    private const string CalRgb = "[/CalRGB << /WhitePoint [0.9642 1 0.8249] /Gamma [1 1 1] " +
                                  "/Matrix [0.4361 0.2225 0.0139 0.3851 0.7169 0.0971 0.1431 0.0606 0.7141] >>]";
    private const string CalGray = "[/CalGray << /WhitePoint [0.9642 1 0.8249] /Gamma 1 >>]";
    private const string IccBased = "[/ICCBased 6 0 R]";

    public static TheoryData<string, string, string, int, int, int> Cases() => new()
    {
        { "rgb", "/DeviceRGB", "/Decode [1 0 1 0 1 0]", 55, 155, 205 },
        { "rgb", IccBased, "/Decode [1 0 1 0 1 0]", 128, 205, 232 },
        { "rgb", Lab, "/Decode [0 50 -64 64 -64 64]", 0, 101, 156 },
        { "rgb", CalRgb, "/Decode [1 0 1 0 1 0]", 128, 205, 232 },
        { "rgb", "/DeviceRGB", "/Decode [0 1 0 1 0 1]", 200, 100, 50 },
        { "grey", "/DeviceGray", "/Decode [1 0]", 135, 135, 135 },
        { "grey", CalGray, "/Decode [1 0]", 192, 192, 192 },
        { "rgb", "/DeviceRGB", "/Mask [190 210 90 110 40 60]", 255, 255, 255 },
        { "rgb", "/DeviceRGB", "/Mask [0 10 0 10 0 10]", 200, 100, 50 },
        { "rgb", IccBased, "/Mask [190 210 90 110 40 60]", 255, 255, 255 },
        { "grey", "/DeviceGray", "/Mask [110 130]", 255, 255, 255 },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void JfifSamples_GoThroughDecodeMaskAndSpace(string sample, string space, string entries, int r, int g, int b)
        => AssertCentre(Render(Jpeg(sample, adobeRgb: false), space, entries), (r, g, b));

    /// <summary>The same rows for an Adobe transform-0 RGB JPEG, excise's libjpeg path.</summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void AdobeRgbSamples_GoThroughDecodeMaskAndSpace(string sample, string space, string entries, int r, int g, int b)
    {
        Assert.SkipWhen(sample == "grey", "An Adobe transform-0 marker is written for RGB only.");
        AssertCentre(Render(Jpeg(sample, adobeRgb: true), space, entries), (r, g, b));
    }

    private static byte[] Jpeg(string sample, bool adobeRgb)
        => ColorantDctFixture.FlatJpeg(sample == "grey" ? Grey : ColorantDctFixture.Rgb, adobeRgb);

    private static SKBitmap Render(byte[] jpeg, string space, string entries)
    {
        var pdf = JpxColourFixtures.Pdf(
            jpeg, "DCTDecode", space, entries,
            ("<< /N 3 /Alternate /DeviceRGB /Length %LENGTH% >>", JpxColourFixtures.LinearSrgbPrimariesProfile()));
        using var document = PdfDocument.Open(pdf);
        return new SkiaRenderer().RenderPage(
            document.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });
    }

    private static void AssertCentre(SKBitmap bitmap, (int R, int G, int B) expected)
    {
        using (bitmap)
        {
            var pixel = bitmap.GetPixel(50, 50);
            var drawn = (pixel.Red, pixel.Green, pixel.Blue);
            ((int)drawn.Red).Should().BeCloseTo(expected.R, Tolerance, $"drawn {drawn}, references {expected}");
            ((int)drawn.Green).Should().BeCloseTo(expected.G, Tolerance, $"drawn {drawn}, references {expected}");
            ((int)drawn.Blue).Should().BeCloseTo(expected.B, Tolerance, $"drawn {drawn}, references {expected}");
        }
    }
}
