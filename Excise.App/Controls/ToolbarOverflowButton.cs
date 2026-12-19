using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Excise.App.Automation;

namespace Excise.App.Controls;

/// <summary>
/// The "More" (…) button of a <see cref="PriorityToolbarPanel"/> (#1988). The
/// panel shows it only while the row is too narrow for every item, and it offers
/// exactly the items the panel hid, in toolbar order, so a narrow window moves
/// commands here one priority group at a time instead of dropping them.
///
/// <para>The menu is built from the hidden controls themselves each time it
/// opens: same command, same parameter, same command id (so the same accessible
/// name and the same automation path), a check mark for a toggle that is on, and
/// the button's enabled state. A button that only opens a flyout of commands
/// (the annotation row's Stamp) becomes a submenu of those commands. Nothing is
/// copied ahead of time, so the menu cannot go stale.</para>
///
/// <para>Every one of these commands is also in the menu bar; that contract is
/// the host's, pinned by <c>ToolbarWidthTests</c>. This button exists because the
/// owner asked for the commands to stay on the toolbar until they do not fit.</para>
/// </summary>
internal sealed class ToolbarOverflowButton : Button
{
    internal const string AccessibleName = "More Toolbar Commands";

    public ToolbarOverflowButton()
    {
        Content = "…";
        AutomationProperties.SetName(this, AccessibleName);
        AutomationProperties.SetHelpText(this, "Commands that do not fit on the toolbar at this window width");
        ToolTip.SetTip(this, "More");
    }

    protected override Type StyleKeyOverride => typeof(Button);

    /// <summary>The menu the most recent click opened; for tests and diagnostics.</summary>
    internal MenuFlyout? LastFlyout { get; private set; }

    protected override void OnClick()
    {
        base.OnClick();

        var flyout = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        foreach (var item in BuildMenuItems())
            flyout.Items.Add(item);
        LastFlyout = flyout;
        flyout.ShowAt(this);
    }

    /// <summary>What the menu offers right now: one entry per hidden toolbar item.</summary>
    internal IReadOnlyList<Control> BuildMenuItems() =>
        Parent is PriorityToolbarPanel panel ? BuildMenuItems(panel) : Array.Empty<Control>();

    internal static IReadOnlyList<Control> BuildMenuItems(PriorityToolbarPanel panel)
    {
        var items = new List<Control>();
        var hidden = panel.OverflowedChildren.ToHashSet();
        var separatorPending = false;
        foreach (var child in panel.Children)
        {
            if (PriorityToolbarPanel.GetIsSeparator(child))
            {
                separatorPending = items.Count > 0;
                continue;
            }

            if (!hidden.Contains(child) || ToMenuItem(child) is not { } entry)
                continue;

            if (separatorPending)
                items.Add(new Separator());
            separatorPending = false;
            items.Add(entry);
        }

        return items;
    }

    private static MenuItem? ToMenuItem(Control child)
    {
        if (child is not Button button)
            return null;

        var header = Label(button);
        if (button.Command is { } command)
        {
            var item = new MenuItem
            {
                Header = header,
                Command = command,
                CommandParameter = button.CommandParameter,
                IsEnabled = button.IsEnabled,
                Icon = Icon(button),
            };
            CopyCommandId(button, item);
            if (button.Classes.Contains("toggle"))
            {
                item.ToggleType = MenuItemToggleType.CheckBox;
                item.IsChecked = button.Classes.Contains("active");
            }

            return item;
        }

        // A button whose only job is to open a flyout of commands.
        if (button.Flyout is Flyout { Content: Control content })
        {
            var submenu = new MenuItem { Header = header, IsEnabled = button.IsEnabled, Icon = Icon(button) };
            foreach (var inner in content.GetLogicalDescendants().OfType<Button>().Where(b => b.Command != null))
            {
                var innerItem = new MenuItem
                {
                    Header = inner.Content as string ?? Label(inner),
                    Command = inner.Command,
                    CommandParameter = inner.CommandParameter,
                };
                CopyCommandId(inner, innerItem);
                submenu.Items.Add(innerItem);
            }

            return submenu.Items.Count > 0 ? submenu : null;
        }

        return null;
    }

    private static string Label(Control control) =>
        AutomationProperties.GetName(control) is { Length: > 0 } name ? name
        : ToolTip.GetTip(control) as string ?? control.Name ?? control.GetType().Name;

    private static void CopyCommandId(Control from, MenuItem to)
    {
        if (CommandAccessibility.GetCommandId(from) is { Length: > 0 } id)
            CommandAccessibility.SetCommandId(to, id);
    }

    private static PathIcon? Icon(Control button) =>
        button.GetLogicalDescendants().OfType<PathIcon>().FirstOrDefault() is { } icon
            ? new PathIcon { Data = icon.Data, Width = 16, Height = 16 }
            : null;
}
