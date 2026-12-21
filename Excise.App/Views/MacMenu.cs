using Avalonia;
using Avalonia.Controls;

namespace Excise.App.Views;

/// <summary>
/// #2473: how an item of the one menu definition (<c>MainMenuBar</c> in MainWindow.axaml)
/// appears in the macOS menu bar, which <see cref="MacNativeMenuBuilder"/> generates from it.
/// Only what the Apple HIG names or places differently is said here; everything else
/// (title, command, enabled and checked state) is the XAML item's own.
/// </summary>
internal static class MacMenu
{
    /// <summary>Left out of the macOS menu bar: the application menu or AppKit provides it (Quit, Settings, About).</summary>
    public static readonly AttachedProperty<bool> OmitProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("Omit", typeof(MacMenu));

    /// <summary>The title on macOS, where the HIG names the item differently ("Open Recent").</summary>
    public static readonly AttachedProperty<string?> HeaderProperty =
        AvaloniaProperty.RegisterAttached<Control, string?>("Header", typeof(MacMenu));

    /// <summary>
    /// On macOS, consecutive items with the same value are grouped into a submenu of that
    /// title (Edit &gt; Find); elsewhere they stay where they are.
    /// </summary>
    public static readonly AttachedProperty<string?> SubmenuProperty =
        AvaloniaProperty.RegisterAttached<Control, string?>("Submenu", typeof(MacMenu));

    /// <summary>On macOS, the item moves to just after the sibling with this command id.</summary>
    public static readonly AttachedProperty<string?> PlaceAfterProperty =
        AvaloniaProperty.RegisterAttached<Control, string?>("PlaceAfter", typeof(MacMenu));

    /// <summary>
    /// The macOS Window menu stands here instead: it carries the Control-Tab key equivalents
    /// and AppKit's window-tab actions, which only the native menu can receive (#1598).
    /// </summary>
    public static readonly AttachedProperty<bool> IsWindowMenuProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("IsWindowMenu", typeof(MacMenu));

    public static bool GetOmit(Control control) => control.GetValue(OmitProperty);

    public static void SetOmit(Control control, bool value) => control.SetValue(OmitProperty, value);

    public static string? GetHeader(Control control) => control.GetValue(HeaderProperty);

    public static void SetHeader(Control control, string? value) => control.SetValue(HeaderProperty, value);

    public static string? GetSubmenu(Control control) => control.GetValue(SubmenuProperty);

    public static void SetSubmenu(Control control, string? value) => control.SetValue(SubmenuProperty, value);

    public static string? GetPlaceAfter(Control control) => control.GetValue(PlaceAfterProperty);

    public static void SetPlaceAfter(Control control, string? value) => control.SetValue(PlaceAfterProperty, value);

    public static bool GetIsWindowMenu(Control control) => control.GetValue(IsWindowMenuProperty);

    public static void SetIsWindowMenu(Control control, bool value) => control.SetValue(IsWindowMenuProperty, value);
}
