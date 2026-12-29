using AwesomeAssertions;
using Excise.Core.Fonts;
using Xunit;

namespace Excise.Core.Tests.Fonts;

public class Type1TextTests
{
    [Theory]
    [InlineData("12 x", true, 12, 2)]
    [InlineData("-7", true, -7, 2)]
    [InlineData("-x", false, 0, 0)]
    [InlineData("", false, 0, 0)]
    public void ANumber_IsReadUpToItsEnd(string text, bool isNumber, int expected, int end)
    {
        var index = 0;

        Type1Text.TryReadInt(text, ref index, out var value).Should().Be(isNumber);

        value.Should().Be(expected);
        index.Should().Be(end);
    }

    [Fact]
    public void ANumberThatIsTooLarge_IsAnError()
    {
        var index = 0;
        FluentActions.Invoking(() => Type1Text.TryReadInt("99999999999", ref index, out _)).Should().Throw<OverflowException>();
    }
}
