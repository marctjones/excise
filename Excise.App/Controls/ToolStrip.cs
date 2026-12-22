using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace Excise.App.Controls;

/// <summary>
/// A row of buttons that is one Tab stop (#2465): Tab enters it at its first usable button and leaves
/// it with the next press, and Left and Right move between the buttons inside, as Windows, GNOME and
/// WAI-ARIA toolbars do.
/// </summary>
internal static class ToolStrip
{
    public static readonly AttachedProperty<bool> IsOneTabStopProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("IsOneTabStop", typeof(ToolStrip));

    static ToolStrip()
    {
        IsOneTabStopProperty.Changed.AddClassHandler<Control>((strip, change) =>
        {
            strip.RemoveHandler(InputElement.KeyDownEvent, OnKeyDown);
            if (change.GetNewValue<bool>())
            {
                KeyboardNavigation.SetTabNavigation(strip, KeyboardNavigationMode.Once);
                strip.AddHandler(InputElement.KeyDownEvent, OnKeyDown);
            }
            else
            {
                strip.ClearValue(KeyboardNavigation.TabNavigationProperty);
            }
        });
    }

    public static bool GetIsOneTabStop(Control element) => element.GetValue(IsOneTabStopProperty);
    public static void SetIsOneTabStop(Control element, bool value) => element.SetValue(IsOneTabStopProperty, value);

    /// <summary>The controls in <paramref name="root"/> the keyboard can reach now, in order; not those inside another one.</summary>
    internal static IEnumerable<Control> Reachable(Visual root)
    {
        foreach (var child in root.GetVisualChildren())
        {
            if (child is not Control { IsVisible: true, IsEnabled: true } control)
                continue;
            if (control.Focusable && KeyboardNavigation.GetIsTabStop(control))
            {
                yield return control;
                continue;
            }
            foreach (var inner in Reachable(control))
                yield return inner;
        }
    }

    private static void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Left or Key.Right)
            || sender is not Control strip)
            return;

        var items = new List<Control>(Reachable(strip));
        // Not found: the key came from a menu or flyout that one of the buttons opened.
        var at = items.FindIndex(item => item.IsKeyboardFocusWithin);
        if (at < 0)
            return;

        var next = at + (e.Key == Key.Right ? 1 : -1);
        if (next >= 0 && next < items.Count)
            items[next].Focus(NavigationMethod.Directional);
        e.Handled = true;
    }
}
