using Microsoft.Extensions.Logging;
using Excise.Core.Document;
using ReactiveUI;
using System;
using System.Collections.Generic;
using System.Reactive;
using System.Threading.Tasks;

namespace Excise.App.ViewModels;

/// <summary>
/// App-wide, in-session undo/redo (#782). Reversible pre-commit editing state —
/// type-over boxes, annotation authoring, and page reorder/rotate/delete — is
/// routed through <see cref="_history"/>; content already flattened/baked into
/// the content stream on save is irreversible by design and is never recorded
/// (the stack is cleared on every open, close, and save).
/// </summary>
internal partial class MainWindowViewModel
{
    private readonly Services.EditHistoryService _history = new();

    public ReactiveCommand<Unit, Unit> UndoCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> RedoCommand { get; private set; } = null!;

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

    private void InitializeHistory()
    {
        _history.Changed += (_, _) =>
        {
            this.RaisePropertyChanged(nameof(CanUndo));
            this.RaisePropertyChanged(nameof(CanRedo));
            this.RaisePropertyChanged(nameof(UndoMenuHeader));
            this.RaisePropertyChanged(nameof(RedoMenuHeader));
            this.RaisePropertyChanged(nameof(UndoLabel));
            this.RaisePropertyChanged(nameof(RedoLabel));
        };

        // Executability is surfaced to the UI through the CanUndo/CanRedo
        // bindings (menu IsEnabled); the commands themselves stay always-
        // invocable and no-op when the stack is empty. A WhenAnyValue gate is
        // deliberately avoided — it forces ReactiveUI's global initialization,
        // which the rest of this VM (and the headless test host) does not rely
        // on, and an empty undo/redo is a harmless no-op regardless.
        UndoCommand = ReactiveCommand.CreateFromTask(() => ReplayAsync(_history.UndoAsync, "undo", _history.UndoDescription));
        RedoCommand = ReactiveCommand.CreateFromTask(() => ReplayAsync(_history.RedoAsync, "redo", _history.RedoDescription));
    }

    private async Task ReplayAsync(Func<Task> replay, string verb, string? description)
    {
        try
        {
            await replay();
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not {Verb} {Description}", verb, description);
            _toastService.ShowError($"Couldn't {verb} \"{description}\"", ex.Message);
        }
#pragma warning restore CA1031
    }

    /// <summary>Moves with every edit, undo and redo, so that two equal ones mean the document is as it was.</summary>
    private (int, int) EditRevision => (FileState.Revision, _history.Revision);

    /// <summary>
    /// Drop all undo/redo history. Invoked on document open/close and after a
    /// successful save (once edits are flattened they are no longer reversible).
    /// </summary>
    private void ClearEditHistory() => _history.Clear();

    // ── Annotation authoring (#782) ─────────────────────────────────────────

    /// <summary>
    /// Record a just-added annotation so it can be reverted. Undo removes it
    /// from the authoritative save document and rebuilds the viewer through the
    /// standard reload path; redo re-adds it (a new annotation object, tracked
    /// through the shared <paramref name="reAdd"/> holder since RemoveAnnotation
    /// matches by reference).
    /// </summary>
    private void RecordAnnotationAdd(
        string description,
        int pageNumber,
        PdfAnnotation added,
        Func<PdfAnnotation> reAdd)
    {
        var current = added;
        _history.Push(
            description,
            undo: async () =>
            {
                _documentService.GetCurrentDocument()?.RemoveAnnotation(pageNumber, current);
                AdjustAnnotationBookkeeping(-1);
                await RefreshAfterDocumentMutationAsync();
            },
            redo: async () =>
            {
                current = reAdd();
                AdjustAnnotationBookkeeping(1);
                await RefreshAfterDocumentMutationAsync();
            });
    }

    private void AdjustAnnotationBookkeeping(int delta)
    {
        FileState.AnnotationEditsCount = Math.Max(0, FileState.AnnotationEditsCount + delta);
        this.RaisePropertyChanged(nameof(SaveButtonText));
        this.RaisePropertyChanged(nameof(StatusBarText));
        AnnotationsChanged?.Invoke(this, EventArgs.Empty);
    }
}
