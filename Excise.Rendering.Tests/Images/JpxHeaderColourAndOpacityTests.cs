using AwesomeAssertions;
using Excise.Core.Document;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Images;

/// <summary>
/// #2279 steps 4-6: a JPXDecode image read through one interpretation step, as a Flate
/// image is. ISO 32000-2 §7.4.9 and Table 89:
/// <list type="bullet">
/// <item>No <c>/ColorSpace</c>: the JPEG 2000 colour information is used (precedence,
/// then approximation; an unsupported ICC profile falls through), else DeviceGray,
/// DeviceRGB or DeviceCMYK by colour channel count. A grey image drew red.</item>
/// <item><c>/Decode</c> applies with a <c>/ColorSpace</c> and is ignored without one;
/// a <c>/Mask</c> colour key applies.</item>
/// <item><c>/SMaskInData</c> 0 (the default) ignores packaged opacity; 1 uses it; 2
/// says the colour samples are premultiplied by it. excise applied the opacity always,
/// and wrote unpremultiplied colour into a premultiplied bitmap.</item>
/// </list>
/// Expected values: 72 dpi over a white page, as mutool, pdftocairo, Ghostscript and
/// PDFium draw them (measured for the image-colour design note on #2279); where they
/// disagree the comment on the row says which side the spec takes.
/// </summary>
[Trait("Kind", "Unit")]
public sealed class JpxHeaderColourAndOpacityTests
{
    private const int Tolerance = 4;

    private static byte[] Grey => Convert.FromBase64String(JpxColourFixtures.FlatGreyCodestreamBase64);
    private static byte[] Rgb => JpxColourFixtures.FlatRgbCodestream();
    private static byte[] Rgba => Convert.FromBase64String(JpxColourFixtures.FlatRgbaCodestreamBase64);
    private static byte[] Cmyk => Convert.FromBase64String(JpxColourFixtures.FlatCmykCodestreamBase64);

    public static TheoryData<string, int, int, int> NoDictionaryCases() => new()
    {
        // All four draw grey 200 (Ghostscript: 210 with colr 17, nothing for the bare codestream).
        { "grey-bare", 200, 200, 200 },
        { "grey-colr17", 200, 200, 200 },
        { "rgb-bare", 200, 100, 50 },
        { "rgb-colr16", 200, 100, 50 },
        // mutool, Ghostscript, PDFium; pdftocairo does not convert sYCC.
        { "rgb-colr18-sYCC", 90, 255, 150 },
        // Ghostscript; mutool, pdftocairo and PDFium ignore CIELab headers and draw the
        // raw samples. The default parameters: opj_decompress with lcms2 draws
        // (106, 206, 255), the 15444-2 Annex M definition; Ghostscript reads Lab without them.
        { "rgb-colr14-default", 106, 206, 255 },
        { "rgb-colr14-like-pdf", 0, 214, 255 },
        // mutool, Ghostscript (an ICC header); pdftocairo and PDFium draw the samples raw.
        { "rgb-icc", 229, 168, 122 },
        // An sRGB box of higher precedence wins over the ICC profile.
        { "rgb-icc-then-srgb-preferred", 200, 100, 50 },
        // CMYK (51, 26, 153, 26), colr 12: mutool, Ghostscript, PDFium (189, 189, 119);
        // pdftocairo (185, 191, 97).
        { "cmyk-colr12", 189, 189, 119 },
        // No colr: the references disagree (mutool near white, Ghostscript nothing,
        // PDFium the raw samples); §7.4.9 says DeviceCMYK by channel count, the colr 12 answer.
        { "cmyk-bare", 189, 189, 119 },
    };

    [Theory]
    [MemberData(nameof(NoDictionaryCases))]
    public void NoColorSpace_TheHeaderOrTheChannelCountDecides(string image, int r, int g, int b)
        => AssertCentre(Render(NoDictionaryImage(image), null), (r, g, b));

    [Theory]
    // mutool, pdftocairo, Ghostscript; PDFium ignores /Decode on JPX.
    [InlineData("/DeviceRGB", "/Decode [1 0 1 0 1 0]", 55, 155, 205)]
    // Without /ColorSpace §7.4.9 ignores /Decode: PDFium; mutool and pdftocairo apply it.
    [InlineData(null, "/Decode [1 0 1 0 1 0]", 200, 100, 50)]
    // pdftocairo, PDFium; mutool and Ghostscript ignore it.
    [InlineData("[/Lab << /WhitePoint [0.9642 1 0.8249] /Range [-128 127 -128 127] >>]", "/Decode [0 50 -64 64 -64 64]", 0, 101, 156)]
    // mutool, pdftocairo, Ghostscript; PDFium ignores the colour key.
    [InlineData("/DeviceRGB", "/Mask [190 210 90 110 40 60]", 255, 255, 255)]
    [InlineData(null, "/Mask [190 210 90 110 40 60]", 255, 255, 255)]
    public void DecodeAndColourKey_ApplyAsForAFlateImage(string? space, string entries, int r, int g, int b)
        => AssertCentre(Render(Rgb, space, entries), (r, g, b));

    /// <summary>
    /// A grey image's two-entry key, with or without /ColorSpace: mutool, pdftocairo,
    /// Ghostscript (and PDFium with DeviceGray) mask it. Without /ColorSpace the key
    /// was cut to the DeviceRGB placeholder's six entries and dropped.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("/DeviceGray")]
    public void GreyColourKey_UsesTheResolvedComponentCount(string? space)
        => AssertCentre(Render(Grey, space, "/Mask [190 210]"), (255, 255, 255));

    [Theory]
    // Default 0: Ghostscript, pdftocairo, PDFium draw it opaque; mutool applies the opacity.
    [InlineData("/DeviceRGB", "", 200, 100, 50)]
    [InlineData("/DeviceRGB", "/SMaskInData 0", 200, 100, 50)]
    // 1: mutool, pdftocairo, Ghostscript (PDFium 249, 240, 236).
    [InlineData("/DeviceRGB", "/SMaskInData 1", 238, 208, 193)]
    [InlineData(null, "/SMaskInData 1", 238, 208, 193)]
    // 2: the colour is premultiplied, so it is divided by the opacity first: Ghostscript;
    // mutool and pdftocairo draw it as 1, PDFium as 0.
    [InlineData("/DeviceRGB", "/SMaskInData 2", 255, 255, 228)]
    public void SMaskInData_GovernsThePackagedOpacity(string? space, string entries, int r, int g, int b)
    {
        var jp2 = JpxColourFixtures.Jp2(
            Rgba, 4, [JpxColourFixtures.Enumerated(16)],
            JpxColourFixtures.Cdef((0, 0, 1), (1, 0, 2), (2, 0, 3), (3, 1, 0)));
        AssertCentre(Render(jp2, space, entries), (r, g, b));
    }

    private static byte[] NoDictionaryImage(string image) => image switch
    {
        "grey-bare" => Grey,
        "grey-colr17" => JpxColourFixtures.Jp2(Grey, 1, [JpxColourFixtures.Enumerated(17)]),
        "rgb-bare" => Rgb,
        "rgb-colr16" => JpxColourFixtures.Jp2(Rgb, 3, [JpxColourFixtures.Enumerated(16)]),
        "rgb-colr18-sYCC" => JpxColourFixtures.Jp2(Rgb, 3, [JpxColourFixtures.Enumerated(18)]),
        "rgb-colr14-default" => JpxColourFixtures.Jp2(Rgb, 3, [JpxColourFixtures.Enumerated(14)]),
        "rgb-colr14-like-pdf" => JpxColourFixtures.Jp2(Rgb, 3,
            [JpxColourFixtures.Enumerated(14, JpxColourFixtures.LabRangeLikePdf)]),
        "rgb-icc" => JpxColourFixtures.Jp2(Rgb, 3,
            [JpxColourFixtures.RestrictedIcc(JpxColourFixtures.LinearSrgbPrimariesProfile())]),
        "rgb-icc-then-srgb-preferred" => JpxColourFixtures.Jp2(Rgb, 3,
            [JpxColourFixtures.RestrictedIcc(JpxColourFixtures.LinearSrgbPrimariesProfile()), [1, 1, 1, 0, 0, 0, 16]]),
        "cmyk-colr12" => JpxColourFixtures.Jp2(Cmyk, 4, [JpxColourFixtures.Enumerated(12)]),
        "cmyk-bare" => Cmyk,
        _ => throw new ArgumentOutOfRangeException(nameof(image)),
    };

    private static SKBitmap Render(byte[] image, string? space, string entries = "")
    {
        using var document = PdfDocument.Open(JpxColourFixtures.Pdf(image, "JPXDecode", space, entries));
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
            ((int)drawn.Red).Should().BeCloseTo(expected.R, Tolerance, $"drawn {drawn}, expected {expected}");
            ((int)drawn.Green).Should().BeCloseTo(expected.G, Tolerance, $"drawn {drawn}, expected {expected}");
            ((int)drawn.Blue).Should().BeCloseTo(expected.B, Tolerance, $"drawn {drawn}, expected {expected}");
        }
    }
}
