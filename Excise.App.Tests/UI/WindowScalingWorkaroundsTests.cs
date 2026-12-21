using AwesomeAssertions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Excise.App.Services;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// #2402: the two Windows scaling workarounds. The headless platform has one
/// scaling and no real maximize, so the platform's part is played by setting
/// the sizes it would report; the decisions are tested directly.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class WindowScalingWorkaroundsTests
{
    [FixedAvaloniaFact]
    public void Restore_ThatLeavesTheWindowAtItsMaximizedSize_GetsTheNormalSizeBack()
    {
        var window = new Window { Width = 800, Height = 600 };
        WindowScalingWorkarounds.KeepRestoreSize(window);
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();

            // Windows reports the maximized size before the state.
            window.Width = 1920;
            window.Height = 1040;
            window.WindowState = WindowState.Maximized;
            Dispatcher.UIThread.RunJobs();

            // Avalonia#21544: the restore keeps the maximized size.
            window.WindowState = WindowState.Normal;
            Dispatcher.UIThread.RunJobs();

            window.Width.Should().Be(800);
            window.Height.Should().Be(600);
        }
        finally
        {
            window.Close();
        }
    }

    [FixedAvaloniaFact]
    public void Restore_ThatWorks_IsLeftAlone_AndAUserResizeBecomesTheNewNormalSize()
    {
        var window = new Window { Width = 800, Height = 600 };
        WindowScalingWorkarounds.KeepRestoreSize(window);
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            window.Width = 700;
            window.Height = 500;
            Dispatcher.UIThread.RunJobs();

            window.Width = 1920;
            window.Height = 1040;
            window.WindowState = WindowState.Maximized;
            Dispatcher.UIThread.RunJobs();

            window.Width = 700;
            window.Height = 500;
            window.WindowState = WindowState.Normal;
            Dispatcher.UIThread.RunJobs();
            window.Width.Should().Be(700);
            window.Height.Should().Be(500);

            // A second failed restore goes back to the user's size, not the first one.
            window.Width = 1920;
            window.Height = 1040;
            window.WindowState = WindowState.Maximized;
            Dispatcher.UIThread.RunJobs();
            window.WindowState = WindowState.Normal;
            Dispatcher.UIThread.RunJobs();
            window.Width.Should().Be(700);
            window.Height.Should().Be(500);
        }
        finally
        {
            window.Close();
        }
    }

    [Theory]
    [InlineData(1920, 1040, 1920, 1040, 800, 600, true)]   // stuck at the maximized size
    [InlineData(1920, 1040, 800, 600, 800, 600, false)]    // restored
    [InlineData(1920, 1040, 1920.4, 1039.6, 800, 600, true)] // rounding at 175 %
    [InlineData(1920, 1040, 1920, 1040, 1920, 1040, false)] // normal size was the screen size
    public void RestoreFailed_OnlyWhenTheSizeStayedMaximizedAndNormalIsSmaller(
        double maxW, double maxH, double nowW, double nowH, double normalW, double normalH, bool failed)
    {
        WindowScalingWorkarounds.RestoreFailed(
                new Size(maxW, maxH), new Size(nowW, nowH), new Size(normalW, normalH))
            .Should().Be(failed);
    }

    [Fact]
    public void RestoreFailed_NeedsAKnownMaximizedAndNormalSize()
    {
        WindowScalingWorkarounds.RestoreFailed(
            new Size(double.NaN, double.NaN), new Size(1920, 1040), new Size(800, 600)).Should().BeFalse();
        WindowScalingWorkarounds.RestoreFailed(
            new Size(1920, 1040), new Size(1920, 1040), new Size(double.NaN, double.NaN)).Should().BeFalse();
    }

    [Theory]
    [InlineData(1.0, 1.0, false)]
    [InlineData(1.75, 1.75, false)]
    [InlineData(1.5, 1.0, true)]
    [InlineData(2.0, 1.0, true)]
    public void AnOwnedWindowIsCorrected_OnlyOnAMonitorWithAnotherScaling(double window, double owner, bool differs) =>
        WindowScalingWorkarounds.ScalingDiffers(window, owner).Should().Be(differs);

    [FixedAvaloniaFact]
    public void AnOwnedWindowOnTheOwnersScaling_KeepsWhateverSizeItHas()
    {
        var owner = new Window { Width = 1000, Height = 800 };
        owner.Show();
        var dialog = new Window { Width = 300, SizeToContent = SizeToContent.Height };
        try
        {
            _ = dialog.ShowOwnedDialog(owner);
            Dispatcher.UIThread.RunJobs();

            dialog.Width.Should().Be(300);
            dialog.SizeToContent.Should().Be(SizeToContent.Height);
        }
        finally
        {
            dialog.Close();
            owner.Close();
        }
    }
}
