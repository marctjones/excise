using Excise.App.Services;
using Excise.Core.Document;

namespace Excise.App.ViewModels;

/// <summary>Undo and redo past a save (#2617): a save reopens the file, and the edits before it belong to the instance it wrote.</summary>
internal sealed class UndoPastSaveActions
{
    private readonly OpenDocument _document;
    private readonly PdfDocumentService _documentService;
    private readonly EditHistoryService _history;
    private readonly TypewriterActions _typewriter;
    private readonly RedactionWorkflowManager _redactions;
    private readonly BookmarksPaneViewModel _bookmarks;
    private readonly PageNavigationViewModel _navigation;
    private readonly DocumentReloadActions _reload;

    internal UndoPastSaveActions(
        OpenDocument document,
        PdfDocumentService documentService,
        EditHistoryService history,
        TypewriterActions typewriter,
        RedactionWorkflowManager redactions,
        BookmarksPaneViewModel bookmarks,
        PageNavigationViewModel navigation,
        DocumentReloadActions reload)
    {
        _document = document;
        _documentService = documentService;
        _history = history;
        _typewriter = typewriter;
        _redactions = redactions;
        _bookmarks = bookmarks;
        _navigation = navigation;
        _reload = reload;
    }

    /// <summary>
    /// After a save reopened the file: keep <paramref name="previous"/>, the instance that was
    /// written, so Undo can still take back the edits made on it. Call it before the unsaved-edit
    /// counts are cleared.
    /// </summary>
    internal void Keep(HeldDocument previous)
    {
        var typedText = _typewriter.TakeTextBeforeSave();
        // An edit no undo step knows of would be lost by going back to an earlier instance.
        var unrecordedEdit = _history.IsLatestEditSaved
            && _document.FileState.RemovedPagesCount + _document.FileState.PageEditsCount + _document.FileState.FormFieldEditsCount
                + _document.FileState.AnnotationEditsCount + _document.FileState.FlattenedTypewriterEditsCount > 0;
        if (typedText == null || unrecordedEdit || _document.FileState.AppliedRedactionsCount > 0)
        {
            _history.Clear();
            previous.Dispose();
            return;
        }

        var save = new SavePoint(
            exchange: () => ExchangeDocument(previous, typedText),
            show: () => _reload.RefreshAfterDocumentMutationAsync(DocumentChangeKinds.Everything),
            release: previous.Dispose);
        if (_history.DocumentSaved(save))
            typedText.RestorePages(previous.Document);
        else
            previous.Dispose();
    }

    /// <summary>
    /// Undo or redo past a save: the instance on its other side becomes the open document. Both have
    /// the same pages in the same order, so everything tied to a page follows by its number.
    /// </summary>
    private void ExchangeDocument(HeldDocument held, TypedTextBeforeSave typedText)
    {
        var pageIndex = _navigation.CurrentPageIndex;
        _documentService.Exchange(held);
        var document = _documentService.GetCurrentDocument()!;
        _typewriter.ExchangeTextBoxes(typedText);
        _redactions.DocumentSaved(document);
        _bookmarks.ShowInstance(document);
        _document.Pdf = document;
        _navigation.CurrentPageIndex = pageIndex;
    }
}
