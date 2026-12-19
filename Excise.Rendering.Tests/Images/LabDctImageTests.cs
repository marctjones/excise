using AwesomeAssertions;
using Xunit;

namespace Excise.Rendering.Tests.Images;

/// <summary>
/// #2281: a DCTDecode image in a <c>/Lab</c> space. Its samples map to L* in
/// 0..100 and a*/b* in <c>/Range</c> (ISO 32000-2 §8.6.5.4, §8.9.5.2), as a Flate
/// image's do. Since #2269 the decoded bytes reached Lab as sample/255, so the
/// image drew almost black (4,2,2).
/// <para>Expected: the flat sample (200,100,50) under
/// <c>/Range [-128 127 -128 127]</c> at 72 dpi is (0,214,255) in mutool,
/// pdftocairo and Ghostscript, (0,216,255) in PDFium and (0,213,255) in PDFBox.</para>
/// </summary>
[Trait("Kind", "Unit")]
public sealed class LabDctImageTests
{
    private const string Lab = "[/Lab << /WhitePoint [0.9642 1 0.8249] /Range [-128 127 -128 127] >>]";
    private const int Tolerance = 4;

    [Theory]
    [InlineData(false)] // JFIF YCbCr: Skia's generic decode
    [InlineData(true)]  // Adobe transform 0: excise's libjpeg RGB path
    public void LabSamples_MapThroughTheRange(bool adobeRgb)
    {
        var jpeg = ColorantDctFixture.FlatJpeg(ColorantDctFixture.Rgb, adobeRgb);

        // Object 6 (the fixture's tint function) is not referenced by a Lab space.
        using var bitmap = ColorantDctFixture.Render(ColorantDctFixture.Pdf(jpeg, Lab, "0", 1));

        var (x, y) = ColorantDctFixture.Device(8, 8);
        var drawn = ColorantDctFixture.Rgb3(bitmap.GetPixel(x, y));
        drawn.R.Should().BeCloseTo(0, Tolerance, $"drawn {drawn}");
        drawn.G.Should().BeCloseTo(214, Tolerance, $"drawn {drawn}");
        drawn.B.Should().BeCloseTo(255, Tolerance, $"drawn {drawn}");
    }
}
