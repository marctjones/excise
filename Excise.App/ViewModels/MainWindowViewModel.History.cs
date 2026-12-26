using Excise.Core.Document;
using ReactiveUI;
using System;
using System.Reactive;

namespace Excise.App.ViewModels;

/// <summary>
/// App-wide, in-session undo/redo (#782). The job lives on <see cref="HistoryActions"/>;
/// these members forward. Collaborators still take <see cref="_history"/>.
/// </summary>
internal partial class MainWindowViewModel
{
    internal HistoryActions History { get; private set; } = null!;

    internal Services.EditHistoryService _history => History.Store;

    public ReactiveCommand<Unit, Unit> UndoCommand { get; internal set; } = null!;
    public ReactiveCommand<Unit, Unit> RedoCommand { get; internal set; } = null!;

    public bool CanUndo => _history.CanUndo;
    public bool CanRedo => _history.CanRedo;

    /// <summary>Menu label including the pending action's description (e.g. "_Undo Rotate page left").</summary>
    public string UndoMenuHeader =>
        _history.CanUndo && !string.IsNullOrEmpty(_history.UndoDescription)
            ? $"_Undo {_history.UndoDescription}"
            : "_Undo";

    public string RedoMenuHeader =>
        _history.CanRedo && !string.IsNullOrEmpty(_history.RedoDescription)
            ? $"_Redo {_history.RedoDescription}"
            : "_Redo";

    /// <summary>
    /// #1989: what Undo would do right now ("Undo Add highlight"), for the toolbar
    /// button's accessible name and tooltip. Plain "Undo" when there is nothing to undo.
    /// </summary>
    public string UndoLabel => EditingStateText.HistoryLabel("Undo", _history.CanUndo, _history.UndoDescription);

    /// <summary>The Redo counterpart of <see cref="UndoLabel"/>.</summary>
    public string RedoLabel => EditingStateText.HistoryLabel("Redo", _history.CanRedo, _history.RedoDescription);

    private void InitializeHistory() => History.InitializeHistory();

    /// <summary>Moves with every edit, undo and redo, so that two equal ones mean the document is as it was.</summary>
    private (int, int) EditRevision => History.EditRevision;

    /// <summary>
    /// Drop all undo/redo history: redactions were applied, and what they removed must not come back.
    /// </summary>
    private void ClearEditHistory() => History.ClearEditHistory();

    /// <summary>
    /// After a save reopened the file (#2617): keep <paramref name="previous"/>, the instance that was
    /// written, so Undo can still take back the edits made on it. Call it before the unsaved-edit
    /// counts are cleared.
    /// </summary>
    internal void KeepUndoPastSave(Services.HeldDocument previous) => History.KeepUndoPastSave(previous);

    private void RecordAnnotationAdd(
        string description,
        int pageNumber,
        PdfAnnotation added,
        Func<PdfAnnotation> reAdd) =>
        History.RecordAnnotationAdd(description, pageNumber, added, reAdd);

    private void AdjustAnnotationBookkeeping(int delta) => History.AdjustAnnotationBookkeeping(delta);
}
