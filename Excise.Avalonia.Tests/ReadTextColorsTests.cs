using Avalonia.Media;
using AwesomeAssertions;
using Excise.Avalonia.Controls;
using Xunit;

namespace Excise.Avalonia.Tests;

/// <summary>Text read from under a box is on a solid color that stands out from the page around it.</summary>
public sealed class ReadTextColorsTests
{
    [Theory]
    [InlineData("#FFFFFF", true)]
    [InlineData("#FFF6D5", true)]
    [InlineData("#101820", true)]
    [InlineData("#808080", true)]
    [InlineData("#C00000", true)]
    [InlineData("#CDEBCF", true)]
    [InlineData("#2E9E4F", false)]
    [InlineData("#0B3D1C", false)]
    public void TheFillStandsOut_AndItsTextIsReadable(string page, bool isGreen)
    {
        var around = Color.Parse(page);
        var colors = ReadTextColors.On(around);

        ReadTextColors.Contrast(colors.Text.Color, colors.Fill.Color).Should().BeGreaterThanOrEqualTo(4.5);
        (colors.Fill.Color.G > colors.Fill.Color.B).Should().Be(isGreen);
        if (ReadTextColors.Contrast(colors.Fill.Color, around) < 3)
            colors.Edge.Should().NotBeNull("the page is about as light as the fill");
    }
}
