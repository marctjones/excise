using System;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using AwesomeAssertions;
using Excise.App.Controls;
using Excise.App.Tests.Utilities;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>#2555: a tooltip hides once it is no longer wanted, not only when the pointer next moves.</summary>
[Collection("AvaloniaTests")]
public sealed class ToolTipDismissalTests
{
    private static async Task<(Window Window, Button Owner)> ShowTipAsync()
    {
        ToolTipDismissal.Install();
        var owner = new Button { Content = "Place Sticky Note", Width = 120, Height = 40 };
        ToolTip.SetTip(owner, "Place Sticky Note");
        ToolTip.SetShowDelay(owner, 0);
        var window = new Window { Width = 300, Height = 200, Content = owner };
        window.Show();
        window.Activate();
        await UiWait.WindowReadyAsync(window);
        window.MouseMove(owner.TranslatePoint(new Point(60, 20), window)!.Value);
        (await UiWait.UntilAsync(() => ToolTip.GetIsOpen(owner), window)).Should().BeTrue("fixture sanity: hovering shows the tooltip");
        return (window, owner);
    }

    [FixedAvaloniaFact]
    public async Task SwitchingToAnotherWindow_HidesIt()
    {
        var (window, owner) = await ShowTipAsync();
        try
        {
            // The headless platform never deactivates a window, so say what the real one says.
            var impl = typeof(TopLevel)
                .GetProperty("PlatformImpl", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
                .GetValue(window)!;
            ((Action)impl.GetType().GetProperty("Deactivated")!.GetValue(impl)!).Invoke();

            window.IsActive.Should().BeFalse("fixture sanity");
            ToolTip.GetIsOpen(owner).Should().BeFalse();
        }
        finally
        {
            window.Close();
        }
    }

    [FixedAvaloniaFact]
    public async Task AKeyPress_HidesIt()
    {
        var (window, owner) = await ShowTipAsync();
        try
        {
            window.KeyPressQwerty(PhysicalKey.A, RawInputModifiers.None);
            ToolTip.GetIsOpen(owner).Should().BeFalse();
        }
        finally
        {
            window.Close();
        }
    }
}
