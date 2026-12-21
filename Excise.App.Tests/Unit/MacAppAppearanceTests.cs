using AwesomeAssertions;
using Excise.App.Models;
using Excise.App.Services;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>#2483: the appearance Excise hands to AppKit for the system panels.</summary>
public class MacAppAppearanceTests
{
    [Fact]
    public void EachMode_MapsToTheAppKitAppearance_AndMatchSystemClearsIt()
    {
        MacAppAppearance.AppearanceNameFor(AppearanceMode.Light).Should().Be("NSAppearanceNameAqua");
        MacAppAppearance.AppearanceNameFor(AppearanceMode.Dark).Should().Be("NSAppearanceNameDarkAqua");
        MacAppAppearance.AppearanceNameFor(AppearanceMode.System).Should().BeNull();
    }

}
