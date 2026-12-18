using AwesomeAssertions;
using Excise.Core.Document;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Renderer;

/// <summary>
/// The renderer's copy of the optional-content rule must survive a self-referencing
/// graph (#2262): the cycle counts as visible, and a bare-name property agrees with
/// Core (hidden when it names a default-OFF layer).
/// </summary>
[Trait("Kind", "Unit")]
public sealed class OptionalContentCycleRenderTests
{
    // SECRET line sits at y=600 (PDF) = 192 from the top at 72 dpi; 24 pt text.
    private static int InkInSecretBand(byte[] pdf)
    {
        using var doc = PdfDocument.Open(pdf);
        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1), new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });
        var ink = 0;
        for (var y = 170; y < 200; y++)
            for (var x = 90; x < 400; x++)
                if (bitmap.GetPixel(x, y).Red < 128)
                    ink++;
        return ink;
    }

    [Fact(Timeout = 20000)]
    public void OcmdVeNamesItself_RendersVisible() =>
        InkInSecretBand(OptionalContentCycleFixtures.OcmdVeNamesItself()).Should().BeGreaterThan(100);

    [Fact(Timeout = 20000)]
    public void VeArrayNestsBackToItself_RendersVisible() =>
        InkInSecretBand(OptionalContentCycleFixtures.VeArrayNestsBackToItself()).Should().BeGreaterThan(100);

    [Fact(Timeout = 20000)]
    public void OcWrapperPointsAtItself_RendersVisible() =>
        InkInSecretBand(OptionalContentCycleFixtures.OcWrapperPointsAtItself()).Should().BeGreaterThan(100);

    [Fact(Timeout = 20000)]
    public void OcmdsPointAtEachOther_RendersVisible() =>
        InkInSecretBand(OptionalContentCycleFixtures.OcmdsPointAtEachOther()).Should().BeGreaterThan(100);

    [Fact(Timeout = 20000)]
    public void BareNameProperty_NamingAHiddenLayer_RendersHidden() =>
        InkInSecretBand(OptionalContentCycleFixtures.BareNamePropertyForHiddenLayer()).Should().Be(0);
}
