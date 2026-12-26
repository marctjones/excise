using Microsoft.Extensions.Logging;
using Excise.Core.Document;
using ReactiveUI;
using System;
using System.Reactive;
using System.Threading.Tasks;

namespace Excise.App.ViewModels;

/// <summary>
/// App-wide, in-session undo/redo (#782, #2814). Collaborators still take
/// <see cref="Store"/>; the view-model keeps the undo labels and commands.
/// </summary>
internal sealed class HistoryActions
{
    private readonly MainWindowViewModel _vm;

    internal HistoryActions(MainWindowViewModel vm) => _vm = vm;

    internal Services.EditHistoryService Store { get; } = new();

    internal void InitializeHistory()
    {
        Store.Changed += (_, _) =>
        {
            _vm.RaisePropertyChanged(nameof(MainWindowViewModel.CanUndo));
            _vm.RaisePropertyChanged(nameof(MainWindowViewModel.CanRedo));
            _vm.RaisePropertyChanged(nameof(MainWindowViewModel.UndoMenuHeader));
            _vm.RaisePropertyChanged(nameof(MainWindowViewModel.RedoMenuHeader));
            _vm.RaisePropertyChanged(nameof(MainWindowViewModel.UndoLabel));
            _vm.RaisePropertyChanged(nameof(MainWindowViewModel.RedoLabel));
            // #2617: undoing a saved edit changes what is unsaved.
            _vm.RaisePropertyChanged(nameof(MainWindowViewModel.SaveButtonText));
            _vm.RaisePropertyChanged(nameof(MainWindowViewModel.StatusBarText));
        };
        Store.ReplaySavedEdit = _vm.FileState.ReplaySavedEditAsync;

        // Executability is surfaced to the UI through the CanUndo/CanRedo
        // bindings (menu IsEnabled); the commands themselves stay always-
        // invocable and no-op when the stack is empty. A WhenAnyValue gate is
        // deliberately avoided — it forces ReactiveUI's global initialization,
        // which the rest of this VM (and the headless test host) does not rely
        // on, and an empty undo/redo is a harmless no-op regardless.
        _vm.UndoCommand = ReactiveCommand.CreateFromTask(() => ReplayAsync(Store.UndoAsync, "undo", Store.UndoDescription));
        _vm.RedoCommand = ReactiveCommand.CreateFromTask(() => ReplayAsync(Store.RedoAsync, "redo", Store.RedoDescription));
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
            _vm._logger.LogError(ex, "Could not {Verb} {Description}", verb, description);
            _vm._toastService.ShowError($"Couldn't {verb} \"{description}\"", ex.Message);
        }
#pragma warning restore CA1031
    }

    /// <summary>Moves with every edit, undo and redo, so that two equal ones mean the document is as it was.</summary>
    internal (int, int) EditRevision => (_vm.FileState.Revision, Store.Revision);

    /// <summary>
    /// Drop all undo/redo history: redactions were applied, and what they removed must not come back.
    /// </summary>
    internal void ClearEditHistory() => Store.Clear();

    /// <summary>
    /// After a save reopened the file (#2617): keep <paramref name="previous"/>, the instance that was
    /// written, so Undo can still take back the edits made on it. Call it before the unsaved-edit
    /// counts are cleared.
    /// </summary>
    internal void KeepUndoPastSave(Services.HeldDocument previous)
    {
        var typedText = _vm.Typewriter.TakeTextBeforeSave();
        // An edit no undo step knows of would be lost by going back to an earlier instance.
        var unrecordedEdit = Store.IsLatestEditSaved
            && _vm.FileState.RemovedPagesCount + _vm.FileState.PageEditsCount + _vm.FileState.FormFieldEditsCount
                + _vm.FileState.AnnotationEditsCount + _vm.FileState.FlattenedTypewriterEditsCount > 0;
        if (typedText == null || unrecordedEdit || _vm.FileState.AppliedRedactionsCount > 0)
        {
            ClearEditHistory();
            previous.Dispose();
            return;
        }

        var save = new Services.SavePoint(
            exchange: () => ExchangeDocument(previous, typedText),
            show: _vm.RefreshAfterDocumentMutationAsync,
            release: previous.Dispose);
        if (Store.DocumentSaved(save))
            typedText.RestorePages(previous.Document);
        else
            previous.Dispose();
    }

    /// <summary>
    /// Undo or redo past a save: the instance on its other side becomes the open document. Both have
    /// the same pages in the same order, so everything tied to a page follows by its number.
    /// </summary>
    private void ExchangeDocument(Services.HeldDocument held, TypedTextBeforeSave typedText)
    {
        var pageIndex = _vm.CurrentPageIndex;
        _vm._documentService.Exchange(held);
        var document = _vm._documentService.GetCurrentDocument()!;
        _vm.Typewriter.ExchangeTextBoxes(typedText);
        _vm.RedactionWorkflow.DocumentSaved(document);
        _vm.BookmarksPane.ShowInstance(document);
        _vm.PdfCoreDocument = document;
        _vm.CurrentPageIndex = pageIndex;
    }

    /// <summary>
    /// Record a just-added annotation so it can be reverted. Undo removes it
    /// from the authoritative save document and rebuilds the viewer through the
    /// standard reload path; redo re-adds it (a new annotation object, tracked
    /// through the shared <paramref name="reAdd"/> holder since RemoveAnnotation
    /// matches by reference).
    /// </summary>
    internal void RecordAnnotationAdd(
        string description,
        int pageNumber,
        PdfAnnotation added,
        Func<PdfAnnotation> reAdd)
    {
        var current = added;
        Store.Push(
            description,
            undo: async () =>
            {
                _vm._documentService.GetCurrentDocument()?.RemoveAnnotation(pageNumber, current);
                AdjustAnnotationBookkeeping(-1);
                await _vm.RefreshAfterDocumentMutationAsync();
            },
            redo: async () =>
            {
                current = reAdd();
                AdjustAnnotationBookkeeping(1);
                await _vm.RefreshAfterDocumentMutationAsync();
            });
    }

    internal void AdjustAnnotationBookkeeping(int delta)
    {
        _vm.FileState.AnnotationEditsCount = Math.Max(0, _vm.FileState.AnnotationEditsCount + delta);
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.SaveButtonText));
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.StatusBarText));
        _vm.RaiseAnnotationsChanged();
    }
}
