using AwesomeAssertions;
using static Excise.Rendering.Tests.RendererMigration.MigrationFixture;

namespace Excise.Rendering.Tests.RendererMigration;

/// <summary>
/// #2386 step 4 drew each glyph inside a string at the walker's pen. For a font whose
/// advances the walker can only guess (missing from the resources: a flat 600; a
/// non-embedded, non-standard font with no /Widths: a substitute standard face), the
/// renderer draws a different substitute, so its glyphs came out spread apart or
/// overlapping ("Thi s i s a r at her" on pdfium weblinks.pdf, #2417, #2435). Such a
/// string keeps the drawn face's own layout: here the I stems sit closer than the
/// 600-unit (24 pt) guess and evenly spaced.
/// </summary>
[Trait("Kind", "Unit")]
public class GuessedAdvanceTextLayoutTests
{
    [Theory]
    [InlineData("", "/F9", "a font name missing from the resources")]
    // The name must be installed nowhere: a real face is drawn as itself, and a monospaced
    // one (Monaco on macOS) really is 600 units wide, the same as the guess.
    [InlineData("/Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /ExciseNoSuchFace-Regular >> >>", "/F1", "a non-embedded, non-standard font with no /Widths")]
    public void GlyphsInsideTheString_FollowTheDrawnFace(string resources, string font, string what)
    {
        var f = new MigrationFixture(300, 200);
        using var bmp = Render(f.Build(resources, $"BT {font} 40 Tf 20 100 Td (IIII) Tj ET"));
        var stems = Ink.RunStarts(bmp, 112);

        stems.Should().HaveCount(4, what);
        var steps = stems.Zip(stems.Skip(1), (a, b) => b - a).ToList();
        steps.Should().AllSatisfy(s => s.Should().BeApproximately(steps[0], 1.5, $"{what}: one face advance per glyph"));
        steps[0].Should().BeLessThan(22, $"{what}: the drawn face's I, not the 600-unit guess");
    }

    /// <summary>
    /// #2435: a standard-14 name missing from the resources (a form-field appearance with an
    /// empty /Resources saying <c>/Helvetica 12 Tf</c>) is priced by that face's metrics, so
    /// the walker's pens hold inside the string, Tc included: Helvetica's I is 278 units.
    /// </summary>
    [Fact]
    public void AStandardFontNameMissingFromTheResources_AdvancesByItsMetrics()
    {
        var f = new MigrationFixture(300, 200);
        using var bmp = Render(f.Build("", "BT /Helvetica 40 Tf 6 Tc 20 100 Td (III) Tj ET"));
        var stems = Ink.RunStarts(bmp, 112);

        stems.Should().HaveCount(3);
        (stems[1] - stems[0]).Should().BeApproximately(278 * 40 / 1000.0 + 6, 1.5);
        (stems[2] - stems[1]).Should().BeApproximately(278 * 40 / 1000.0 + 6, 1.5);
    }
}
