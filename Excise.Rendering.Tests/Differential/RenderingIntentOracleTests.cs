using System;
using System.IO;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Rendering.Differential;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Differential;

/// <summary>
/// #2224: which ICC intent table a fill is drawn through, judged by mutool, never by
/// excise. The fixture profile maps every colour to red through A2B0 (perceptual), green
/// through A2B1 (relative colorimetric) and blue through A2B2 (saturation), so the hue of a
/// bar names the tag. excise read A2B0 whatever the graphics state said, which painted every
/// bar red; mutool and Ghostscript paint an unmarked fill green (§8.4.1: the initial intent
/// is RelativeColorimetric).
/// <para>Ghostscript is a second reference for the unmarked fills only: it paints the
/// perceptual and saturation bars of this profile black.</para>
/// </summary>
[Trait("Kind", "Oracle")]
public class RenderingIntentOracleTests
{
    private const int Dpi = 72;

    private enum Hue { Red, Green, Blue, Other }

    /// <summary>
    /// Five 40 pt bars, all <c>/CS0 cs .5 .5 .5 sc</c>:
    /// no <c>ri</c> (rule 7: the fixture that omits the operator),
    /// <c>/Perceptual ri</c> inside <c>q</c>, <c>/RI /Perceptual</c> through <c>gs</c> inside <c>q</c>,
    /// after the <c>Q</c>s (restored), and <c>/RI /Saturation</c> through <c>gs</c>.
    /// </summary>
    [Fact]
    public void IntentFromTheGraphicsState_SelectsTheProfileTable_AsMutoolDoes()
    {
        const string content =
            "/CS0 cs 0.5 0.5 0.5 sc 0 0 40 100 re f " +
            "q /Perceptual ri 40 0 40 100 re f Q " +
            "q /GSP gs 80 0 40 100 re f Q " +
            "120 0 40 100 re f " +
            "q /GSS gs 160 0 40 100 re f Q";

        AssertBars(content,
            (20, Hue.Green, "no ri: the initial RelativeColorimetric reads A2B1"),
            (60, Hue.Red, "/Perceptual ri reads A2B0"),
            (100, Hue.Red, "ExtGState /RI /Perceptual reads A2B0"),
            (140, Hue.Green, "Q restores the intent q saved"),
            (180, Hue.Blue, "ExtGState /RI /Saturation reads A2B2"));
    }

    /// <summary>
    /// §8.6.5.8 applies the intent in force when the path is painted, so an <c>ri</c> after
    /// the <c>sc</c> still decides the fill. mutool converts at paint time; excise converts at
    /// <c>sc</c> and converts again on <c>ri</c>.
    /// </summary>
    [Fact]
    public void IntentSetAfterTheColour_AppliesToTheNextFill()
    {
        const string content =
            "/CS0 cs 0.5 0.5 0.5 sc 0 0 40 100 re f " +
            "/Perceptual ri 40 0 40 100 re f " +
            "/RelativeColorimetric ri q 0.2 g Q /Saturation ri 80 0 40 100 re f";

        AssertBars(content,
            (20, Hue.Green, "colour set under the initial intent"),
            (60, Hue.Red, "ri after sc: the fill uses Perceptual"),
            (100, Hue.Blue, "a g inside q/Q leaves the ICC colour, which Saturation then converts"));
    }

    /// <summary>
    /// <c>Q</c> restores a non-default intent: a colour set after the <c>Q</c> converts with the
    /// Saturation the outer state holds, not the initial RelativeColorimetric.
    /// </summary>
    [Fact]
    public void QRestoresANonDefaultIntent_ForColoursSetAfterIt()
    {
        const string content =
            "/Saturation ri /CS0 cs 0.5 0.5 0.5 sc q /Perceptual ri 0 0 40 100 re f Q " +
            "0.5 0.5 0.5 sc 40 0 40 100 re f";

        AssertBars(content,
            (20, Hue.Red, "Perceptual inside q"),
            (60, Hue.Blue, "after Q the colour set again converts with the restored Saturation"));
    }

    /// <summary>
    /// GWG132 p1: an ICCBased CMYK green (ISO Coated v2, .75 0 1 0) on a page whose
    /// OutputIntent is ISO Coated v2 300 %. mutool draws (57, 170, 53), Ghostscript
    /// (55, 170, 52). Through the perceptual tables and the DeviceCMYK table excise drew
    /// (60, 178, 76); with the relative colorimetric tables but no black point
    /// compensation lcms gives (65, 171, 61).
    /// </summary>
    [Fact]
    public void Gwg132_IccBasedCmykGreen_OnAnIsoCoatedPage_MatchesBothReferences()
    {
        var path = TestRepoLayout.FindFile("test-pdfs", "ghent", "extracted", "patches", "Ghent_PDF_Output_Suite_V50_Patches",
            "Categories", "3-ICC-CMS", "Patches", "GWG132_ICCbasedCMYK_OverPrint_x4.pdf");
        Assert.SkipWhen(path == null, "gitignored Ghent corpus not present (GWG132_ICCbasedCMYK_OverPrint_x4.pdf)."); // [requires: corpus:ghent]
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed [requires: tool:mutool]");
        OracleTools.Require(GhostscriptReferenceRenderer.IsAvailable, "Ghostscript not installed [requires: tool:gs]");

        using var mutool = MutoolReferenceRenderer.RenderPage(path!, 1, Dpi)!;
        using var gs = GhostscriptReferenceRenderer.RenderPage(path!, 1, Dpi)!;
        using var doc = PdfDocument.Open(path!);
        using var excise = new SkiaRenderer().RenderPage(doc.GetPage(1),
            new RenderOptions { Dpi = Dpi, BackgroundColor = SKColors.White });

        // Centre of the 56.7 pt green square at (129, 56.3) on a 141.7 pt high page.
        const int x = 157, y = 57;
        var m = mutool.GetPixel(x, y);
        var g = gs.GetPixel(x, y);
        var e = excise.GetPixel(x, y);
        m.Green.Should().BeGreaterThan(150, $"fixture sanity: mutool draws the green patch here, not {m}");
        Distance(e, m).Should().BeLessThanOrEqualTo(8, $"excise {e}, mutool {m}");
        Distance(e, g).Should().BeLessThanOrEqualTo(8, $"excise {e}, Ghostscript {g}");
    }

    private static int Distance(SKColor a, SKColor b)
        => Math.Max(Math.Abs(a.Red - b.Red), Math.Max(Math.Abs(a.Green - b.Green), Math.Abs(a.Blue - b.Blue)));

    private static void AssertBars(string content, params (int X, Hue Expected, string What)[] bars)
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed [requires: tool:mutool]");
        OracleTools.Require(GhostscriptReferenceRenderer.IsAvailable, "Ghostscript not installed [requires: tool:gs]");
        var path = Path.Combine(Path.GetTempPath(), $"excise-2224-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, RenderingIntentFixtures.BuildPdf(RenderingIntentFixtures.BuildProfile([0, 1, 2]), content));
        try
        {
            using var mutool = MutoolReferenceRenderer.RenderPage(path, 1, Dpi)!;
            using var gs = GhostscriptReferenceRenderer.RenderPage(path, 1, Dpi)!;
            using var doc = PdfDocument.Open(path);
            using var excise = new SkiaRenderer().RenderPage(doc.GetPage(1),
                new RenderOptions { Dpi = Dpi, BackgroundColor = SKColors.White });

            foreach (var (x, expected, what) in bars)
            {
                var m = mutool.GetPixel(x, 50);
                var e = excise.GetPixel(x, 50);
                Classify(m).Should().Be(expected, $"fixture sanity: mutool draws {what} as {expected}, drew {m}");
                Classify(e).Should().Be(Classify(m), $"{what}: excise {e}, mutool {m}");
                if (expected == Hue.Green)
                {
                    var g = gs.GetPixel(x, 50);
                    Classify(g).Should().Be(Hue.Green, $"fixture sanity: Ghostscript draws {what} green, drew {g}");
                }
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    // The three tables are a saturated red, green and blue; a dominant channel 40 levels
    // above the others names one, and anything else (black, grey) names none.
    private static Hue Classify(SKColor c)
    {
        if (c.Red > c.Green + 40 && c.Red > c.Blue + 40) return Hue.Red;
        if (c.Green > c.Red + 40 && c.Green > c.Blue + 40) return Hue.Green;
        if (c.Blue > c.Red + 40 && c.Blue > c.Green + 40) return Hue.Blue;
        return Hue.Other;
    }
}
