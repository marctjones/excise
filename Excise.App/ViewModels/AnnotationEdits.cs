using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Excise.Annotations;
using Excise.App.Services;
using Excise.Core.Document;
using Excise.Objects.Encryption;
using Excise.Objects.Primitives;

namespace Excise.App.ViewModels;

/// <summary>
/// What every annotation edit shares: counting it as unsaved, telling the viewer, and undoing an added
/// annotation. The tools that write annotations get it as their <see cref="IAnnotationHost"/>.
/// </summary>
internal sealed class AnnotationEdits : IAnnotationHost
{
    private readonly OpenDocument _document;
    private readonly PdfDocumentService _documentService;
    private readonly EditHistoryService _history;
    private readonly PageTextSelection _selection;
    private readonly DocumentReloadActions _reload;
    private readonly DocumentPermissionGate _permissions;
    private readonly PageNavigationViewModel _navigation;
    private readonly AnnotationToolModes _tools;

    internal AnnotationEdits(
        OpenDocument document,
        PdfDocumentService documentService,
        EditHistoryService history,
        PageTextSelection selection,
        DocumentReloadActions reload,
        DocumentPermissionGate permissions,
        PageNavigationViewModel navigation,
        AnnotationToolModes tools)
    {
        _document = document;
        _documentService = documentService;
        _history = history;
        _selection = selection;
        _reload = reload;
        _permissions = permissions;
        _navigation = navigation;
        _tools = tools;
    }

    /// <summary>The open document's annotations changed; the window hands them to its viewer.</summary>
    internal event EventHandler? Changed;

    /// <summary>
    /// One more annotation edit: count it, tell the Save button and status bar, raise
    /// <see cref="Changed"/>, redraw the viewer and report the change of the page.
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
    public void MarkAnnotationEdited(int pageNumber)
    {
        _selection.Clear();
        _document.FileState.AnnotationEditsCount++;
        _document.RaiseEditsChanged();
        Changed?.Invoke(this, EventArgs.Empty);
        _document.RequestRender();
        _document.ReportChange(DocumentChangeKinds.Comments, [pageNumber]);
    }

    /// <summary>
    /// An edit, or its undo or redo, that is drawn again otherwise: move the edit count by
    /// <paramref name="delta"/> and report the change of the page, or of any page.
    /// </summary>
    public void AdjustAnnotationBookkeeping(int delta, int? pageNumber)
    {
        _document.FileState.AnnotationEditsCount = Math.Max(0, _document.FileState.AnnotationEditsCount + delta);
        _document.RaiseEditsChanged();
        Changed?.Invoke(this, EventArgs.Empty);
        _document.ReportChange(DocumentChangeKinds.Comments, pageNumber is { } page ? [page] : null);
    }

    /// <summary>
    /// Record a just-added annotation so it can be reverted. Undo removes it
    /// from the authoritative save document and rebuilds the viewer through the
    /// standard reload path; redo re-adds it (a new annotation object, tracked
    /// through the shared <paramref name="reAdd"/> holder since RemoveAnnotation
    /// matches by reference).
    /// </summary>
    public void RecordAnnotationAdd(string description, int pageNumber, PdfAnnotation added, Func<PdfAnnotation> reAdd)
    {
        var current = added;
        _history.Push(
            description,
            undo: async () =>
            {
                _documentService.GetCurrentDocument()?.RemoveAnnotation(pageNumber, current);
                AdjustAnnotationBookkeeping(-1, pageNumber);
                await RefreshViewerAsync();
            },
            redo: async () =>
            {
                current = reAdd();
                AdjustAnnotationBookkeeping(1, pageNumber);
                await RefreshViewerAsync();
            });
    }

    public Task RefreshViewerAsync() => _reload.RefreshAfterDocumentMutationAsync(DocumentChangeKinds.None);

    public bool EnsureDocumentPermission(DocumentAction action, string actionDescription) =>
        _permissions.EnsureDocumentPermission(action, actionDescription);

    public void DisarmStickyNoteTool() => _tools.IsStickyNoteToolActive = false;

    public PdfDocument? PdfCoreDocument => _document.Pdf;

    public int CurrentPageIndex => _navigation.CurrentPageIndex;

    public string SelectedText => _selection.Text;

    public PdfPageRect? CurrentTextSelectionPageArea => _selection.PageArea;

    public IReadOnlyList<PdfRectangle> CurrentTextSelectionLineRectangles => _selection.LineRectangles;
}
