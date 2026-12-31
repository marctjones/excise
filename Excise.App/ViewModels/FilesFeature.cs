using Excise.Core.Document;
using Excise.App.Services;
using Excise.App.Services.Recovery;
using Excise.App.Workspace;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using PdfCoreDocument = Excise.Core.Document.PdfDocument;

namespace Excise.App.ViewModels;

/// <summary>
/// The open document as a file: opening, saving and closing it, asking about unsaved changes, and bringing
/// back work a crash left. It works on every feature, so it is built last.
/// </summary>
internal sealed class FilesFeature : ViewModelBase,
    IDocumentFiles, IDocumentLoadHost, IDocumentSaveHost, IDocumentCloseHost, IUnsavedChangesHost, IUnsavedChangesPrompt, IRecoveryHost
{
    private readonly FeatureContext _context;
    private readonly PageViewFeature _view;
    private readonly UnwrittenWork _unwritten;
    private readonly TextFeature _text;
    private readonly SignatureCheckFeature _signatureCheck;
    private readonly TypewriterActions _typewriter;
    private readonly CommentsFeature _comments;
    private readonly FormsFeature _forms;
    private readonly RedactionFeature _redaction;

    internal FilesFeature(
        FeatureContext context, PageViewFeature view, TypewriterActions typewriter, UnwrittenWork unwritten, TextFeature text,
        SignatureCheckFeature signatureCheck, PagesFeature pages, FormsFeature forms, CommentsFeature comments,
        SigningFeature signing, RedactionFeature redaction, PanesFeature panes, RecentFilesList recentFiles,
        FilenameSuggestionService filenames, UnsavedWorkList? unsavedWork)
    {
        _context = context;
        _view = view;
        _unwritten = unwritten;
        _text = text;
        _signatureCheck = signatureCheck;
        _typewriter = typewriter;
        _comments = comments;
        _forms = forms;
        _redaction = redaction;
        context.Files = this;
        var (logger, document, service, history) = (context.Logger, context.Document, context.DocumentService, context.History.Store);
        var (toasts, messages) = (context.Toasts, context.Messages);
        document.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(OpenDocument.IsLoaded))
                this.RaisePropertyChanged(nameof(IsDocumentLoaded));
            else if (e.PropertyName == nameof(OpenDocument.Name))
                this.RaisePropertyChanged(nameof(DocumentName));
        };
        service.DocumentReleased += OnDocumentReleased;

        // #2381: an open note's text first, then the typed text, as before (#1788, #1989).
        var saver = new DocumentSaver(service, logger);
        saver.Register(comments.StickyNotes);
        // #2455: a text box still being typed is written before the typed text is flattened.
        saver.Register(comments.Annotations);
        saver.Register(view.Placing);
        saver.Register(typewriter);

        UnsavedChanges = new UnsavedChangesGuard(logger, messages, context.FileState, this);
        WriteBack = new WriteBackActions(logger, document, context.EditingState, messages, toasts);
        ReadingPlace = new ReadingPlaceActions(logger, document, view.Navigation, context.Settings, WriteBack);
        var undoPastSave = new UndoPastSaveActions(
            document, service, history, typewriter, context.Marks, panes.Bookmarks, view.Navigation, pages.Reload);
        var writer = new DocumentWriteActions(
            logger, document, service, saver, WriteBack, context.EditingState, undoPastSave, pages.Reload,
            panes.Bookmarks, forms.XfaNotice, recentFiles, messages, toasts, () => context.History.EditRevision, context.Status);
        Save = new DocumentSaveActions(
            logger, document, writer, WriteBack, unwritten.Copies, signing.Certificates, context.Picker,
            filenames, messages, toasts, comments.Typing, this);
        Close = new DocumentCloseActions(
            logger, document, service, context.Tool, view.Outline, ReadingPlace, pages.Thumbnails, text.Index,
            text.Search, text.HiddenText, panes.Attachments, context.Annotations, view.Navigation, context.Lifecycle,
            context.Session, context.WindowHost, this, this);
        Load = new DocumentLoadActions(
            logger, document, service, new DocumentAcquirer(service, messages), context.Tool, view.Outline, pages.Thumbnails,
            text.Index, context.Annotations, panes.Attachments, view.Navigation, view.ViewTurn, ReadingPlace,
            context.EditingState, WriteBack, recentFiles, context.Lifecycle, this);
        _ = new PagesUnderwayNotice(
            document, pages.Thumbnails, toasts, context.Lifecycle,
            () => context.Status.OperationStatus, status => context.Status.OperationStatus = status);
        Open = new DocumentOpenActions(logger, Load, context.Picker, context.Session, WriteBack, recentFiles, toasts, this);
        Drop = new FileDropActions(
            logger, context.Session, this, Load, pages.Organization, status => context.Status.OperationStatus = status);
        Recovery = new RecoveryActions(logger, messages, toasts, unsavedWork, this);
    }

    internal DocumentOpenActions Open { get; }

    internal DocumentLoadActions Load { get; }

    internal DocumentSaveActions Save { get; }

    internal DocumentCloseActions Close { get; }

    internal FileDropActions Drop { get; }

    internal WriteBackActions WriteBack { get; }

    internal ReadingPlaceActions ReadingPlace { get; }

    internal UnsavedChangesGuard UnsavedChanges { get; }

    /// <summary>Unsaved work a crash or a power cut left (#2664).</summary>
    internal RecoveryActions Recovery { get; }

    /// <summary>
    /// The form field being typed in, which the document does not hold yet. The view that shows the document
    /// sets it, so recovery keeps that text too.
    /// </summary>
    internal Func<IReadOnlyList<(PdfField Field, string Text)>>? ReadUncommittedFormFieldText { get; set; }

    /// <summary>The document closed: the tools it had armed are gone.</summary>
    internal event EventHandler? Closed;

    public bool IsDocumentLoaded => _context.Document.IsLoaded;

    public string DocumentName => _context.Document.Name;

    /// <summary>Whether closing the document would lose something, or a save or import is still at work on it.</summary>
    public bool HasUnsavedDocumentChanges =>
        _context.Document.IsLoaded && (_context.FileState.HasUnsavedChanges || _context.Document.IsBusy);

    public Task LoadDocumentAsync(string path) => LoadDocumentAsync(path, recovered: null);

    private Task LoadDocumentAsync(string path, RecoveredWork? recovered) => Load.LoadDocumentAsync(path, recovered);

    public Task OpenPathAsync(string path) => Open.OpenPathAsync(path);

    public Task OpenSavedFileAsync(string path) => Open.OpenSavedFileAsync(path);

    public Task SaveFileAsync(SaveOverOriginalDecision? original) => Save.SaveFileAsync(original);

    public async Task<bool> ConfirmDiscardUnsavedChangesAsync(string actionDescription)
    {
        await _comments.Typing.FinishAsync();
        return await UnsavedChanges.ConfirmDiscardUnsavedChangesAsync(actionDescription);
    }

    public async Task<UnsavedChangesDecision> AskAboutUnsavedChangesAsync(string actionDescription)
    {
        await _comments.Typing.FinishAsync();
        return await UnsavedChanges.AskAsync(actionDescription);
    }

    internal void Release()
    {
        Recovery.Release();
        _context.DocumentService.DocumentReleased -= OnDocumentReleased;
    }

    /// <summary>
    /// #1481: the one seam every close and replace goes through, because every
    /// one of them ends in the document service releasing its instance. The
    /// reclaimer POSTS the collection, so it runs after the rest of the close
    /// or open has dropped the features' references too. A save's reload
    /// is not a close or replace and asks for nothing.
    /// </summary>
    private void OnDocumentReleased(DocumentReleaseReason reason, PdfCoreDocument released)
    {
        // #2384: the collection waits for renders, thumbnails and the index build still
        // running on the released instance; until they end they keep it reachable.
        switch (reason)
        {
            case DocumentReleaseReason.Closed:
                _context.Reclaimer.RequestAfterWork(HeapReclaimTrigger.DocumentClosed, released);
                break;
            case DocumentReleaseReason.Replaced:
                _context.Reclaimer.RequestAfterWork(HeapReclaimTrigger.DocumentReplaced, released);
                break;
        }
    }

    private async Task ShowErrorDialogAsync(string title, string message)
    {
        try
        {
            await _context.Messages.ShowMessageAsync(title, message);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception dialogEx)
        {
            _context.Logger.LogError(dialogEx, "Failed to show error dialog");
        }
#pragma warning restore CA1031
    }

    void IDocumentViewHost.RaiseStatusBarText() => _context.Document.RaiseEditsChanged();

    void IDocumentViewHost.RefreshCurrentPageBindings() => _view.RefreshCurrentPage();

    string IDocumentReplaceHost.OperationStatus
    {
        get => _context.Status.OperationStatus;
        set => _context.Status.OperationStatus = value;
    }

    void IDocumentReplaceHost.ClearAreaAndTextSelection()
    {
        _redaction.Area.PageArea = null;
        _context.TextSelection.Clear();
    }

    bool IDocumentLoadHost.IsSearchVisible => _text.Search.IsSearchVisible;

    Task IDocumentLoadHost.RestoreUnsavedWorkAsync(RecoveredWork work) => Recovery.RestoreUnsavedWorkAsync(work);

    Task IDocumentLoadHost.ShowErrorDialogAsync(string title, string message) => ShowErrorDialogAsync(title, message);

    Task IDocumentLoadHost.OfferToSaveSignedContentAsync(string signedPath, byte[] content) =>
        _signatureCheck.SignedContents.OfferToSaveAsync(signedPath, content);

    Task IDocumentSaveHost.ApplyAllRedactionsAsync() => _redaction.ApplyAllRedactionsAsync();

    void IDocumentCloseHost.ClearSearch() => _text.ClearSearch();

    void IDocumentCloseHost.RaiseClosedDocumentState() => Closed?.Invoke(this, EventArgs.Empty);

    Task<bool> IUnsavedChangesHost.SaveFileAsync(SaveOverOriginalDecision? original, MarkedAreasDecision? marks) =>
        Save.SaveFileAsync(original, marks);

    int IUnsavedChangesHost.CountMarkedAreas() => _unwritten.Copies.CountMarks();

    PdfDocumentService IRecoveryHost.DocumentService => _context.DocumentService;

    DocumentStateManager IRecoveryHost.FileState => _context.FileState;

    DocumentLifecycle IRecoveryHost.Lifecycle => _context.Lifecycle;

    EditHistoryService IRecoveryHost.History => _context.History.Store;

    TypewriterActions IRecoveryHost.Typewriter => _typewriter;

    RedactionWorkflowManager IRecoveryHost.RedactionWorkflow => _context.Marks;

    StickyNoteActions IRecoveryHost.StickyNotes => _comments.StickyNotes;

    AnnotationActions IRecoveryHost.Annotations => _comments.Annotations;

    FormFieldActions IRecoveryHost.FormFields => _forms.Fields;

    IDocumentSessionHost? IRecoveryHost.SessionHost => _context.Session.SessionHost;

    Func<IReadOnlyList<(PdfField Field, string Text)>>? IRecoveryHost.ReadUncommittedFormFieldText => ReadUncommittedFormFieldText;

    bool IRecoveryHost.IsApplyingRedactions => _context.Marks.IsApplying;

    bool IRecoveryHost.IsBusy => _context.Document.IsBusy;

    string IRecoveryHost.DocumentPath => _context.Document.FilePath;

    string IRecoveryHost.CurrentFilePath => _context.Document.WorkingPath;

    int IRecoveryHost.CurrentPageIndex => _view.Navigation.CurrentPageIndex;

    int IRecoveryHost.TotalPages => _context.Document.PageCount;

    Task IRecoveryHost.LoadRecoveredDocumentAsync(string filePath, RecoveredWork recovered) => LoadDocumentAsync(filePath, recovered);

    Task IRecoveryHost.ShowErrorDialogAsync(string title, string message) => ShowErrorDialogAsync(title, message);

    Task IRecoveryHost.GoToPageAsync(int pageIndex)
    {
        _view.Navigation.GoToPage(pageIndex);
        return Task.CompletedTask;
    }

    void IRecoveryHost.RefreshAfterRecovery()
    {
        _context.Document.RaiseEditsChanged();
        _view.RefreshCurrentPage();
    }
}
