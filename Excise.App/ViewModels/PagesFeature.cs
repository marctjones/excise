using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.Objects.Encryption;
using ReactiveUI;
using PdfCoreDocument = Excise.Core.Document.PdfDocument;

namespace Excise.App.ViewModels;

/// <summary>
/// Pages as things to work on: the thumbnails and what is selected in them, the page commands, pages as
/// pictures, and showing the document again after its pages changed.
/// </summary>
internal sealed class PagesFeature : IPageOrganizationHost, IPageImageExportHost, IPageImageCopyHost, IDocumentReloadHost
{
    private readonly FeatureContext _context;
    private readonly PageViewFeature _view;
    private readonly UnwrittenWork _unwritten;

    internal PagesFeature(
        FeatureContext context, PageViewFeature view, UnwrittenWork unwritten, SignatureNoticeViewModel signatureNotice,
        PageOrganizationWorkflowService organizationWorkflow, DocumentImageExportWorkflowService imageExportWorkflow,
        IImageClipboard imageClipboard)
    {
        _context = context;
        _view = view;
        _unwritten = unwritten;
        var (logger, document, service, history) = (context.Logger, context.Document, context.DocumentService, context.History.Store);
        ThumbnailSession = new ThumbnailSidebarSession(logger, context.UiThread) { WorkTracker = context.Reclaimer }; // #2384
        Selection = new PageSelection(ThumbnailSession.Items);
        Thumbnails = new DocumentThumbnails(ThumbnailSession, Selection, view.Navigation);
        Commands = new PageCommandsViewModel(document, Selection, view.Navigation, () => view.CommandTargetPageIndex);
        Reload = new DocumentReloadActions(document, service, view.Navigation, context.Marks, signatureNotice, this);
        Organization = new PageOrganizationViewModel(
            logger, service, organizationWorkflow, context.Messages, context.Toasts, history, unwritten.Copies, this);
        Crop = new PageCropActions(logger, service, context.Toasts, history, this);
        ImageExport = new PageImageExportActions(
            logger, service, imageExportWorkflow, context.FilePicker, context.Permissions, unwritten.Copies,
            context.Messages, context.Toasts, this);
        ImageCopy = new PageImageCopyActions(
            logger, service, imageClipboard ?? throw new ArgumentNullException(nameof(imageClipboard)),
            context.Permissions, unwritten.Copies, context.Toasts, this);
        AreaTools = new AreaToolActions(document, context.Tool, ImageCopy, Crop, context.Toasts);
        Bates = new BatesActions(logger, document, service, Reload, context.Dialogs, history, context.Toasts);
    }

    internal ThumbnailSidebarSession ThumbnailSession { get; }

    internal PageSelection Selection { get; }

    internal DocumentThumbnails Thumbnails { get; }

    internal PageCommandsViewModel Commands { get; }

    internal DocumentReloadActions Reload { get; }

    internal PageOrganizationViewModel Organization { get; }

    internal PageCropActions Crop { get; }

    internal PageImageExportActions ImageExport { get; }

    internal PageImageCopyActions ImageCopy { get; }

    internal AreaToolActions AreaTools { get; }

    internal BatesActions Bates { get; }

    /// <summary>Pages were added, removed or moved, by undo too: page numbers kept from before are wrong.</summary>
    internal event EventHandler? Reorganized;

    int IPageOrganizationHost.CurrentPageIndex
    {
        get => _view.Navigation.CurrentPageIndex;
        set => _view.Navigation.CurrentPageIndex = value;
    }

    int IPageOrganizationHost.TotalPages => _context.Document.PageCount;

    bool IPageOrganizationHost.HasOutline => _view.Outline.HasNodes;

    int IPageOrganizationHost.CommandTargetPageIndex => _view.CommandTargetPageIndex;

    int IPageOrganizationHost.DisplayPageNumber => _view.Navigation.DisplayPageNumber;

    string IPageOrganizationHost.DocumentName => _context.Document.Name;

    bool IPageOrganizationHost.IgnoreDocumentPermissions => _context.Permissions.IgnoreDocumentPermissions;

    bool IPageOrganizationHost.EnsureDocumentPermission(DocumentAction action, string actionDescription) =>
        _context.Permissions.EnsureDocumentPermission(action, actionDescription);

    IDisposable IPageOrganizationHost.KeepNavigationHistory(Func<int, int> map) => _view.KeepNavigationHistory(map);

    void IPageOrganizationHost.RequestPreserveReadingPosition() => _view.Viewer.PreserveReadingPosition();

    Task IPageOrganizationHost.RefreshAfterDocumentMutationAsync() =>
        Reload.RefreshAfterDocumentMutationAsync(DocumentChangeKinds.Everything);

    void IPageOrganizationHost.MarkPageOrganizationChanged(bool removedPage, int removedPageCount, int direction)
    {
        // Every page-structure change passes through here, undo and redo included: the pending
        // redaction marks follow their pages instead of keeping the old page numbers.
        _unwritten.SyncPendingRedactionPages();

        // An undo takes its change back off the count (#2437): undoing every edit leaves the
        // document with nothing unsaved, as it was when opened.
        var step = Math.Sign(direction == 0 ? 1 : direction);
        var state = _context.FileState;
        if (removedPage)
            state.RemovedPagesCount = Math.Max(0, state.RemovedPagesCount + (step * Math.Max(1, removedPageCount)));
        else
            state.PageEditsCount = Math.Max(0, state.PageEditsCount + step);
        Reorganized?.Invoke(this, EventArgs.Empty); // after the counts, which say whether pages differ from the file
        _context.Document.RaiseEditsChanged();
    }

    void IPageOrganizationHost.FreezePendingMarksOnPage(int pageIndex) => _unwritten.FreezeMarksOnPage(pageIndex);

    void IPageOrganizationHost.RaiseTotalPagesChanged() =>
        _context.Document.RaisePropertyChanged(nameof(OpenDocument.PageCount));

    Task<IReadOnlyList<string>> IPageOrganizationHost.PickPageFilesAsync(string title, bool allowMultiple) =>
        _context.Picker.PickPageFilesAsync(title, allowMultiple);

    Task<string?> IPageOrganizationHost.PickSavePdfPathAsync(
        string title, string suggestedName, IReadOnlyList<string>? sources) =>
        _unwritten.Copies.PickNewFileAsync(() => _context.Picker.PickSavePdfPathAsync(title, suggestedName), sources);

    Task<string?> IPageOrganizationHost.PickFolderAsync(string title) => _context.Picker.PickFolderAsync(title);

    Task<bool> IPageOrganizationHost.ShowDialogAsync(object dialogViewModel) => _context.AppDialogs.ShowAsync(dialogViewModel);

    string IPageOrganizationHost.CurrentFilePath => _context.Document.WorkingPath;

    bool IPageOrganizationHost.HasUnsavedChanges => _context.FileState.HasUnsavedChanges;

    IReadOnlyList<int> IPageOrganizationHost.GetSelectedPageIndices() => Selection.Indices;

    void IPageOrganizationHost.RestoreSelectedPages(IEnumerable<int> pageIndices) => Selection.Restore(pageIndices);

    Task IPageOrganizationHost.OpenSavedFileAsync(string path) => _context.Files.OpenSavedFileAsync(path);

    int IPageImageExportHost.CommandTargetPageIndex => _view.CommandTargetPageIndex;

    string IPageImageExportHost.CurrentFilePath => _context.Document.SuggestionPath;

    int IPageImageCopyHost.CommandTargetPageIndex => _view.CommandTargetPageIndex;

    int IPageImageCopyHost.ShownViewRotation => _view.ViewTurn.ShownViewRotation;

    void IDocumentViewHost.RaiseStatusBarText() => _context.Document.RaiseEditsChanged();

    void IDocumentViewHost.RefreshCurrentPageBindings() => _view.RefreshCurrentPage();

    void IDocumentReloadHost.RaiseDocumentStructureChanged() => _view.Viewer.ShowNewStructure();

    void IDocumentReloadHost.RaiseKeepPagesOnScreen(PdfCoreDocument saved) => _view.Viewer.KeepPagesOnScreen(saved);
}
