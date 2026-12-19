using AwesomeAssertions;
using Excise.Core.Document;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Images;

/// <summary>
/// #2279: a JPXDecode image with a dictionary <c>/ColorSpace</c>. ISO 32000-2 §7.4.9:
/// the dictionary space "shall determine how the image samples are interpreted, and the
/// colour space specifications in the JPEG 2000 data shall be ignored". excise drew
/// opj_decompress's 3-channel output as display RGB before the dictionary was read, and
/// opj (built with lcms2) had already applied an sRGB, CIELab or ICC header itself.
/// <para>Every expected value is what mutool, pdftocairo, Ghostscript and PDFium draw for
/// the flat sample (200, 100, 50) at 72 dpi (PDFium draws CalRGB as DeviceRGB and is left
/// out of that row); measured for the image-colour design note on #2279. The header never
/// changes the answer when a dictionary space is present.</para>
/// </summary>
[Trait("Kind", "Unit")]
public sealed class JpxDictionaryColourSpaceTests
{
    private const int Tolerance = 4;

    private const string Lab = "[/Lab << /WhitePoint [0.9642 1 0.8249] /Range [-128 127 -128 127] >>]";
    private const string CalRgb = "[/CalRGB << /WhitePoint [0.9642 1 0.8249] /Gamma [1 1 1] " +
                                  "/Matrix [0.4361 0.2225 0.0139 0.3851 0.7169 0.0971 0.1431 0.0606 0.7141] >>]";
    private const string DeviceN = "[/DeviceN [/Cyan /Magenta /Yellow] /DeviceCMYK 6 0 R]";

    public static TheoryData<string, string, int, int, int> Cases()
    {
        var data = new TheoryData<string, string, int, int, int>();
        foreach (var header in new[] { "bare", "sRGB", "CIELab-default", "CIELab-like-PDF", "ICC" })
        {
            data.Add(header, "DeviceRGB", 200, 100, 50);
            data.Add(header, "ICCBased", 229, 168, 122);
            data.Add(header, "Lab", 0, 214, 255);
            data.Add(header, "CalRGB", 229, 168, 122);
            data.Add(header, "DeviceN", 55, 133, 172);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void DictionarySpace_InterpretsTheRawSamples(string header, string space, int r, int g, int b)
        => AssertCentre(Render(Image(header), space), (r, g, b));

    /// <summary>
    /// sYCC (EnumCS 18) is the one header the references treat as decoding, not as colour:
    /// mutool, Ghostscript and PDFium convert YCC to RGB and then apply the dictionary space;
    /// pdftocairo ignores it. Following the majority is decision D1 in the design note
    /// (pending); this pins today's DeviceRGB result and the matching ICCBased one.
    /// </summary>
    [Theory]
    [InlineData("DeviceRGB", 90, 255, 150)]
    [InlineData("ICCBased", 160, 255, 202)]
    public void SyccHeader_IsDecodedBeforeTheDictionarySpace(string space, int r, int g, int b)
        => AssertCentre(Render(Image("sYCC"), space), (r, g, b));

    /// <summary>
    /// A cdef box that maps codestream channels 0, 1, 2 to colours 3, 2, 1 is honoured with
    /// a dictionary space too: mutool, pdftocairo, Ghostscript and PDFium all draw
    /// (50, 100, 200).
    /// </summary>
    /// <para>The no-dictionary and sYCC rows keep the JP2 with the codec, which applies
    /// cdef itself; excise must not apply it a second time. sYCC: mutool, Ghostscript and
    /// PDFium draw (150, 8, 0); pdftocairo, which does not decode sYCC, (50, 100, 200).</para>
    [Theory]
    [InlineData(16, "DeviceRGB", 50, 100, 200)]
    [InlineData(16, null, 50, 100, 200)]
    [InlineData(18, "DeviceRGB", 150, 8, 0)]
    public void CdefChannelOrder_IsAppliedOnce(int enumCs, string? space, int r, int g, int b)
    {
        var jp2 = JpxColourFixtures.Jp2(
            JpxColourFixtures.FlatRgbCodestream(), 3, [JpxColourFixtures.Enumerated(enumCs)],
            JpxColourFixtures.Cdef((0, 0, 3), (1, 0, 2), (2, 0, 1)));

        AssertCentre(Render(jp2, space), (r, g, b));
    }

    private static byte[] Image(string header)
    {
        var codestream = JpxColourFixtures.FlatRgbCodestream();
        return header switch
        {
            "bare" => codestream,
            "sRGB" => JpxColourFixtures.Jp2(codestream, 3, [JpxColourFixtures.Enumerated(16)]),
            "sYCC" => JpxColourFixtures.Jp2(codestream, 3, [JpxColourFixtures.Enumerated(18)]),
            "CIELab-default" => JpxColourFixtures.Jp2(codestream, 3, [JpxColourFixtures.Enumerated(14)]),
            "CIELab-like-PDF" => JpxColourFixtures.Jp2(codestream, 3,
                [JpxColourFixtures.Enumerated(14, JpxColourFixtures.LabRangeLikePdf)]),
            "ICC" => JpxColourFixtures.Jp2(codestream, 3,
                [JpxColourFixtures.RestrictedIcc(JpxColourFixtures.LinearSrgbPrimariesProfile())]),
            _ => throw new ArgumentOutOfRangeException(nameof(header)),
        };
    }

    private static SKBitmap Render(byte[] image, string? space)
    {
        var profile = JpxColourFixtures.LinearSrgbPrimariesProfile();
        var (colorSpace, extra) = space switch
        {
            null => ((string?)null, ("null", (byte[]?)null)),
            "DeviceRGB" => ("/DeviceRGB", ("null", null)),
            "ICCBased" => ("[/ICCBased 6 0 R]", ("<< /N 3 /Alternate /DeviceRGB /Length %LENGTH% >>", profile)),
            "Lab" => (Lab, ("null", null)),
            "CalRGB" => (CalRgb, ("null", null)),
            "DeviceN" => (DeviceN, ("<< /FunctionType 4 /Domain [0 1 0 1 0 1] /Range [0 1 0 1 0 1 0 1] /Length %LENGTH% >>",
                System.Text.Encoding.ASCII.GetBytes("{0}"))),
            _ => throw new ArgumentOutOfRangeException(nameof(space)),
        };

        using var document = PdfDocument.Open(JpxColourFixtures.Pdf(image, "JPXDecode", colorSpace, "", extra));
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
