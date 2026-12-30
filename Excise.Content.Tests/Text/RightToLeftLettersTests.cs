using AwesomeAssertions;
using Excise.Content.Text;
using Xunit;

namespace Excise.Content.Tests.Text;

public class RightToLeftLettersTests
{
    [Theory]
    [InlineData("\u05D0", true)] // Hebrew
    [InlineData("\u0627", true)] // Arabic
    [InlineData("\uFEFB", true)] // Arabic presentation form
    [InlineData("a\U0001E900", true)] // Adlam, above U+FFFF
    [InlineData("\u0663", false)] // Arabic-Indic digit
    [InlineData("\U0001F600", false)] // emoji
    [InlineData("\uD83A", false)] // half of an Adlam letter
    [InlineData("abc 12", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void AreIn_FindsRightToLeftLetters(string? text, bool expected) =>
        RightToLeftLetters.AreIn(text).Should().Be(expected);
}
