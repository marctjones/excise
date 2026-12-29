using Avalonia.Input;
using Excise.Core.Automation;

namespace Excise.App.Services.Input;

// One platform adaptation for native menus, help and shortcut dialogs (#1977).
internal static class CommandShortcutPolicy
{
    internal static string? GetChord(PdfCommandMetadata command, bool mac)
    {
        if (!mac) return command.Shortcut;
        return MacShortcut.For(command.Id) is { } own ? own.Chord
            : command.Shortcut?.Replace("Ctrl", "Cmd", System.StringComparison.Ordinal);
    }

    internal static string? GetDisplayText(PdfCommandMetadata command, bool mac) =>
        GetChord(command, mac) is { } chord
            ? ShortcutNotation.Format(chord.Replace("Cmd+", "Primary+", System.StringComparison.Ordinal), mac)
            : null;

    /// <summary>
    /// The platform's chord as a <see cref="KeyGesture"/>, for the shortcut a menu item shows:
    /// the macOS menu bar, and in-window menus that name their command (#2403).
    /// </summary>
    internal static KeyGesture? GetGesture(PdfCommandMetadata command, bool mac)
    {
        var shortcut = GetChord(command, mac);
        // A bare digit parses as its numeric Key value ("0" is Key.None): name the key, D0.
        if (shortcut is [.., '+', >= '0' and <= '9'])
            shortcut = shortcut.Insert(shortcut.Length - 1, "D");
        // Brackets and the slash parse only by their key names.
        if (shortcut is [.., '+', '/'])
            shortcut = shortcut[..^1] + nameof(Key.OemQuestion);
        if (shortcut is [.., '+', '['])
            shortcut = shortcut[..^1] + nameof(Key.OemOpenBrackets);
        else if (shortcut is [.., '+', ']'])
            shortcut = shortcut[..^1] + nameof(Key.OemCloseBrackets);
        return shortcut is null ? null : KeyGesture.Parse(shortcut);
    }
}
