using AwesomeAssertions;
using Avalonia;
using Excise.App.Views;
using Xunit;
using static Excise.App.Views.WindowSettingsGeometry;

namespace Excise.App.Tests.Unit;

/// <summary>#2471: the saved window rectangle is fitted to the screens connected now.</summary>
public class WindowRestoreGeometryTests
{
    // A 1920x1080 laptop panel (taskbar takes 40 px) with a 2560x1440 monitor to its right.
    private static readonly ScreenArea Laptop = new(new PixelRect(0, 0, 1920, 1040), 1.0, IsPrimary: true);
    private static readonly ScreenArea Monitor = new(new PixelRect(1920, 0, 2560, 1400), 1.0, IsPrimary: false);

    [Fact]
    public void AWindowOnAConnectedScreen_OpensWhereItWas()
    {
        var restored = Fit(2400, 200, 1200, 800, [Laptop, Monitor]);
        restored.Should().Be(new RestoredGeometry(new PixelPoint(2400, 200), 1200, 800));
    }

    [Fact]
    public void AWindowLeftOnAnUnpluggedMonitor_OpensCentredOnThePrimaryScreen()
    {
        var restored = Fit(2400, 200, 1200, 800, [Laptop]);
        restored.Should().Be(new RestoredGeometry(new PixelPoint((1920 - 1200) / 2, (1040 - 800) / 2), 1200, 800));
    }

    [Fact]
    public void AWindowTooBigForTheScreenItLandsOn_IsShrunkToItsWorkingArea()
    {
        var restored = Fit(2400, 200, 2400, 1400, [Laptop]);
        restored.Width.Should().Be(1920);
        restored.Height.Should().Be(1040);
        restored.Position.Should().Be(new PixelPoint(0, 0));
    }

    [Fact]
    public void ATitleBarAboveTheTopOfEveryScreen_CountsAsOffScreen()
    {
        var restored = Fit(100, -500, 1200, 800, [Laptop]);
        restored.Position.Should().Be(new PixelPoint(360, 120), "the title bar could not be grabbed to move the window back");
    }

    [Fact]
    public void AWindowMostlyPastTheLeftEdge_StaysIfEnoughOfItsTitleBarShows()
    {
        Fit(-1000, 100, 1200, 800, [Laptop]).Position.Should().Be(new PixelPoint(-1000, 100));
        Fit(-1150, 100, 1200, 800, [Laptop]).Position.Should().Be(new PixelPoint(360, 120),
            "50 px of title bar is too little to grab");
    }

    [Fact]
    public void ScalingIsApplied_SizesAreDipsAndPositionsArePixels()
    {
        var hiDpi = new ScreenArea(new PixelRect(0, 0, 2880, 1800), 2.0, IsPrimary: true);
        var restored = Fit(5000, 5000, 1600, 1000, [hiDpi]);
        restored.Width.Should().Be(1440);
        restored.Height.Should().Be(900);
        restored.Position.Should().Be(new PixelPoint(0, 0));
    }

    [Fact]
    public void WithNoScreenInformation_ThePositionIsKept() =>
        Fit(300, 400, 1200, 800, []).Should().Be(new RestoredGeometry(new PixelPoint(300, 400), 1200, 800));

    [Fact]
    public void WithNoPrimaryScreen_TheFirstScreenIsHome() =>
        Fit(9000, 9000, 800, 600, [Monitor with { IsPrimary = false }]).Position
            .Should().Be(new PixelPoint(1920 + (2560 - 800) / 2, (1400 - 600) / 2));
}
