using System.Collections.Generic;

namespace Excise.App.Models;

/// <summary>One row of the Keyboard Shortcuts table (#2495): what it does, then the keys.</summary>
internal sealed record KeyboardShortcutRow(string Action, string Keys);

/// <summary>A titled group of the Keyboard Shortcuts table, with an optional note under it.</summary>
internal sealed record KeyboardShortcutGroup(string Title, IReadOnlyList<KeyboardShortcutRow> Rows, string? Note = null);

/// <summary>The Keyboard Shortcuts table, group by group, in the notation of the platform it runs on.</summary>
internal sealed record KeyboardShortcutSheet(IReadOnlyList<KeyboardShortcutGroup> Groups);
