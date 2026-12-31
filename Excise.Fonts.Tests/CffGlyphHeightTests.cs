using AwesomeAssertions;
using Excise.TestSupport.Fixtures;
using Xunit;

namespace Excise.Fonts.Tests;

/// <summary>The expected heights are those fontTools' ControlBoundsPen gives for the same glyphs.</summary>
public class CffGlyphHeightTests
{
    [Fact]
    public void HeightsOfAnOpenTypeFont()
    {
        var cff = SfntGlyphEditor.CffOf(TestFontFixtures.LoadLibertinusSerifCffBytes())!;
        var heights = CffGlyphHeight.Read(cff)!;

        // H, g, period, and E with an accent; the last glyph isn't there.
        new[] { 41, 72, 15, 137, 70000 }.Select(heights.Of).Should().Equal(0.647, 0.462, 0.096, 0.82, null);
    }

    [Fact]
    public void NothingIsSaidOfAFontWithOtherUnits_OrOneThatCannotBeRead()
    {
        CffGlyphHeight.Read([1, 2, 3]).Should().BeNull();
        CffGlyphHeight.Read(TestFontFixtures.LoadDejaVuSansBytes()).Should().BeNull();
    }

    [Theory]
    [InlineData("Helvetica", "H", 0.75)]
    [InlineData("ABCDEF+Arial,Bold", "g", 0.75)]
    [InlineData("Times New Roman", "|", 0.84)]
    [InlineData("Helvetica", " ", 0.0)]
    [InlineData("Helvetica", "\u00C9", null)]
    [InlineData("Symbol", "H", null)]
    [InlineData("Calibri", "H", null)]
    [InlineData(null, "H", null)]
    public void AStandardFontThatIsNotInTheFile_HasAHeightNoReaderPasses(string? font, string character, double? height)
    {
        StandardFontHeight.Of(font, character).Should().Be(height);
    }
}
