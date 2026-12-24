using System;
using System.Collections.Generic;
using System.Linq;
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

    public EditHistoryEntry(string description, Func<Task> undo, Func<Task> redo, bool isFormAnswer = false)
    {
        Description = description ?? throw new ArgumentNullException(nameof(description));
        _undo = undo ?? throw new ArgumentNullException(nameof(undo));
        _redo = redo ?? throw new ArgumentNullException(nameof(redo));
        IsFormAnswer = isFormAnswer;
    }

    public string Description { get; }

    /// <summary>The edit only set a form field's value, which can be added to a signed file (#2593).</summary>
    public bool IsFormAnswer { get; }

    /// <summary>The edit is in the file, so undoing it is itself an unsaved change (#2617).</summary>
    public bool IsSaved { get; internal set; }

    /// <summary>Set when a save came right after this edit: undoing it goes back past that save.</summary>
    internal SavePoint? SavePoint { get; set; }

    internal Task UndoAsync() => _undo();
    internal Task RedoAsync() => _redo();
}

/// <summary>
/// A save in the undo history (#2617). A save reopens the file, so the edits before it belong to the
/// instance that was written; this holds that instance and swaps it with the current one.
/// </summary>
/// <param name="exchange">Swaps the held instance and the current one. Running it twice changes nothing.</param>
/// <param name="show">Shows the current instance after an exchange.</param>
/// <param name="release">Disposes the held instance.</param>
internal sealed class SavePoint(Action exchange, Func<Task> show, Action release)
{
    internal void Exchange() => exchange();
    internal Task ShowAsync() => show();
    internal void Release() => release();
}

/// <summary>
/// App-level, in-session undo/redo history (#782). Command pattern: each
/// reversible mutation (type-over edits, annotation authoring, page
/// reorder/rotate/delete) records an entry carrying closures that revert and
/// re-apply it. A save keeps the history (#2617): the entry before it carries a
/// <see cref="SavePoint"/>. Opening, closing and applied redactions clear it.
/// </summary>
internal sealed class EditHistoryService
{
    /// <summary>How many saves Undo can go back past. Each one keeps a document open.</summary>
    internal const int MaxSavePoints = 5;

    // The newest entry is the last one.
    private readonly List<EditHistoryEntry> _undo = [];
    private readonly List<EditHistoryEntry> _redo = [];
    // True while an undo or redo is being replayed. Recording is suppressed during
    // replay so the low-level mutators a closure calls cannot push new entries
    // (belt-and-suspenders against re-entrancy).
    private bool _isReplaying;

    /// <summary>Raised whenever the stacks change (push, undo, redo, clear) and after a save.</summary>
    public event EventHandler? Changed;

    /// <summary>Moves with every change to the stacks, so also with an edit that no counter of unsaved changes shows.</summary>
    public int Revision { get; private set; }

    private void OnChanged()
    {
        Revision++;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Runs the undo (+1) or redo (-1) of an edit that is in the file, keeping count of it as an
    /// unsaved change: <c>DocumentStateManager.ReplaySavedEditAsync</c>. The last argument is
    /// <see cref="EditHistoryEntry.IsFormAnswer"/>.
    /// </summary>
    internal Func<Func<Task>, int, bool, Task>? ReplaySavedEdit { get; set; }

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public string? UndoDescription => _undo.Count > 0 ? _undo[^1].Description : null;
    public string? RedoDescription => _redo.Count > 0 ? _redo[^1].Description : null;

    /// <summary>The step Undo takes back next is already in the file, or there is none.</summary>
    internal bool IsLatestEditSaved => _undo.Count == 0 || _undo[^1].IsSaved;

    /// <summary>Record an already-applied mutation with async revert/re-apply.</summary>
    /// <returns>The entry, or null when nothing was recorded because an undo or redo is running.</returns>
    public EditHistoryEntry? Push(string description, Func<Task> undo, Func<Task> redo, bool isFormAnswer = false)
    {
        if (_isReplaying)
            return null;

        var entry = new EditHistoryEntry(description, undo, redo, isFormAnswer);
        _undo.Add(entry);
        Drop(_redo, _redo.Count);
        OnChanged();
        return entry;
    }

    /// <summary>Undo <paramref name="entry"/> (#2598), unless something else is now the step Undo takes back.</summary>
    public Task UndoIfLatestAsync(EditHistoryEntry entry) =>
        !_isReplaying && IsLatest(_undo, entry) ? UndoAsync() : Task.CompletedTask;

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
    public Task UndoAsync() => ReplayAsync(_undo, _redo, entry => entry.UndoAsync, +1);

    /// <summary>Apply again the step undone last. When that fails it can still be redone, and the failure is thrown.</summary>
    public Task RedoAsync() => ReplayAsync(_redo, _undo, entry => entry.RedoAsync, -1);

    /// <param name="step">+1 for undo, -1 for redo.</param>
    private async Task ReplayAsync(
        List<EditHistoryEntry> from, List<EditHistoryEntry> to, Func<EditHistoryEntry, Func<Task>> replayOf, int step)
    {
        if (_isReplaying || from.Count == 0)
            return;

        var entry = from[^1];
        // Undo goes back past the save first, and redo comes forward past it last: the step itself
        // belongs to the instance before the save.
        var undoPast = step > 0 ? entry.SavePoint : null;
        var redoPast = step < 0 ? entry.SavePoint : null;
        _isReplaying = true;
        try
        {
            if (undoPast != null)
            {
                undoPast.Exchange();
                await undoPast.ShowAsync();
            }
            var replay = replayOf(entry);
            await (entry.IsSaved && ReplaySavedEdit is { } counted ? counted(replay, step, entry.IsFormAnswer) : replay());
        }
        catch when (undoPast != null && IsLatest(from, entry))
        {
            undoPast.Exchange();
            await undoPast.ShowAsync();
            throw;
        }
        finally
        {
            _isReplaying = false;
        }

        // The document may have been closed or saved meanwhile, which cleared the history.
        if (!IsLatest(from, entry))
            return;
        redoPast?.Exchange();
        from.RemoveAt(from.Count - 1);
        to.Add(entry);
        OnChanged();
        if (redoPast != null)
            await redoPast.ShowAsync();
    }

    private static bool IsLatest(List<EditHistoryEntry> entries, EditHistoryEntry entry) =>
        entries.Count > 0 && ReferenceEquals(entries[^1], entry);

    /// <summary>
    /// The document was saved and reopened (#2617). Every edit so far is in the file and stays
    /// undoable; Redo ends here.
    /// </summary>
    /// <returns>False when nothing needs <paramref name="save"/>, so the caller releases it.</returns>
    internal bool DocumentSaved(SavePoint save)
    {
        // A step is half replayed, so it belongs to neither side of this save.
        if (_isReplaying)
        {
            Clear();
            return false;
        }

        Drop(_redo, _redo.Count);
        foreach (var entry in _undo)
            entry.IsSaved = true;

        // Two saves with no edit between them: the first one's save point goes back past both.
        var kept = _undo.Count > 0 && _undo[^1].SavePoint is null;
        if (kept)
        {
            _undo[^1].SavePoint = save;
            if (_undo.Count(e => e.SavePoint != null) > MaxSavePoints)
                Drop(_undo, _undo.FindIndex(e => e.SavePoint != null) + 1);
        }
        OnChanged();
        return kept;
    }

    /// <summary>Drop all history. Called on document open/close and once redactions are applied.</summary>
    public void Clear()
    {
        if (_undo.Count == 0 && _redo.Count == 0)
            return;

        Drop(_undo, _undo.Count);
        Drop(_redo, _redo.Count);
        OnChanged();
    }

    /// <summary>Forget the oldest <paramref name="count"/> entries and the documents they hold.</summary>
    private static void Drop(List<EditHistoryEntry> entries, int count)
    {
        for (var i = 0; i < count; i++)
            entries[i].SavePoint?.Release();
        entries.RemoveRange(0, count);
    }
}
