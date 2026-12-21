using System.Linq;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using System.Windows.Input;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using AwesomeAssertions;
using Excise.App.Controls;
using Excise.App.Tests.Utilities;
using ReactiveUI;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// #1988: the owner's rule for the toolbar is that nothing moves into "More"
/// while there is room for it, and that what no longer fits moves there, lowest
/// priority first, instead of disappearing. <see cref="PriorityToolbarLayoutTests"/>
/// pins the arithmetic; this pins the panel and the button inside Avalonia's
/// layout with fixed-size items, and the trailing (right-aligned) group.
///
/// <para>Row: <c>[a p10] [b p20] | [c p30] [d p40] … [e p50 trailing] [More trailing]</c>,
/// every item 30 px, the separator 1 px, spacing 4. Whole row: 151 + 3 + 4 = 158
/// minus nothing (More is out of it until something hides).</para>
/// </summary>
[Collection("AvaloniaTests")]
public class ToolbarOverflowButtonTests
{
    private sealed record Fixture(Window Window, PriorityToolbarPanel Panel, Button[] Items, ToolbarOverflowButton More);

    private static Fixture Create(double width)
    {
        var items = new[] { 10, 20, 30, 40, 50 }.Select(p => Item(p, toggle: p == 20)).ToArray();
        var separator = new Border { Width = 1, Height = 16 };
        PriorityToolbarPanel.SetIsSeparator(separator, true);
        PriorityToolbarPanel.SetIsTrailing(items[4], true);

        var more = new ToolbarOverflowButton { Width = 30, Height = 20, Padding = default };
        PriorityToolbarPanel.SetIsTrailing(more, true);

        var panel = new PriorityToolbarPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Top };
        panel.Children.AddRange([items[0], items[1], separator, items[2], items[3], items[4], more]);

        var window = new Window { Width = width, Height = 100, Content = panel };
        window.Show();
        Settle(window);
        return new Fixture(window, panel, items, more);
    }

    // #2454: a toolbar toggle is a ToolbarToggleButton; its IsChecked, not a style class,
    // is the state the overflow menu copies.
    private static Button Item(int priority, bool toggle)
    {
        var item = toggle ? new ToolbarToggleButton { IsChecked = true } : new Button();
        item.Width = 30;
        item.Height = 20;
        item.Padding = default;
        item.Command = ReactiveCommand.Create(() => { });
        item.CommandParameter = $"p{priority}";
        AutomationProperties.SetName(item, $"Item {priority}");
        PriorityToolbarPanel.SetPriority(item, priority);
        return item;
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    [FixedAvaloniaFact]
    public void WhileEverythingFits_MoreIsAbsent_AndTheTrailingGroupEndsAtTheRightEdge()
    {
        var f = Create(400);
        try
        {
            f.Items.Should().OnlyContain(item => item.IsVisible);
            f.More.IsVisible.Should().BeFalse("nothing is hidden, so More would offer nothing");
            f.Panel.OverflowedChildren.Should().BeEmpty();

            f.Panel.Bounds.Width.Should().Be(400, "a row with a trailing group takes the whole width");
            f.Items[4].Bounds.Right.Should().Be(400, "the trailing item is flush right");
            f.Items[3].Bounds.Right.Should().BeLessThan(f.Items[4].Bounds.Left, "the groups do not meet");
        }
        finally
        {
            f.Window.Close();
        }
    }

    [FixedAvaloniaFact]
    public void WhenTheRowIsTooNarrow_TheLowestPriorityItemsMoveIntoMore_InToolbarOrder()
    {
        // Whole row 30*5 + 1 + 5*4 = 171. At 150: hiding a (34) leaves 137 plus
        // More (34) = 171, too wide; hiding a and b leaves c, d, e + More:
        // 4*30 + 3*4 = 132.
        var f = Create(150);
        try
        {
            f.More.IsVisible.Should().BeTrue();
            f.Panel.OverflowedChildren.Should().Equal(f.Items[0], f.Items[1]);
            f.Items[0].IsVisible.Should().BeFalse();
            f.Items[1].IsVisible.Should().BeFalse();
            f.More.Bounds.Right.Should().Be(150, "More sits at the far right");
            f.Items[4].Bounds.Right.Should().BeLessThanOrEqualTo(f.More.Bounds.Left);

            var entries = f.More.BuildMenuItems().OfType<MenuItem>().ToList();
            entries.Select(e => e.Header).Should().Equal("Item 10", "Item 20");
            entries.Select(e => e.Command).Should().Equal(f.Items[0].Command, f.Items[1].Command);
            entries.Select(e => e.CommandParameter).Should().Equal("p10", "p20");
            entries[0].ToggleType.Should().Be(MenuItemToggleType.None);
            entries[1].ToggleType.Should().Be(MenuItemToggleType.CheckBox, "a toggle keeps its state in the menu");
            entries[1].IsChecked.Should().BeTrue();
        }
        finally
        {
            f.Window.Close();
        }
    }

    [FixedAvaloniaFact]
    public void ADisabledHiddenItem_IsOfferedDisabled()
    {
        var f = Create(150);
        try
        {
            f.Items[0].IsEnabled = false;
            Settle(f.Window);

            var entry = f.More.BuildMenuItems().OfType<MenuItem>().First();
            entry.IsEnabled.Should().BeFalse();
        }
        finally
        {
            f.Window.Close();
        }
    }

    [FixedAvaloniaFact]
    public void ClickingMore_OpensAMenuOfTheHiddenItems_AndRunningOneRunsItsCommand()
    {
        var f = Create(150);
        try
        {
            var ran = 0;
            ICommand command = ReactiveCommand.Create(() => { ran++; });
            f.Items[0].Command = command;
            f.Items[0].CommandParameter = null;
            Settle(f.Window);

            // A real pointer click on More, through the headless input path.
            var centre = f.More.TranslatePoint(new Point(f.More.Bounds.Width / 2, f.More.Bounds.Height / 2), f.Window)!.Value;
            f.Window.MouseDown(centre, MouseButton.Left);
            f.Window.MouseUp(centre, MouseButton.Left);
            Settle(f.Window);

            f.More.LastFlyout.Should().NotBeNull();
            var entry = f.More.LastFlyout!.Items.OfType<MenuItem>().First();
            entry.Command!.Execute(entry.CommandParameter);
            ran.Should().Be(1);
            f.More.LastFlyout.Hide();
        }
        finally
        {
            f.Window.Close();
        }
    }

    [FixedAvaloniaFact]
    public void Rewidening_EmptiesMore_AndHidesItAgain()
    {
        var f = Create(150);
        try
        {
            f.Window.Width = 400;
            Settle(f.Window);

            f.More.IsVisible.Should().BeFalse();
            f.Panel.OverflowedChildren.Should().BeEmpty();
            f.Items.Should().OnlyContain(item => item.IsVisible);
        }
        finally
        {
            f.Window.Close();
        }
    }
}
