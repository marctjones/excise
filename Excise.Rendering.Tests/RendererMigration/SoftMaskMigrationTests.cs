using AwesomeAssertions;
using static Excise.Rendering.Tests.RendererMigration.MigrationFixture;

namespace Excise.Rendering.Tests.RendererMigration;

/// <summary>
/// Soft-mask groups (ISO 32000-2 §11.6.5) for #2386 step 5: the mask group is drawn in a
/// child render context, and its content runs through the render's walker in a nested
/// frame like any form. Every page paints red through a luminosity mask whose group draws
/// white, so red marks where the group painted. Each expectation was checked against
/// mutool 1.23, pdftocairo and Ghostscript at 72 dpi.
/// </summary>
[Trait("Kind", "Unit")]
public class SoftMaskMigrationTests
{
    private static byte[] Masked(string pageContent, string groupContent, Func<MigrationFixture, string>? groupResources = null)
    {
        var f = new MigrationFixture();
        var font = f.AddType3Font(new[] { TextPositioningMigrationTests.Square }, new[] { 1000.0 });
        var extra = groupResources?.Invoke(f) ?? "";
        var group = f.AddForm("0 0 200 200", groupContent,
            $"/Group << /S /Transparency /CS /DeviceGray >> /Resources << /Font << /F1 {font} 0 R >> {extra} >>");
        return f.Build($"/ExtGState << /M << /SMask << /S /Luminosity /G {group} 0 R >> >> >> /Font << /F1 {font} 0 R >>",
            pageContent);
    }

    private const string TwoGlyphs = "1 g BT /F1 10 Tf 20 100 Td [(A) -1000 (A)] TJ ET";

    [Fact]
    public void TextInTheMaskGroup_IsPlacedAsInTheReferences()
    {
        using var bmp = Render(Masked("/M gs 1 0 0 rg 0 0 200 200 re f", TwoGlyphs));
        Ink.RunStarts(bmp, 105, Ink.IsRed).Should().Equal(20, 40);
    }

    [Fact]
    public void TheMaskGroup_TakesTheTextStateSetBeforeTheGs()
    {
        // 5 Tc before the gs spaces the glyphs: mutool, pdftocairo and Ghostscript all
        // draw the second at 45. The group used to start from the initial text state.
        using var bmp = Render(Masked("BT 5 Tc ET /M gs 1 0 0 rg 0 0 200 200 re f", TwoGlyphs));
        Ink.RunStarts(bmp, 105, Ink.IsRed).Should().Equal(20, 45);
    }

    [Fact]
    public void TheMaskGroup_TakesAnInvisibleRenderModeSetBeforeTheGs()
    {
        using var bmp = Render(Masked("BT 3 Tr ET /M gs 1 0 0 rg 0 0 200 200 re f", TwoGlyphs));
        Ink.Count(bmp, Ink.IsRed).Should().Be(0, "the group's text is invisible, so the mask hides everything");
    }

    [Fact]
    public void ATilingPatternInTheMaskGroup_PaintsItsCells()
    {
        using var bmp = Render(Masked("/M gs 1 0 0 rg 0 0 200 200 re f", "/Pattern cs /P scn 0 0 100 100 re f",
            f => $"/Pattern << /P {f.AddStream("<< /Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 10 10] /XStep 10 /YStep 10 /Resources << >> >>", "1 g 0 0 5 5 re f")} 0 R >>"));
        Ink.Count(bmp, Ink.IsRed).Should().Be(100 * 25, "the white quarter of each of 100 cells");
    }

    [Fact]
    public void TheMaskGroup_IgnoresTextParametersSetAfterTheGs()
    {
        // #2432: the group takes the text state at the gs. pdftocairo and Ghostscript draw the
        // second glyph at 40; mutool applies the 5 Tc set between the gs and the paint (45).
        using var bmp = Render(Masked("/M gs BT 5 Tc ET 1 0 0 rg 0 0 200 200 re f", TwoGlyphs));
        Ink.RunStarts(bmp, 105, Ink.IsRed).Should().Equal(20, 40);
    }

    [Fact]
    public void TheMaskGroup_IgnoresARenderModeSetAfterTheGs()
    {
        // #2432: pdftocairo and Ghostscript draw the glyphs; mutool applies the 3 Tr and draws none.
        using var bmp = Render(Masked("/M gs BT 3 Tr ET 1 0 0 rg 0 0 200 200 re f", TwoGlyphs));
        Ink.RunStarts(bmp, 105, Ink.IsRed).Should().Equal(20, 40);
    }

    [Fact]
    public void APatternInTheMaskGroup_LivesInTheGsTimeSpace_NotThePaints()
    {
        // §11.6.5.1: a cm between the gs and the paint scales the red fill, not the mask, so
        // the pattern's 5 x 5 white quarters stay 5 x 5 (#2386 step 6f: the walker's frame for
        // the group now starts from the gs-time CTM too).
        using var bmp = Render(Masked("/M gs 2 0 0 2 0 0 cm 1 0 0 rg 0 0 100 100 re f", "/Pattern cs /P scn 0 0 100 100 re f",
            f => $"/Pattern << /P {f.AddStream("<< /Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 10 10] /XStep 10 /YStep 10 /Resources << >> >>", "1 g 0 0 5 5 re f")} 0 R >>"));
        Ink.Count(bmp, Ink.IsRed).Should().Be(100 * 25);
    }
}
