using System;
using System.Threading.Tasks;
using Excise.App.Services;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// Re-pointing the window at the open document after its pages changed or a save reopened it:
/// what is derived from the pages (thumbnails, the text index) starts again.
/// </summary>
internal sealed class DocumentReloadActions
{
    private readonly OpenDocument _document;
    private readonly PdfDocumentService _documentService;
    private readonly PageNavigationViewModel _navigation;
    private readonly DocumentThumbnails _thumbnails;
    private readonly DocumentTextIndexSession _textIndex;
    private readonly AnnotationInventory _annotations;
    private readonly RedactionWorkflowManager _redactions;
    private readonly SignatureNoticeViewModel _signatureNotice;
    private readonly IDocumentReloadHost _host;
    private long _mutationVersion;

    internal DocumentReloadActions(
        OpenDocument document,
        PdfDocumentService documentService,
        PageNavigationViewModel navigation,
        DocumentThumbnails thumbnails,
        DocumentTextIndexSession textIndex,
        AnnotationInventory annotations,
        RedactionWorkflowManager redactions,
        SignatureNoticeViewModel signatureNotice,
        IDocumentReloadHost host)
    {
        _document = document;
        _documentService = documentService;
        _navigation = navigation;
        _thumbnails = thumbnails;
        _textIndex = textIndex;
        _annotations = annotations;
        _redactions = redactions;
        _signatureNotice = signatureNotice;
        _host = host;
    }

    internal async Task RefreshAfterDocumentMutationAsync()
    {
        await ReloadPdfCoreDocumentFromCurrentDocumentAsync();
        _navigation.ReapplyFitModeIfNeeded();
        _document.RaisePropertyChanged(nameof(OpenDocument.PageCount));
        _annotations.Refresh();
        _host.RaiseStatusBarText();
    }

    internal Task ReloadPdfCoreDocumentFromCurrentDocumentAsync()
    {
        var current = _documentService.GetCurrentDocument();
        if (current == null)
            return Task.CompletedTask;

        if (!ReferenceEquals(current, _document.Pdf))
            _document.Pdf = current;

        _host.RaiseDocumentStructureChanged();

        _navigation.CurrentPageIndex = Math.Clamp(_navigation.CurrentPageIndex, 0, Math.Max(0, _documentService.PageCount - 1));
        var mutationVersion = System.Threading.Interlocked.Increment(ref _mutationVersion);
        if (!string.IsNullOrWhiteSpace(_document.WorkingPath))
        {
            _thumbnails.Start(
                _document.WorkingPath,
                _document.Pdf!,
                cacheSalt: $"memory-version-{mutationVersion}");
        }
        else
        {
            _thumbnails.Reset();
        }

        _textIndex.Start(_document.Pdf!);

        _host.RefreshCurrentPageBindings();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Show the instance a save reopened (#1877): the one on screen is no longer the current one. Every save comes here, or the view model and the viewer
    /// stay on the old instance and later edits never reach the next save (#917).
    /// </summary>
    /// <param name="keepPagesOnScreen">
    /// The saved bytes are the pages drawn, so the viewer keeps them up until it has
    /// re-rendered them (#1876). Not after a flatten or a flush changed the document.
    /// </param>
    internal void ShowSavedDocument(bool keepPagesOnScreen)
    {
        var saved = _documentService.GetCurrentDocument()!;
        _redactions.DocumentSaved(saved);
        var pageIndex = Math.Clamp(_navigation.CurrentPageIndex, 0, Math.Max(0, saved.PageCount - 1));
        if (keepPagesOnScreen)
            _host.RaiseKeepPagesOnScreen(saved);
        _document.Pdf = saved;
        _navigation.CurrentPageIndex = pageIndex;
        _thumbnails.Start(_document.WorkingPath, saved);
        _textIndex.Start(saved);
        _signatureNotice.StartCheck(); // #2558: the file on disk is another one now
        _document.RaisePropertyChanged(nameof(OpenDocument.PageCount));
        _host.RefreshCurrentPageBindings();
    }
}
