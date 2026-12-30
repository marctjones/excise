using System;
using System.Threading.Tasks;
using Excise.App.Services;
using ReactiveUI;
using Excise.Core.Document;

namespace Excise.App.ViewModels;

/// <summary>
/// Re-pointing the window at the open document after its pages changed or a save reopened it.
/// What is made from the pages follows <see cref="OpenDocument.Edited"/>.
/// </summary>
internal sealed class DocumentReloadActions
{
    private readonly OpenDocument _document;
    private readonly PdfDocumentService _documentService;
    private readonly PageNavigationViewModel _navigation;
    private readonly RedactionWorkflowManager _redactions;
    private readonly SignatureNoticeViewModel _signatureNotice;
    private readonly IDocumentReloadHost _host;

    internal DocumentReloadActions(
        OpenDocument document,
        PdfDocumentService documentService,
        PageNavigationViewModel navigation,
        RedactionWorkflowManager redactions,
        SignatureNoticeViewModel signatureNotice,
        IDocumentReloadHost host)
    {
        _document = document;
        _documentService = documentService;
        _navigation = navigation;
        _redactions = redactions;
        _signatureNotice = signatureNotice;
        _host = host;
    }

    /// <summary>
    /// Have the viewer show the open document again after an edit, and report the edit
    /// (<see cref="OpenDocument.ReportChange"/>).
    /// </summary>
    /// <param name="kinds">What the edit changed; <see cref="DocumentChangeKinds.None"/> when it was reported already.</param>
    internal Task RefreshAfterDocumentMutationAsync(DocumentChangeKinds kinds)
    {
        if (_documentService.GetCurrentDocument() is { } current)
        {
            if (!ReferenceEquals(current, _document.Pdf))
                _document.Pdf = current;

            _host.RaiseDocumentStructureChanged();
            _navigation.CurrentPageIndex = Math.Clamp(_navigation.CurrentPageIndex, 0, Math.Max(0, _documentService.PageCount - 1));
            if (kinds != DocumentChangeKinds.None)
                _document.ReportChange(kinds);
            _host.RefreshCurrentPageBindings();
        }
        _navigation.ReapplyFitModeIfNeeded();
        _document.RaisePropertyChanged(nameof(OpenDocument.PageCount));
        _host.RaiseStatusBarText();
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
        _document.ReportChange(DocumentChangeKinds.Saved);
        _signatureNotice.StartCheck(); // #2558: the file on disk is another one now
        _document.RaisePropertyChanged(nameof(OpenDocument.PageCount));
        _host.RefreshCurrentPageBindings();
    }
}
