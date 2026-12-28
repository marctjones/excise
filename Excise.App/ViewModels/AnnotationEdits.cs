using System;
using System.Threading.Tasks;
using Excise.App.Services;
using Excise.Core.Document;

namespace Excise.App.ViewModels;

/// <summary>
/// What every annotation edit shares: counting it as unsaved, telling the viewer, and undoing an added
/// annotation.
/// </summary>
internal sealed class AnnotationEdits
{
    private readonly OpenDocument _document;
    private readonly PdfDocumentService _documentService;
    private readonly EditHistoryService _history;
    private readonly PageTextSelection _selection;
    private readonly AnnotationInventory _inventory;
    private readonly DocumentReloadActions _reload;

    internal AnnotationEdits(
        OpenDocument document,
        PdfDocumentService documentService,
        EditHistoryService history,
        PageTextSelection selection,
        AnnotationInventory inventory,
        DocumentReloadActions reload)
    {
        _document = document;
        _documentService = documentService;
        _history = history;
        _selection = selection;
        _inventory = inventory;
        _reload = reload;
    }

    /// <summary>The open document's annotations changed; the window hands them to its viewer.</summary>
    internal event EventHandler? Changed;

    /// <summary>
    /// One more annotation edit: count it, tell the Save button and status bar, raise
    /// <see cref="Changed"/> and redraw the viewer.
    /// </summary>
    /// <remarks>
    /// #1794: unlike the old ~17pt icon (whose look never depended on
    /// /Contents or /Rect), the post-it card renders the note's text and
    /// is sized/positioned FROM /Rect — so a sticky-note text edit or a move
    /// changes what's on screen, and needs the same re-render request a
    /// freshly-placed note sends. That redraw drops the viewer's highlight of the
    /// selected text, so the selection goes too: a markup tool chosen next must not
    /// act on text that no longer looks selected (#2601).
    /// </remarks>
    internal void MarkEdited()
    {
        _selection.Clear();
        _document.FileState.AnnotationEditsCount++;
        _document.RaiseEditsChanged();
        Changed?.Invoke(this, EventArgs.Empty);
        _document.RequestRender();
        _inventory.Refresh();
    }

    /// <summary>Undo or redo moved the edit count by <paramref name="delta"/>.</summary>
    internal void Adjust(int delta)
    {
        _document.FileState.AnnotationEditsCount = Math.Max(0, _document.FileState.AnnotationEditsCount + delta);
        _document.RaiseEditsChanged();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Record a just-added annotation so it can be reverted. Undo removes it
    /// from the authoritative save document and rebuilds the viewer through the
    /// standard reload path; redo re-adds it (a new annotation object, tracked
    /// through the shared <paramref name="reAdd"/> holder since RemoveAnnotation
    /// matches by reference).
    /// </summary>
    internal void RecordAdd(string description, int pageNumber, PdfAnnotation added, Func<PdfAnnotation> reAdd)
    {
        var current = added;
        _history.Push(
            description,
            undo: async () =>
            {
                _documentService.GetCurrentDocument()?.RemoveAnnotation(pageNumber, current);
                Adjust(-1);
                await _reload.RefreshAfterDocumentMutationAsync();
            },
            redo: async () =>
            {
                current = reAdd();
                Adjust(1);
                await _reload.RefreshAfterDocumentMutationAsync();
            });
    }
}
