using Avalonia.Input;
using Excise.Core.Automation;
using static Avalonia.Input.KeyModifiers;

namespace Excise.App.Services.Input;

/// <summary>
/// One command whose key on a Mac is not the usual one with ⌘ for Ctrl. <see cref="WindowShortcutResolver"/> matches
/// the key, and <see cref="CommandShortcutPolicy"/> shows it in menus and help.
/// </summary>
/// <param name="Command">One of <see cref="PdfCommandIds"/>; null for a key that only does nothing on a Mac.</param>
/// <param name="Required">Modifiers that must be down. Others may be too, but for <paramref name="Forbidden"/>.</param>
/// <param name="Action">What the window does; none when it leaves the key alone.</param>
/// <param name="CtrlToo">Ctrl in place of ⌘ does the same, where no text is typed.</param>
/// <param name="NotTextInput">Text boxes keep the key for themselves.</param>
internal sealed record MacShortcut(string? Command, Key Key, KeyModifiers Required, KeyModifiers Forbidden, WindowShortcut Action,
    bool CtrlToo = false, bool NotTextInput = false)
{
    /// <summary>In this order: the first row that matches counts.</summary>
    private static readonly MacShortcut[] All =
    [
        // #2316: every Mac app's key for it, before ⌘F claims it.
        new(PdfCommandIds.ToggleFullScreen, Key.F, Control | Meta, Shift | Alt, WindowShortcut.ToggleFullScreen),
        // #2315: ⌘G is Find Next, so Go to Page is ⌥⌘G, as in Preview.
        new(PdfCommandIds.GoToPage, Key.G, Meta | Alt, 0, WindowShortcut.FocusPageBox),
        new(PdfCommandIds.SearchPrevious, Key.G, Meta | Shift, 0, WindowShortcut.FindPrevious),
        new(PdfCommandIds.SearchNext, Key.G, Meta, 0, WindowShortcut.FindNext),
        new(PdfCommandIds.Redo, Key.Z, Meta | Shift, 0, WindowShortcut.Redo, NotTextInput: true),
        // #2314: Preview's keys.
        new(PdfCommandIds.GoBack, Key.OemOpenBrackets, Meta, Shift | Alt, WindowShortcut.GoBack, NotTextInput: true),
        new(PdfCommandIds.GoForward, Key.OemCloseBrackets, Meta, Shift | Alt, WindowShortcut.GoForward, NotTextInput: true),
        // #2458: Preview's zoom keys, ⌘0 Actual Size and ⌘9 Zoom to Fit, plus ⌘1 Fit Width. Elsewhere 0, 1 and 2 are
        // Acrobat Reader's, so ⌘2 has to be taken out here.
        new(PdfCommandIds.ZoomActualSize, Key.D0, Meta, 0, WindowShortcut.ZoomActualSize, CtrlToo: true),
        new(PdfCommandIds.ZoomFitWidth, Key.D1, Meta, 0, WindowShortcut.ZoomFitWidth, CtrlToo: true),
        new(PdfCommandIds.ZoomFitPage, Key.D9, Meta, 0, WindowShortcut.ZoomFitPage, CtrlToo: true),
        new(null, Key.D2, Meta, 0, WindowShortcut.None, CtrlToo: true),
        // #2456: ⌘Q is the application menu's, which AppKit handles itself.
        new(PdfCommandIds.Exit, Key.Q, 0, 0, WindowShortcut.None),
    ];

    public static MacShortcut? For(Key key, KeyModifiers modifiers)
    {
        foreach (var row in All)
        {
            if (row.Key == key && (modifiers & row.Forbidden) == 0
                && (modifiers.HasFlag(row.Required) || (row.CtrlToo && modifiers.HasFlag((row.Required & ~Meta) | Control))))
                return row;
        }
        return null;
    }

    public static MacShortcut? For(string command)
    {
        foreach (var row in All)
        {
            if (row.Command == command)
                return row;
        }
        return null;
    }

    /// <summary>The keys as <see cref="PdfCommandMetadata.Shortcut"/> writes them; null when the window has none.</summary>
    public string? Chord => Action == WindowShortcut.None ? null
        : (Required.HasFlag(Control) ? "Ctrl+" : "") + (Required.HasFlag(Meta) ? "Cmd+" : "")
            + (Required.HasFlag(Alt) ? "Alt+" : "") + (Required.HasFlag(Shift) ? "Shift+" : "") + Key switch
            {
                Key.OemOpenBrackets => "[",
                Key.OemCloseBrackets => "]",
                >= Key.D0 and <= Key.D9 => ((int)(Key - Key.D0)).ToString(System.Globalization.CultureInfo.InvariantCulture),
                _ => Key.ToString(),
            };
}
