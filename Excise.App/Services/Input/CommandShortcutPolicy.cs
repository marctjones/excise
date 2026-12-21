using Excise.Core.Automation;

namespace Excise.App.Services.Input;

// One platform adaptation for native menus, help and shortcut dialogs (#1977).
internal static class CommandShortcutPolicy
{
    internal static string? GetChord(PdfCommandMetadata command, bool mac)
    {
        if (!mac) return command.Shortcut;
        return command.Id switch
        {
            PdfCommandIds.Redo => "Cmd+Shift+Z",
            PdfCommandIds.SearchNext => "Cmd+G",
            PdfCommandIds.SearchPrevious => "Cmd+Shift+G",
            // #2315, #2314: Cmd+G is Find Next; these are Preview's chords.
            PdfCommandIds.GoToPage => "Cmd+Alt+G",
            PdfCommandIds.GoBack => "Cmd+[",
            PdfCommandIds.GoForward => "Cmd+]",
            // #2458: Preview's zoom keys (Actual Size ⌘0, Zoom to Fit ⌘9); Windows and Linux
            // use Acrobat Reader's Ctrl+0 / Ctrl+1 / Ctrl+2.
            PdfCommandIds.ZoomActualSize => "Cmd+0",
            PdfCommandIds.ZoomFitWidth => "Cmd+1",
            PdfCommandIds.ZoomFitPage => "Cmd+9",
            // #2456: Quit (⌘Q) is the application menu's, which AppKit owns.
            PdfCommandIds.Exit => null,
            _ => command.Shortcut?.Replace("Ctrl", "Cmd", System.StringComparison.Ordinal)
        };
    }

    internal static string? GetDisplayText(PdfCommandMetadata command, bool mac) =>
        GetChord(command, mac) is { } chord
            ? ShortcutNotation.Format(chord.Replace("Cmd+", "Primary+", System.StringComparison.Ordinal), mac)
            : null;
}
