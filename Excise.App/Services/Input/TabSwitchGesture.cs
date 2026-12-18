using Avalonia.Input;

namespace Excise.App.Services.Input;

/// <summary>
/// Which document-tab switch a key press asks for (#1554): Ctrl+Tab / Ctrl+Shift+Tab and
/// Ctrl+PageDown / Ctrl+PageUp everywhere, and on macOS also Cmd+Shift+] / Cmd+Shift+[.
/// Matching only; the window decides whether there are tabs to switch and consumes the key.
/// </summary>
internal static class TabSwitchGesture
{
    /// <summary>+1 for the next tab, -1 for the previous one, 0 when the key is no tab switch.</summary>
    public static int Step(Key key, KeyModifiers modifiers, bool isMacOS)
    {
        var control = modifiers.HasFlag(KeyModifiers.Control);
        var shift = modifiers.HasFlag(KeyModifiers.Shift);
        var meta = modifiers.HasFlag(KeyModifiers.Meta);

        if (control && key == Key.Tab)
            return shift ? -1 : +1;
        if (control && key == Key.PageDown)
            return +1;
        if (control && key == Key.PageUp)
            return -1;
        if (isMacOS && meta && shift && key == Key.OemCloseBrackets)
            return +1;
        if (isMacOS && meta && shift && key == Key.OemOpenBrackets)
            return -1;
        return 0;
    }
}
