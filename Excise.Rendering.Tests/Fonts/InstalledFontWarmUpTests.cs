using AwesomeAssertions;
using Excise.Core.Document;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Fonts;

/// <summary>
/// #2522: the app lists the installed fonts on a background thread at start-up. A page with a
/// non-embedded font rendered while that runs, as many times as it is asked to, draws the same
/// pixels as one rendered without it.
/// </summary>
[Trait("Kind", "Unit")]
public sealed class InstalledFontWarmUpTests
{
    [Fact]
    public async Task WarmUp_RacingARender_ChangesNoPixel()
    {
        var pdf = SubstituteFontFixture.OneLinePdf("TimesNewRomanPSMT", 32 | 2, "", "Warm fonts (#2522)");
        using var expected = Render(pdf);

        for (var i = 0; i < 8; i++)
            SkiaRenderer.WarmInstalledFontFamiliesInBackground();
        var renders = Enumerable.Range(0, 4).Select(_ => Task.Run(() => Render(pdf))).ToArray();
        var actuals = await Task.WhenAll(renders).WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);

        foreach (var actual in actuals)
        {
            using (actual)
                actual.Bytes.Should().Equal(expected.Bytes);
        }
    }

    private static SKBitmap Render(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        return new SkiaRenderer().RenderPage(document.GetPage(1), new RenderOptions { Dpi = 72 });
    }
}
