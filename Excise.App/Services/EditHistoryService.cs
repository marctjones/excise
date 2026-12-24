using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Excise.App.Services;

/// <summary>
/// A single reversible in-session edit. The forward mutation has ALREADY been
/// applied at the call site when the entry is recorded; <see cref="UndoAsync"/>
/// reverts it and <see cref="RedoAsync"/> re-applies it.
/// </summary>
internal sealed class EditHistoryEntry
{
    private readonly Func<Task> _undo;
    private readonly Func<Task> _redo;

    public EditHistoryEntry(string description, Func<Task> undo, Func<Task> redo)
    {
        Description = description ?? throw new ArgumentNullException(nameof(description));
        _undo = undo ?? throw new ArgumentNullException(nameof(undo));
        _redo = redo ?? throw new ArgumentNullException(nameof(redo));
    }

    public string Description { get; }

    internal Task UndoAsync() => _undo();
    internal Task RedoAsync() => _redo();
}

/// <summary>
/// App-level, in-session undo/redo history (#782). Command pattern: each
/// reversible mutation (type-over edits, annotation authoring, page
/// reorder/rotate/delete) records an entry carrying closures that revert and
/// re-apply it. The stack is deliberately bounded to the REVERSIBLE, pre-commit
/// editing state — content already flattened/baked into the PDF content stream
/// on save is irreversible by design and is never pushed here, which is why the
/// history is cleared on every save, open, and close.
/// </summary>
internal sealed class EditHistoryService
{
    private readonly Stack<EditHistoryEntry> _undo = new();
    private readonly Stack<EditHistoryEntry> _redo = new();
    // True while an undo or redo is being replayed. Recording is suppressed during
    // replay so the low-level mutators a closure calls cannot push new entries
    // (belt-and-suspenders against re-entrancy).
    private bool _isReplaying;

    /// <summary>Raised whenever the stacks change (push, undo, redo, clear).</summary>
    public event EventHandler? Changed;

    /// <summary>Moves with every change to the stacks, so also with an edit that no counter of unsaved changes shows.</summary>
    public int Revision { get; private set; }

    private void OnChanged()
    {
        Revision++;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public string? UndoDescription => _undo.Count > 0 ? _undo.Peek().Description : null;
    public string? RedoDescription => _redo.Count > 0 ? _redo.Peek().Description : null;

    /// <summary>Record an already-applied mutation with async revert/re-apply.</summary>
    /// <returns>The entry, or null when nothing was recorded because an undo or redo is running.</returns>
    public EditHistoryEntry? Push(string description, Func<Task> undo, Func<Task> redo)
    {
        if (_isReplaying)
            return null;

        var entry = new EditHistoryEntry(description, undo, redo);
        _undo.Push(entry);
        if (_redo.Count > 0)
            _redo.Clear();
        OnChanged();
        return entry;
    }

    /// <summary>Undo <paramref name="entry"/> (#2598), unless something else is now the step Undo takes back.</summary>
    public Task UndoIfLatestAsync(EditHistoryEntry entry) =>
        !_isReplaying && _undo.TryPeek(out var latest) && ReferenceEquals(latest, entry) ? UndoAsync() : Task.CompletedTask;

    /// <summary>Record an already-applied mutation with synchronous revert/re-apply.</summary>
    public void Push(string description, Action undo, Action redo)
    {
        ArgumentNullException.ThrowIfNull(undo);
        ArgumentNullException.ThrowIfNull(redo);
        Push(
            description,
            () => { undo(); return Task.CompletedTask; },
            () => { redo(); return Task.CompletedTask; });
    }

    /// <summary>Take back the latest step. When that fails it stays the latest step, and the failure is thrown.</summary>
    public Task UndoAsync() => ReplayAsync(_undo, _redo, entry => entry.UndoAsync());

    /// <summary>Apply again the step undone last. When that fails it can still be redone, and the failure is thrown.</summary>
    public Task RedoAsync() => ReplayAsync(_redo, _undo, entry => entry.RedoAsync());

    private async Task ReplayAsync(
        Stack<EditHistoryEntry> from, Stack<EditHistoryEntry> to, Func<EditHistoryEntry, Task> replay)
    {
        if (_isReplaying || !from.TryPeek(out var entry))
            return;

        _isReplaying = true;
        try
        {
            await replay(entry);
        }
        finally
        {
            _isReplaying = false;
        }

        // The document may have been closed or saved meanwhile, which cleared the history.
        if (!from.TryPeek(out var latest) || !ReferenceEquals(latest, entry))
            return;
        to.Push(from.Pop());
        OnChanged();
    }

    /// <summary>Drop all history. Called on document open/close and after save/flatten.</summary>
    public void Clear()
    {
        if (_undo.Count == 0 && _redo.Count == 0)
            return;

        _undo.Clear();
        _redo.Clear();
        OnChanged();
    }
}
