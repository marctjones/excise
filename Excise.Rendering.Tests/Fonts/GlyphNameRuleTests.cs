using AwesomeAssertions;
using Excise.Fonts;
using Excise.Rendering.Fonts;
using Xunit;

namespace Excise.Rendering.Tests.Fonts;

/// <summary>Drawing and text reading take one character from a glyph name (#2900).</summary>
public class GlyphNameRuleTests
{
    [Theory]
    [InlineData("uni0416", 'Ж')]
    [InlineData("u0416", 'Ж')]
    [InlineData("u00416", 'Ж')]
    [InlineData("u000416", 'Ж')]
    [InlineData("eacute", 'é')]
    [InlineData("a.sc", 'a')]
    public void ANameOfOneCharacter_IsDrawnAsItIsRead(string name, char expected)
    {
        GlyphNameChars.TryGet(name, out var drawn).Should().BeTrue();
        drawn.Should().Be(expected);
        GlyphNames.ToUnicode(name).Should().Be(expected.ToString());
    }

    [Theory]
    [InlineData("u0000416")] // More than six digits.
    [InlineData("uD800")] // Half a character.
    [InlineData("uni 416")]
    public void ANameThatIsNoCharacter_IsNeitherReadNorDrawn(string name)
    {
        GlyphNameChars.TryGet(name, out _).Should().BeFalse();
        GlyphNames.ToUnicode(name).Should().BeNull();
    }

    [Theory]
    [InlineData("uni00410416", "AЖ")]
    [InlineData("u1F600", "😀")]
    public void ANameOfMore_IsReadButHasNoSingleCharacterToDrawBy(string name, string expected)
    {
        GlyphNameChars.TryGet(name, out _).Should().BeFalse();
        GlyphNames.ToUnicode(name).Should().Be(expected);
    }
}
