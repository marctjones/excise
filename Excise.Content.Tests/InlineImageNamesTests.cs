using AwesomeAssertions;
using Excise.Core.Content;
using Xunit;

namespace Excise.Core.Tests.Content;

/// <summary>The short names of inline images (ISO 32000-2 Tables 91 and 92). "I" means two things.</summary>
public class InlineImageNamesTests
{
    [Fact]
    public void AShortName_HasItsFullOne_ForWhatItNames()
    {
        InlineImageNames.FullKey("I").Should().Be("Interpolate");
        InlineImageNames.FullColorSpace("I").Should().Be("Indexed");
        InlineImageNames.FullFilter("Fl").Should().Be("FlateDecode");
        InlineImageNames.ShortKey("Interpolate").Should().Be("I");
    }

    [Fact]
    public void OtherNames_StayAsTheyAre()
    {
        InlineImageNames.FullKey("Width").Should().Be("Width");
        InlineImageNames.FullColorSpace("CS0").Should().Be("CS0");
        InlineImageNames.ShortKey("Intent").Should().BeNull();
    }

    [Theory]
    [InlineData("W", true)]
    [InlineData("Width", true)]
    [InlineData("Intent", true)]
    [InlineData("SMask", false)]
    public void OnlyTheKeysOfTheStandard_AreKeys(string name, bool isKey) => InlineImageNames.IsKey(name).Should().Be(isKey);
}
