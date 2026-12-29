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

    public ReactiveCommand<Unit, Unit> UndoCommand => History.UndoCommand;
    public ReactiveCommand<Unit, Unit> RedoCommand => History.RedoCommand;

    public bool CanUndo => _history.CanUndo;
    public bool CanRedo => _history.CanRedo;

    /// <summary>Menu label including the pending action's description (e.g. "_Undo Rotate page left").</summary>
    public string UndoMenuHeader =>
        _history.CanUndo && !string.IsNullOrEmpty(_history.UndoDescription)
            ? UiText.Format(Strings.Undo_Menu, _history.UndoDescription)
            : Strings.Undo2_Menu;

    public string RedoMenuHeader =>
        _history.CanRedo && !string.IsNullOrEmpty(_history.RedoDescription)
            ? UiText.Format(Strings.Redo_Menu, _history.RedoDescription)
            : Strings.Redo2_Menu;

    /// <summary>
    /// #1989: what Undo would do right now ("Undo Add highlight"), for the toolbar
    /// button's accessible name and tooltip. Plain "Undo" when there is nothing to undo.
    /// </summary>
    public string UndoLabel => EditingStateText.HistoryLabel(Strings.Undo, _history.CanUndo, _history.UndoDescription);

    /// <summary>The Redo counterpart of <see cref="UndoLabel"/>.</summary>
    public string RedoLabel => EditingStateText.HistoryLabel(Strings.Redo, _history.CanRedo, _history.RedoDescription);

    private void OnHistoryChanged(object? sender, EventArgs e)
    {
        this.RaisePropertyChanged(nameof(CanUndo));
        this.RaisePropertyChanged(nameof(CanRedo));
        this.RaisePropertyChanged(nameof(UndoMenuHeader));
        this.RaisePropertyChanged(nameof(RedoMenuHeader));
        this.RaisePropertyChanged(nameof(UndoLabel));
        this.RaisePropertyChanged(nameof(RedoLabel));
        // #2617: undoing a saved edit changes what is unsaved.
        Document.RaiseEditsChanged();
    }

    /// <summary>Moves with every edit, undo and redo, so that two equal ones mean the document is as it was.</summary>
    private (int, int) EditRevision => History.EditRevision;

    /// <summary>
    /// Drop all undo/redo history: redactions were applied, and what they removed must not come back.
    /// </summary>
    private void ClearEditHistory() => History.ClearEditHistory();
}
