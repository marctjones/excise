using Excise.Core.Primitives;
using Microsoft.Extensions.Logging;
using Excise.Avalonia.Controls;
using Excise.App.Models;
using Excise.Core.Document;
using Excise.App.Services;
using Excise.App.Services.Host;
using ReactiveUI;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Reactive;
using System.Threading;
using System.Threading.Tasks;
using PdfCoreDocument = Excise.Core.Document.PdfDocument;

using Excise.Core.Text;
using Excise.Core.Encryption;
using Excise.Core.Signatures;

namespace Excise.App.ViewModels;

internal partial class MainWindowViewModel : ViewModelBase, IDisposable, IPageImageExportHost, IPageImageCopyHost, ITextCopyHost
{
    internal const int DefaultViewerRenderDpi = 120;

    internal readonly ILogger<MainWindowViewModel> _logger;
    internal readonly PdfDocumentService _documentService;
    private RedactedCopyDialogFormatter _redactedCopyDialogFormatter;
    private RedactionWorkflowService _redactionWorkflowService;
    private PdfTextExtractionService _textExtractionService;
    private AnnotationWorkflowService _annotationWorkflow;
    internal FilenameSuggestionService _filenameSuggestionService;
    internal ToastService _toastService;
    internal IUserDialogService _dialogService;
    internal DocumentAcquirer _documentAcquirer;
    internal DocumentTextIndexSession _textIndexSession;
    private ReleasedMemoryReclaimer _memoryReclaimer;

    // Host and persistence adapters (#1500 step 1 and 2). Before these, every
    // picker call built its own Avalonia FilePicker*Options and resolved its
    // own storage provider, and the view model read
    // Application.Current.ApplicationLifetime and wrote window.json/zoom.txt
    // through statics. One owner each, injected, each with an in-memory fake.
    internal IFilePicker _filePicker;
    internal IWindowHost _windowHost;
    internal IDialogPresenter _dialogs;
    private readonly IUiThread _uiThread = AvaloniaUiThread.Instance;
    internal ISettingsStore _settingsStore;
    internal RecentFilesList _recentFilesList;
    private readonly Services.Recovery.UnsavedWorkList? _unsavedWork;

    // State managers
    public DocumentStateManager FileState { get; } = new();

    /// <summary>The open document's lifecycle; features clear their state on <see cref="DocumentLifecycle.Closing"/> (#2381).</summary>
    internal DocumentLifecycle Lifecycle { get; } = new();

    /// <summary>The write behind Save and Save As; features with pending edits take part (#2381).</summary>
    internal DocumentSaver _saver;
    public RedactionWorkflowManager RedactionWorkflow { get; } = new();

    /// <summary>
    /// Toast notification service for displaying error/info messages.
    /// </summary>
    public ToastService ToastService => _toastService;

    public DocumentOpenTiming? LastDocumentOpenTiming
    {
        get => _lastDocumentOpenTiming;
        internal set => this.RaiseAndSetIfChanged(ref _lastDocumentOpenTiming, value);
    }

    internal string _currentFilePath = string.Empty;
    private PdfCoreDocument? _pdfCoreDocument;
    private Excise.Core.Text.ReadingOrderStrategy _readingOrderStrategy =
        Excise.Core.Text.ReadingOrderStrategy.ColumnAware;
    private Excise.Core.Text.WhitespaceMode _whitespaceMode =
        Excise.Core.Text.WhitespaceMode.Smart;
    private RedactionPreferences _redactionPreferences = new();
    private PdfPageRect? _currentRedactionPageArea;
    // Tracked by MainWindow's window-level GotFocus handler (#1888): the ViewModel
    // owns no reference to the focused control, only whether cutting from it is possible.
    private bool _canCutFocusedText;
    private PdfPageRect? _currentTextSelectionPageArea;
    private string _selectedText = string.Empty;
    private ObservableCollection<PdfPageRect> _currentPageSearchHighlights = new();
    private string _operationStatus = string.Empty;
    private readonly DocumentViewportSession _viewportSession = new();
    internal ThumbnailSidebarSession _thumbnailSession;
    internal Services.DocumentTextIndex? TextIndex => _textIndexSession.Current;

    private bool _areAnnotationsVisible = true;
    private bool _areCommentAnnotationsVisible = true;
    private bool _areFieldAndLinkAnnotationsVisible = true;
    private bool _isAnnotationAuditModeEnabled;
    private bool _isExtendedContentViewEnabled;
    private bool _areFormFieldsHighlighted;
    private DocumentOpenTiming? _lastDocumentOpenTiming;
    private long _renderVersion;
    private long _documentMutationVersion;

    internal MainWindowViewModel(
        ILogger<MainWindowViewModel> logger,
        PdfDocumentService documentService,
        RedactedCopyDialogFormatter redactedCopyDialogFormatter,
        RedactionWorkflowService redactionWorkflowService,
        PdfTextExtractionService textExtractionService,
        DocumentSearchSession searchSession,
        DocumentTextIndexSession textIndexSession,
        FilenameSuggestionService filenameSuggestionService,
        ToastService toastService,
        IUserDialogService dialogService,
        SignatureVerificationWorkflowService signatureWorkflowService,
        PageOrganizationWorkflowService pageOrganizationWorkflow,
        DocumentImageExportWorkflowService imageExportWorkflow,
        AnnotationWorkflowService annotationWorkflow,
        ReleasedMemoryReclaimer memoryReclaimer,
        Services.Printing.DocumentPrintWorkflowService printWorkflow,
        IFilePicker filePicker,
        IWindowHost windowHost,
        ITextClipboard clipboard,
        IImageClipboard imageClipboard,
        IAnnotationClipboard annotationClipboard,
        ISettingsStore settingsStore,
        RecentFilesList recentFilesList,
        BookmarkStore bookmarkStore,
        SignatureStore signatureStore,
        IInstalledCertificates installedCertificates,
        KnownCertificates knownCertificates,
        IDialogPresenter dialogPresenter,
        Services.Recovery.UnsavedWorkList? unsavedWork = null)
    {
        _logger = logger;
        _unsavedWork = unsavedWork;
        _documentService = documentService;
        History = new HistoryActions(this);
        DocumentOpen = new DocumentOpenActions(this);
        Bates = new BatesActions(this);
        Sidebar = new SidebarActions(this);
        WindowShortcuts = new WindowShortcutActions(this);
        DocumentSave = new DocumentSaveActions(this);
        ClipboardEdit = new ClipboardEditActions(this);
        Preferences = new PreferencesActions(this);
        ConstructSearchAndReview(
            redactedCopyDialogFormatter, redactionWorkflowService, textExtractionService,
            searchSession, textIndexSession, filenameSuggestionService, toastService, dialogService);
        RedactionReview = new RedactionReviewViewModel(
            _logger, Search, RedactionWorkflow, _toastService, this, Lifecycle, _uiThread);
        RedactionReview.PropertyChanged += OnRedactionReviewPropertyChanged;
        ConstructEditingOwners(
            annotationWorkflow, memoryReclaimer, filePicker, annotationClipboard);
        ConstructHostOwners(
            windowHost, clipboard, imageClipboard, settingsStore, recentFilesList, bookmarkStore,
            signatureStore, installedCertificates, knownCertificates, dialogPresenter,
            signatureWorkflowService, pageOrganizationWorkflow, imageExportWorkflow, printWorkflow);
        WireDocumentReactions();
        InitializeSession(); // #2814: session state before recovery, which asks the host
        InitializeCommands();
        InitializeRecovery(); // #2664
        _logger.LogInformation("MainWindowViewModel initialized");
        Navigation.LoadZoomPreference(); // Issue #32: Persist zoom level
        _logger.LogDebug("MainWindowViewModel initialization complete");
    }

    [MemberNotNull(
        nameof(_redactedCopyDialogFormatter), nameof(_redactionWorkflowService), nameof(_textExtractionService),
        nameof(Search), nameof(HiddenText), nameof(TypewriterStyle), nameof(Scripting), nameof(_textIndexSession),
        nameof(_filenameSuggestionService), nameof(_toastService), nameof(Typewriter), nameof(XfaNotice),
        nameof(Permissions), nameof(_dialogService), nameof(_documentAcquirer),
        nameof(UnsavedChanges))]
    private void ConstructSearchAndReview(
        RedactedCopyDialogFormatter redactedCopyDialogFormatter,
        RedactionWorkflowService redactionWorkflowService,
        PdfTextExtractionService textExtractionService,
        DocumentSearchSession searchSession,
        DocumentTextIndexSession textIndexSession,
        FilenameSuggestionService filenameSuggestionService,
        ToastService toastService,
        IUserDialogService dialogService)
    {
        _redactedCopyDialogFormatter = redactedCopyDialogFormatter;
        _redactionWorkflowService = redactionWorkflowService;
        _textExtractionService = textExtractionService;
        Search = new DocumentSearchViewModel(searchSession, _logger, this, _uiThread);
        Search.PropertyChanged += OnSearchPropertyChanged;
        HiddenText = new HiddenTextRevealViewModel(_logger, this, _uiThread);
        HiddenText.PropertyChanged += OnHiddenTextPropertyChanged;
        TypewriterStyle = new TypewriterStyleInspector(this);
        TypewriterStyle.PropertyChanged += OnTypewriterStylePropertyChanged;
        Scripting = new DocumentScriptingApi(
            _logger, _documentService, _redactionWorkflowService, _textExtractionService,
            FileState, RedactionWorkflow, this);
        _textIndexSession = textIndexSession;
        _filenameSuggestionService = filenameSuggestionService;
        _toastService = toastService;
        // #2381: the window's own document state first, then each feature's, in this order.
        Lifecycle.Closing += (_, _) =>
        {
            RedactionWorkflow.Reset();
            _history.Clear();
            SignatureNotice!.Clear(); // #2558
        };
        Typewriter = new TypewriterActions(_logger, _toastService, _history, FileState, TypewriterStyle, this, Lifecycle);
        Typewriter.PropertyChanged += OnTypewriterPropertyChanged;
        XfaNotice = new XfaNoticeViewModel(_logger, _documentService, _toastService, this, Lifecycle);
        XfaNotice.PropertyChanged += OnXfaNoticePropertyChanged;
        Permissions = new DocumentPermissionGate(_logger, _documentService, _toastService, this);
        Permissions.PropertyChanged += OnPermissionsPropertyChanged;
        // #2088: pending marks are redactions under review, so they force the extended view.
        RedactionWorkflow.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(RedactionWorkflowManager.HasPendingRedactions))
                this.RaisePropertyChanged(nameof(ShowsExtendedOptionalContent));
            else if (e.PropertyName == nameof(RedactionWorkflowManager.HasGroups))
                RaiseTaskPanel();
        };
        _dialogService = dialogService;
        _documentAcquirer = new DocumentAcquirer(_documentService, _dialogService);
        UnsavedChanges = new UnsavedChangesGuard(_logger, _dialogService, FileState, this);
    }

    [MemberNotNull(
        nameof(_annotationWorkflow), nameof(_thumbnailSession), nameof(PageSelection), nameof(EditingState),
        nameof(_memoryReclaimer), nameof(_filePicker), nameof(OutgoingCopies), nameof(Security),
        nameof(AttachmentsPane), nameof(FormFields), nameof(AnnotationTools), nameof(StickyNotes),
        nameof(_saver), nameof(Annotations), nameof(AnnotationSelection), nameof(Placing))]
    private void ConstructEditingOwners(
        AnnotationWorkflowService annotationWorkflow,
        ReleasedMemoryReclaimer memoryReclaimer,
        IFilePicker filePicker,
        IAnnotationClipboard annotationClipboard)
    {
        _annotationWorkflow = annotationWorkflow;
        _thumbnailSession = new ThumbnailSidebarSession(_logger, _uiThread);
        PageSelection = new PageSelection(_thumbnailSession.Items);
        EditingState = new EditingStateIndicators(RedactionWorkflow, FileState, () => IsDocumentLoaded);
        EditingState.PropertyChanged += OnEditingStatePropertyChanged;
        PageSelection.Changed += (_, _) => RaiseSelectedPagePropertiesChanged();
        _memoryReclaimer = memoryReclaimer ?? throw new ArgumentNullException(nameof(memoryReclaimer));
        // #2384: background work on a document reports to the reclaimer.
        _thumbnailSession.WorkTracker = _memoryReclaimer;
        _textIndexSession.WorkTracker = _memoryReclaimer;
        _filePicker = filePicker ?? throw new ArgumentNullException(nameof(filePicker));
        OutgoingCopies = new OutgoingCopyActions(
            _logger, _documentService, _redactionWorkflowService, RedactionWorkflow, _dialogService,
            _redactedCopyDialogFormatter, this);
        Security = new DocumentSecurityActions(
            _logger, _documentService, _filePicker, _dialogService, _toastService, OutgoingCopies, this);
        AttachmentsPane = new DocumentAttachmentsViewModel(
            _logger, _documentService, _filePicker, _toastService, FileState, _history, this, Lifecycle);
        AttachmentsPane.PropertyChanged += OnAttachmentsPanePropertyChanged;
        FormFields = new FormFieldActions(
            _logger, _documentService, _filePicker, _toastService, FileState, _history, OutgoingCopies, this, Lifecycle);
        FormFields.PropertyChanged += OnFormFieldsPropertyChanged;
        AnnotationTools = new AnnotationToolModes(this);
        AnnotationTools.PropertyChanged += OnAnnotationToolsPropertyChanged;
        StickyNotes = new StickyNoteActions(
            _logger, _documentService, _annotationWorkflow, _toastService, _history, this);
        StickyNotes.PropertyChanged += OnStickyNotesPropertyChanged;
        // #2381: an open note's text first, then the typed text, as before (#1788, #1989).
        _saver = new DocumentSaver(_documentService, _logger);
        _saver.Register(StickyNotes);
        Annotations = new AnnotationActions(
            _logger, _documentService, _annotationWorkflow, _filePicker, _dialogService, _toastService, _history, this);
        Annotations.PropertyChanged += OnAnnotationsPropertyChanged;
        // #2455: a text box still being typed is written before the typed text is flattened.
        _saver.Register(Annotations);
        AnnotationSelection = new AnnotationSelectionActions(
            _logger, _documentService, Annotations,
            annotationClipboard ?? throw new ArgumentNullException(nameof(annotationClipboard)),
            _toastService, _history, this, this);
        AnnotationSelection.PropertyChanged += (_, _) => RaiseAnnotationSelection();
        Placing = new PlacementActions(_documentService, Lifecycle);
        Placing.PropertyChanged += OnPlacingPropertyChanged;
        _saver.Register(Placing);
        _saver.Register(Typewriter);
    }

    [MemberNotNull(
        nameof(_windowHost), nameof(_dialogs), nameof(Signatures), nameof(QuickMarks), nameof(_settingsStore),
        nameof(Certificates), nameof(SignatureNotice), nameof(CertificateSigning), nameof(_recentFilesList),
        nameof(Printing), nameof(PageImageExport), nameof(PageImageCopy), nameof(Links), nameof(Help),
        nameof(CopyHistory), nameof(TextCopy), nameof(CommentsPane), nameof(HiddenContent),
        nameof(AnnotationInventory), nameof(Navigation), nameof(BookmarksPane), nameof(PageOrganization),
        nameof(PageCrop), nameof(PictureDrop), nameof(FocusPageBoxCommand), nameof(AttachedInvoice))]
    private void ConstructHostOwners(
        IWindowHost windowHost,
        ITextClipboard clipboard,
        IImageClipboard imageClipboard,
        ISettingsStore settingsStore,
        RecentFilesList recentFilesList,
        BookmarkStore bookmarkStore,
        SignatureStore signatureStore,
        IInstalledCertificates installedCertificates,
        KnownCertificates knownCertificates,
        IDialogPresenter dialogPresenter,
        SignatureVerificationWorkflowService signatureWorkflowService,
        PageOrganizationWorkflowService pageOrganizationWorkflow,
        DocumentImageExportWorkflowService imageExportWorkflow,
        Services.Printing.DocumentPrintWorkflowService printWorkflow)
    {
        _windowHost = windowHost ?? throw new ArgumentNullException(nameof(windowHost));
        _dialogs = dialogPresenter ?? throw new ArgumentNullException(nameof(dialogPresenter));
        ArgumentNullException.ThrowIfNull(signatureStore);
        Signatures = new SignatureActions(
            _logger, _documentService, signatureStore, _filePicker, _dialogs, _toastService, _history, this, this);
        QuickMarks = new QuickMarkActions(_logger, _documentService, _toastService, this, this);
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        Certificates = new CertificateActions(
            _logger, knownCertificates ?? throw new ArgumentNullException(nameof(knownCertificates)),
            installedCertificates ?? throw new ArgumentNullException(nameof(installedCertificates)),
            _filePicker, _dialogs, clipboard ?? throw new ArgumentNullException(nameof(clipboard)), _settingsStore);
        SignatureNotice = new SignatureNoticeViewModel(
            _logger, _documentService, signatureWorkflowService, _dialogs, _toastService, Certificates.TrustAsync, this);
        SignatureNotice.PropertyChanged += OnSignatureNoticePropertyChanged;
        CertificateSigning = new CertificateSigningActions(
            _logger, _documentService, signatureWorkflowService, signatureStore,
            installedCertificates,
            _filePicker, _dialogs, _dialogService, _toastService, _settingsStore, FileState, SignatureNotice,
            Signatures.MakePictureAsync, Certificates, this);
        _recentFilesList = recentFilesList ?? throw new ArgumentNullException(nameof(recentFilesList));
        Printing = new PrintActions(
            _logger, _documentService, printWorkflow ?? throw new ArgumentNullException(nameof(printWorkflow)),
            _dialogService, _toastService, _windowHost,
            _filePicker, Permissions, RedactionWorkflow, OutgoingCopies, this);
        Printing.PropertyChanged += OnPrintingPropertyChanged;
        PageImageExport = new PageImageExportActions(
            _logger, _documentService, imageExportWorkflow, _filePicker, Permissions, OutgoingCopies,
            _dialogService, _toastService, this);
        PageImageCopy = new PageImageCopyActions(
            _logger, _documentService, imageClipboard ?? throw new ArgumentNullException(nameof(imageClipboard)),
            Permissions, OutgoingCopies, _toastService, this);
        Links = new LinkActions(_logger, _dialogService);
        Links.PropertyChanged += (_, _) => this.RaisePropertyChanged(nameof(StatusBarText));
        Help = new HelpActions(_logger, _dialogs);
        CopyHistory = new CopyHistoryViewModel(Lifecycle, entry => TextCopy!.CopyAgainAsync(entry));
        TextCopy = new TextCopyActions(
            _logger, _documentService, _textExtractionService,
            clipboard, _toastService, Permissions, CopyHistory, this);
        CommentsPane = new CommentsPaneViewModel(
            _logger, _documentService, _annotationWorkflow, clipboard, _toastService, this, Lifecycle);
        CommentsPane.PropertyChanged += OnCommentsPanePropertyChanged;
        HiddenContent = new HiddenContentPaneViewModel(
            _logger, _documentService, OutgoingCopies, _filePicker, _dialogService, _toastService, this, Lifecycle, _uiThread);
        HiddenContent.PropertyChanged += OnHiddenContentPropertyChanged;
        AttachedInvoice = new AttachedInvoiceActions(_logger, _documentService, _dialogs, DocumentWork, Lifecycle);
        AttachedInvoice.PropertyChanged += (_, _) => this.RaisePropertyChanged(nameof(CanShowInvoiceData));
        AnnotationInventory = new AnnotationInventory(_documentService, CommentsPane);
        AnnotationInventory.PropertyChanged += (_, e) => this.RaisePropertyChanged(e.PropertyName switch
        {
            nameof(AnnotationInventory.RedactMarkCount) => nameof(RedactAnnotationCount),
            nameof(AnnotationInventory.HasSignaturePictures) => nameof(CanSaveFlattenedCopy),
            _ => nameof(RedactAnnotationNotice),
        });
        Navigation = new PageNavigationViewModel(_viewportSession, _settingsStore, _logger, this);
        Navigation.PropertyChanged += OnNavigationPropertyChanged;
        BookmarksPane = new BookmarksPaneViewModel(bookmarkStore, _toastService, this, Lifecycle);
        BookmarksPane.PropertyChanged += OnBookmarksPanePropertyChanged;
        PageOrganization = new PageOrganizationViewModel(
            _logger, _documentService, pageOrganizationWorkflow, _dialogService, _toastService, _history, OutgoingCopies, this);
        PageCrop = new PageCropActions(_logger, _documentService, _toastService, _history, this);
        PictureDrop = new PictureDropActions(_logger, _documentService, _annotationWorkflow, Signatures, _toastService, _history, this, this, this);
        FocusPageBoxCommand = ReactiveCommand.Create(FocusPageBox);
    }

    private void WireDocumentReactions()
    {
        Lifecycle.Closing += (_, _) => WithdrawHiddenContentPane();
        // An edit makes the list out of date.
        FileState.PropertyChanged += (_, _) => HiddenContent.DocumentMayHaveChanged();
        _history.Changed += (_, _) => HiddenContent.DocumentMayHaveChanged();
        PropertyChanged += RefreshPageBoxWithDocumentState; // #2315
        _documentService.DocumentReleased += OnDocumentReleased;
        RedactionWorkflow.PageIdentityProvider = pageNumber =>
            _documentService.GetCurrentDocument() is { } open && pageNumber >= 1 && pageNumber <= open.PageCount
                ? open.Pages[pageNumber - 1].Dictionary
                : null;
        PropertyChanged += RaiseContentPermissionsWithDocumentState;
        PropertyChanged += RaiseCanCopyTextWithItsInputs; // #2320
        PropertyChanged += RaisePageCommandStateWithItsInputs; // #2411
        PropertyChanged += RaiseSidebarWithDocumentState; // #2452
        PropertyChanged += RaiseWindowTitleWithDocumentState;
        PropertyChanged += RaiseEditingStateWithDocumentState; // #1989
        RedactionWorkflow.PropertyChanged += OnRedactionWorkflowCountChanged; // #1989
    }

    // Properties
    public ObservableCollection<PageThumbnail> PageThumbnails => _thumbnailSession.Items;

    /// <summary>The thumbnails marked for a page command, and the one showing the current page.</summary>
    internal PageSelection PageSelection { get; private set; }

    public int SelectedPageCount => PageSelection.Count;
    public bool HasSelectedPages => SelectedPageCount > 0;
    public bool CanRemoveSelectedPages => HasSelectedPages && SelectedPageCount < TotalPages;
    public bool CanMoveSelectedPagesEarlier => PageSelection.Indices.Any(i => i > 0);
    public bool CanMoveSelectedPagesLater => PageSelection.Indices.Any(i => i < TotalPages - 1);

    /// <inheritdoc cref="PageSelection.Summary"/>
    public string PageSelectionSummary => PageSelection.Summary;

    /// <inheritdoc cref="PageSelection.CommandTarget"/>
    public string PageCommandTarget => PageSelection.CommandTarget;

    /// <summary>Remove Pages is enabled while at least one page would remain (#2411).</summary>
    public bool CanRemovePages => IsDocumentLoaded && (HasSelectedPages ? CanRemoveSelectedPages : TotalPages > 1);

    /// <summary>
    /// Move Pages Earlier: a selected page can move, or (no selection) the page the command acts on
    /// is not the first (#2441).
    /// </summary>
    public bool CanMovePagesEarlier => IsDocumentLoaded
        && (HasSelectedPages ? CanMoveSelectedPagesEarlier : CommandTargetPageIndex > 0);

    /// <summary>
    /// Move Pages Later: a selected page can move, or (no selection) the page the command acts on
    /// is not the last (#2441).
    /// </summary>
    public bool CanMovePagesLater => IsDocumentLoaded
        && (HasSelectedPages ? CanMoveSelectedPagesLater : CommandTargetPageIndex < TotalPages - 1);

    /// <summary>Move Pages To (#2597): at least one page stays put for the others to move past.</summary>
    public bool CanMovePagesTo => IsDocumentLoaded && Math.Max(1, SelectedPageCount) < TotalPages;

    /// <inheritdoc cref="PageSelection.Click"/>
    internal bool SelectThumbnail(int pageIndex, bool toggle, bool extend) =>
        PageSelection.Click(pageIndex, toggle, extend, CurrentPageIndex);

    /// <summary>
    /// A click or key on a thumbnail (#2472): select by <see cref="PageSelection.Click"/>'s rules,
    /// and go to the page when they say a plain click does.
    /// </summary>
    internal void ActivateThumbnail(int pageIndex, bool toggle, bool extend)
    {
        if (SelectThumbnail(pageIndex, toggle, extend))
            Navigation.GoToPage(pageIndex);
    }

    /// <inheritdoc cref="PageSelection.ContextClick"/>
    internal void SelectThumbnailForContextMenu(int pageIndex) => PageSelection.ContextClick(pageIndex);

    /// <summary>
    /// Top-level outline nodes (PDF table of contents). Empty when the
    /// document has no /Outlines entry. Each node carries its own children
    /// for nested chapters/sections; the View binds via TreeView.
    /// </summary>
    public ObservableCollection<Models.OutlineNode> OutlineNodes { get; } = new();

    /// <summary>True when the loaded document has at least one outline entry.</summary>
    public bool HasOutline => OutlineNodes.Count > 0;

    private Models.OutlineNode? _selectedOutlineNode;
    /// <summary>
    /// Bound to the outline TreeView's <c>SelectedItem</c>. Setting
    /// this — i.e. the user clicking an outline row — navigates the viewer
    /// to the node's destination page.
    /// </summary>
    public Models.OutlineNode? SelectedOutlineNode
    {
        get => _selectedOutlineNode;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedOutlineNode, value);
            if (value != null) JumpToOutline(value);
        }
    }

    public PdfCoreDocument? PdfCoreDocument
    {
        get => _pdfCoreDocument;
        set => this.RaiseAndSetIfChanged(ref _pdfCoreDocument, value);
    }

    public PdfViewMode ViewMode
    {
        get => _viewportSession.ViewMode;
        set
        {
            if (ViewMode == value)
                return;

            this.RaisePropertyChanging(nameof(ViewMode));
            _viewportSession.SetViewMode(value);
            this.RaisePropertyChanged(nameof(ViewMode));
            if (value == PdfViewMode.Continuous)
            {
                // Text selection survives the switch to continuous (#815): it now
                // works in the reading view. The draw/edit tools, and an armed
                // markup, still do not.
                if (IsEditingTool(_activeTool)) SetActiveTool(ActiveTool.None);
                if (IsMarkupAnnotationMode) IsMarkupAnnotationMode = false;
            }

            this.RaisePropertyChanged(nameof(IsContinuousView));
            this.RaisePropertyChanged(nameof(CurrentModeText));
            // #2313: leaving or entering the continuous view changes how many pages a fit must hold.
            if (IsTwoPageView)
                Navigation?.ReapplyFitModeIfNeeded();
        }
    }

    public bool IsContinuousView => ViewMode == PdfViewMode.Continuous;

    /// <summary>
    /// Reading-order strategy for text selection/copy (#774), bound two-way to
    /// the viewer control's <c>ReadingOrderStrategy</c>. Persisted with the
    /// window settings via <see cref="ApplyReadingOrderStrategyPreference"/>.
    /// Default is <see cref="Excise.Core.Text.ReadingOrderStrategy.ColumnAware"/>.
    /// </summary>
    public Excise.Core.Text.ReadingOrderStrategy ReadingOrderStrategy
    {
        get => _readingOrderStrategy;
        set => this.RaiseAndSetIfChanged(ref _readingOrderStrategy, value);
    }

    /// <summary>Apply a persisted reading-order strategy on startup (#774).</summary>
    public void ApplyReadingOrderStrategyPreference(Excise.Core.Text.ReadingOrderStrategy strategy)
    {
        ReadingOrderStrategy = strategy;
    }

    /// <summary>
    /// Copied-text whitespace mode, bound two-way to the viewer control's
    /// <c>WhitespaceMode</c>. Persisted with the window settings. Default is
    /// paragraph/list-aware <see cref="Excise.Core.Text.WhitespaceMode.Smart"/>.
    /// </summary>
    public Excise.Core.Text.WhitespaceMode WhitespaceMode
    {
        get => _whitespaceMode;
        set => this.RaiseAndSetIfChanged(ref _whitespaceMode, value);
    }

    /// <summary>Apply a persisted whitespace mode on startup.</summary>
    public void ApplyWhitespaceModePreference(Excise.Core.Text.WhitespaceMode mode)
    {
        WhitespaceMode = mode;
    }

    /// <summary>
    /// The user's redaction preferences (#1840): committed by replacing the
    /// record, never by editing one in place (the Preferences dialog edits its
    /// own copy). <see cref="RedactionPreferences.ToOptions"/> turns them into
    /// the engine's options.
    /// </summary>
    public RedactionPreferences RedactionPreferences
    {
        get => _redactionPreferences;
        set => this.RaiseAndSetIfChanged(ref _redactionPreferences, value);
    }

    public bool ContinuousScrollPreference => _viewportSession.ContinuousScrollPreference;

    public void ApplyContinuousScrollPreference(bool enabled)
    {
        if (ContinuousScrollPreference != enabled)
        {
            this.RaisePropertyChanging(nameof(ContinuousScrollPreference));
            _viewportSession.SetContinuousScrollPreference(enabled);
            this.RaisePropertyChanged(nameof(ContinuousScrollPreference));
        }

        ViewMode = enabled ? PdfViewMode.Continuous : PdfViewMode.SinglePage;
    }

    /// <summary>
    /// True while a draw/edit mode owns the viewport. These modes are single-page
    /// only, so each one forces <see cref="PdfViewMode.SinglePage"/> on entry.
    /// Text selection is excluded (#815): it now works in the continuous reading
    /// view, so it neither forces single-page nor blocks restoring continuous.
    /// </summary>
    private bool IsEditingModeActive => IsEditingTool(_activeTool);

    /// <summary>
    /// Re-applies the saved continuous-scroll preference once the last editing mode
    /// turns off. Without this the preference is a one-way valve: entering redaction
    /// (or select-text / forms / typewriter) forces single-page, and leaving it would
    /// strand the session in single-page for the rest of its life even though the
    /// user's saved preference — and the state we persist on close — still says
    /// continuous. Every editing-mode setter calls this on exit.
    /// </summary>
    private void RestoreViewModeFromPreference()
    {
        if (!ContinuousScrollPreference || IsEditingModeActive)
            return;

        ViewMode = PdfViewMode.Continuous;
    }

    public long RenderVersion
    {
        get => _renderVersion;
        private set => this.RaiseAndSetIfChanged(ref _renderVersion, value);
    }

    public int CurrentPage => Navigation.CurrentPage; // 1-based for PdfViewerControl

    public int CurrentPageIndex
    {
        get => Navigation.CurrentPageIndex;
        set => Navigation.CurrentPageIndex = value;
    }

    void IPageNavigationHost.OnCurrentPageIndexChanging() =>
        this.RaisePropertyChanging(nameof(CurrentPageIndex));

    void IPageNavigationHost.OnCurrentPageIndexChanged()
    {
        this.RaisePropertyChanged(nameof(CurrentPageIndex));
        RefreshCurrentPageBindings();
        BookmarksPane.RaiseCurrentPageChanged();
        // #1565: turning a page is the reader working; the thumbnail
        // pre-warm must not render 126 pages underneath them.
        _thumbnailSession.NotifyActivity();
    }

    void IPageNavigationHost.OnZoomLevelChanged()
    {
        this.RaisePropertyChanged(nameof(ZoomLevel));
        // #1565: a zoom change re-renders the page; the pre-warm waits again.
        _thumbnailSession.NotifyActivity();
    }

    /// <summary>
    /// Publishes state derived from the current page after a real navigation or
    /// after the backing document changed without changing the page number.
    /// Same-page viewer feedback must not call this: it is not a transition and
    /// clearing selection in that path loses user state.
    /// </summary>
    internal void RefreshCurrentPageBindings()
    {
        this.RaisePropertyChanged(nameof(DisplayPageNumber));
        // CurrentPage is computed (CurrentPageIndex + 1) and bound to
        // PdfViewerControl.CurrentPage in MainWindow.axaml. Without this
        // notification, thumbnail clicks updated the index but the viewer
        // stayed on the previous page.
        this.RaisePropertyChanged(nameof(CurrentPage));
        this.RaisePropertyChanged(nameof(CurrentPageFormFields));
        UpdateThumbnailSelection();
        UpdateSearchHighlights(); // Update highlights when page changes (fixes #310)
        HiddenText.RefreshHiddenTextHighlights();
        ClearCurrentTextSelection();
    }

    public int TotalPages => _documentService.PageCount;

    /// <summary>The open document's unapplied <c>/Redact</c> marks (#1021) and its comments (#2372).</summary>
    internal AnnotationInventory AnnotationInventory { get; private set; }

    /// <inheritdoc cref="AnnotationInventory.RedactMarkCount"/>
    public int RedactAnnotationCount => AnnotationInventory.RedactMarkCount;

    /// <inheritdoc cref="AnnotationInventory.RedactMarkNotice"/>
    public string? RedactAnnotationNotice => AnnotationInventory.RedactMarkNotice;

    internal void RefreshAnnotationInventory() => AnnotationInventory.Refresh();


    public int DisplayPageNumber => Navigation.DisplayPageNumber;

    /// <summary>
    /// Context-aware text for Save button.
    /// Shows "Save Redacted Version" when working on original file with changes.
    /// Shows "Save" otherwise.
    /// </summary>
    public string SaveButtonText => FileState.GetSaveButtonText();

    /// <summary>
    /// Status bar text showing pending redaction count and file type.
    /// Updates dynamically as user marks/applies redactions. Link-hover
    /// target (#625) takes priority when present — it's transient,
    /// pointer-driven feedback the user is actively looking at, same as a
    /// browser's status-bar link preview.
    /// </summary>
    public string StatusBarText
    {
        get
        {
            if (Links.HoveredLinkTarget is { Length: > 0 } link)
                return link;
            // Below the link, above the counts: hovering is a deliberate act
            // and should win over ambient state, but a Link already owns the
            // pointer when both are under it (the viewer suppresses the
            // annotation hover in that case, so this is belt and braces).
            if (Links.HoveredAnnotationInfo is { Length: > 0 } annotation)
                return annotation;
            // #1989: marks, unsaved edits, the saved output and a failed save have their own
            // indicators beside this line, which never give way to a hover. This line no
            // longer guesses "Redacted version" from a file name.
            return IsDocumentLoaded ? "Ready" : FileState.FileType;
        }
    }

    /// <summary>
    /// The right sidebar is for transient task panels only (#2452): search results while the find
    /// bar is open, pending redaction marks in redaction mode. It shows only while one has a job.
    /// </summary>
    public bool IsRightSidebarVisible => ShowRightModePanel;

    /// <summary>The one-at-a-time task panel in the right sidebar has something to show.</summary>
    public bool ShowRightModePanel => ShowSearchResultsPanel || ShowPendingRedactionsPanel;

    public double ZoomLevel
    {
        get => Navigation.ZoomLevel;
        set => Navigation.ZoomLevel = value;
    }


    /// <summary>
    /// Whether the page's annotations are drawn. Default true, which is what
    /// every conforming viewer does (§12.5) and what five of the six reference
    /// renderers do by default.
    ///
    /// Off is not a fidelity setting — it answers a different question: what is
    /// IN the page content stream, versus what is overlaid on top of it. That
    /// distinction is the whole point for a redaction tool, because a FreeText
    /// annotation looks like page content and is not, and a Widget's value is
    /// real text living outside the content stream entirely.
    /// </summary>
    public bool AreAnnotationsVisible
    {
        get => _areAnnotationsVisible;
        set => this.RaiseAndSetIfChanged(ref _areAnnotationsVisible, value);
    }

    public void ToggleAnnotationsVisible() =>
        AreAnnotationsVisible = !AreAnnotationsVisible;

    /// <summary>
    /// Show COMMENT annotations — notes, FreeText, text markup, shapes, Ink,
    /// Stamp, FileAttachment, Caret (#1021).
    /// </summary>
    /// <remarks>
    /// Two groups rather than one switch or twenty-three: for a redaction tool
    /// the split that matters is "content I must decide about" against "review
    /// markup I may want out of the way". A field's VALUE is content; a
    /// reviewer's sticky note is not.
    /// </remarks>
    public bool AreCommentAnnotationsVisible
    {
        get => _areCommentAnnotationsVisible;
        set => this.RaiseAndSetIfChanged(ref _areCommentAnnotationsVisible, value);
    }

    public void ToggleCommentAnnotationsVisible() =>
        AreCommentAnnotationsVisible = !AreCommentAnnotationsVisible;

    /// <summary>Show form fields and links (#1021).</summary>
    public bool AreFieldAndLinkAnnotationsVisible
    {
        get => _areFieldAndLinkAnnotationsVisible;
        set => this.RaiseAndSetIfChanged(ref _areFieldAndLinkAnnotationsVisible, value);
    }

    public void ToggleFieldAndLinkAnnotationsVisible() =>
        AreFieldAndLinkAnnotationsVisible = !AreFieldAndLinkAnnotationsVisible;

    /// <summary>
    /// AUDIT MODE: reveal annotations that <c>/F</c> Hidden or NoView
    /// suppresses (§12.5.3).
    /// </summary>
    /// <remarks>
    /// ⚠️ OFF by default and deliberately NOT one of the visibility toggles: it
    /// renders what no conforming viewer shows. It exists because "there is
    /// something here the viewer is not showing you" is what a person redacting
    /// a document needs to know. It must never affect an export.
    /// </remarks>
    public bool IsAnnotationAuditModeEnabled
    {
        get => _isAnnotationAuditModeEnabled;
        set => this.RaiseAndSetIfChanged(ref _isAnnotationAuditModeEnabled, value);
    }

    public void ToggleAnnotationAuditMode() =>
        IsAnnotationAuditModeEnabled = !IsAnnotationAuditModeEnabled;

    /// <summary>
    /// View ▸ Show Extended Layer Content (#2088): the user's choice to paint optional
    /// content that any reading of a form XObject's unbalanced marked content paints.
    /// </summary>
    /// <remarks>
    /// OFF by default: the default view follows ISO 32000-2 §14.6, as Poppler and PDFium
    /// do. MuPDF and Ghostscript read the same file differently and paint more. The viewer
    /// is bound to <see cref="ShowsExtendedOptionalContent"/>, not to this.
    /// </remarks>
    public bool IsExtendedContentViewEnabled
    {
        get => _isExtendedContentViewEnabled;
        set
        {
            if (_isExtendedContentViewEnabled == value)
                return;
            this.RaiseAndSetIfChanged(ref _isExtendedContentViewEnabled, value);
            this.RaisePropertyChanged(nameof(ShowsExtendedOptionalContent));
        }
    }

    public void ToggleExtendedContentView() =>
        IsExtendedContentViewEnabled = !IsExtendedContentViewEnabled;

    /// <summary>
    /// What the viewer renders (#2088): the extended view when the user asked for it, and
    /// ALWAYS while redactions are being marked or reviewed, whatever the toggle says, so a
    /// reviewer never misses text another viewer would show a recipient. That is redaction
    /// mode, and also any pending mark: Redact Selection marks outside the mode, and marks
    /// outlive it until they are applied or cleared.
    /// </summary>
    public bool ShowsExtendedOptionalContent =>
        IsExtendedContentViewEnabled || IsRedactionMode || RedactionWorkflow.HasPendingRedactions;

    /// <summary>
    /// Tint fillable form fields — Acrobat's "Highlight Existing Fields".
    /// </summary>
    /// <remarks>
    /// ⚠️ OFF by default. Viewer chrome, not page content: a redaction tool must
    /// be able to show the page as it really is, and this must never reach an
    /// exported raster (#1005).
    /// </remarks>
    public bool AreFormFieldsHighlighted
    {
        get => _areFormFieldsHighlighted;
        set => this.RaiseAndSetIfChanged(ref _areFormFieldsHighlighted, value);
    }

    public void ToggleFormFieldHighlighting() =>
        AreFormFieldsHighlighted = !AreFormFieldsHighlighted;


    /// <summary>
    /// Click handler for an outline tree row. Jumps to the node's page
    /// (1-based) if the destination resolved during parse; no-op otherwise.
    /// Called when <see cref="SelectedOutlineNode"/> changes.
    /// </summary>
    public void JumpToOutline(Models.OutlineNode? node)
    {
        if (node == null)
        {
            _logger.LogDebug("JumpToOutline: null node");
            return;
        }
        if (node.PageNumber == null)
        {
            // #1205: log lines are read in terminals and log viewers, which
            // honour bidi controls exactly as a UI label does.
            _logger.LogInformation("JumpToOutline: '{Title}' has no resolvable page",
                UnicodeTextSafety.EscapeForDisplay(node.Title));
            return;
        }
        var idx = node.PageNumber.Value - 1;
        if (idx < 0 || idx >= TotalPages)
        {
            _logger.LogWarning("JumpToOutline: page {Page} out of range", node.PageNumber);
            return;
        }
        _logger.LogInformation("JumpToOutline: '{Title}' → page {Page}",
            UnicodeTextSafety.EscapeForDisplay(node.Title), node.PageNumber);
        Navigation.JumpTo(idx); // #2314: an outline entry is a jump Go Back returns from
    }

    public string DocumentName => string.IsNullOrEmpty(_currentFilePath)
        ? "No document open"
        : System.IO.Path.GetFileName(DocumentPath);

    /// <summary>
    /// Gets the text content of the currently displayed page via the text extraction service.
    /// Returns empty string if no document is loaded or extraction fails.
    /// Used for testing: verifies that redacted text has been removed from the PDF structure.
    /// </summary>
    public string CurrentPageText
    {
        get
        {
            if (_pdfCoreDocument == null || CurrentPageIndex < 0 || CurrentPageIndex >= TotalPages)
                return string.Empty;

            try
            {
                var text = _textExtractionService.ExtractTextFromPage(_currentFilePath, CurrentPageIndex);
                return text ?? string.Empty;
            }
            catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
            {
                _logger.LogWarning(ex, "Failed to extract text from page {PageIndex}", CurrentPageIndex);
                return string.Empty;
            }
        }
    }

    public bool IsRedactionMode
    {
        get => _activeTool == ActiveTool.Redaction;
        set => SetTool(ActiveTool.Redaction, value);
    }

    public ViewerRect CurrentRedactionArea
    {
        get => CurrentRedactionPageArea is { } area
            ? ToViewerRect(ToViewerRedactionArea(area))
            : default;
        set => CurrentRedactionPageArea = value.Width > 0 && value.Height > 0
            ? PdfPageRect.ViewerDips(
                Math.Max(CurrentPageIndex + 1, 1),
                value.X,
                value.Y,
                value.Width,
                value.Height,
                CurrentRedactionRenderDpi)
            : null;
    }

    public int CurrentRedactionRenderDpi
    {
        get => CurrentRedactionPageArea is { Space: PdfCoordinateSpace.ViewerDips } area
            ? (int)Math.Round(area.Dpi)
            : DefaultViewerRenderDpi;
        set
        {
            if (value <= 0)
                throw new ArgumentOutOfRangeException(nameof(value), "Render DPI must be positive.");

            if (_currentRedactionPageArea is { Space: PdfCoordinateSpace.ViewerDips } area)
            {
                SetCurrentRedactionPageArea(
                    PdfPageRect.ViewerDips(
                        area.PageNumber,
                        area.X,
                        area.Y,
                        area.Width,
                        area.Height,
                        value),
                    notifyCompatibilityProperties: true);
            }
        }
    }

    public PdfPageRect? CurrentRedactionPageArea
    {
        get => _currentRedactionPageArea;
        set => SetCurrentRedactionPageArea(value, notifyCompatibilityProperties: true);
    }

    private void SetCurrentRedactionPageArea(PdfPageRect? area, bool notifyCompatibilityProperties)
    {
        this.RaiseAndSetIfChanged(ref _currentRedactionPageArea, area);

        if (!notifyCompatibilityProperties)
            return;

        this.RaisePropertyChanged(nameof(CurrentRedactionArea));
        this.RaisePropertyChanged(nameof(CurrentRedactionRenderDpi));
    }

    private PdfPageRect ToViewerRedactionArea(PdfPageRect area)
    {
        if (area.Space == PdfCoordinateSpace.ViewerDips &&
            Math.Abs(area.Dpi - DefaultViewerRenderDpi) < 0.000001)
        {
            return area;
        }

        if (_pdfCoreDocument == null ||
            area.PageNumber < 1 ||
            area.PageNumber > _pdfCoreDocument.PageCount)
        {
            return area;
        }

        return PdfCoordinateMapper.ToViewerDips(
            _pdfCoreDocument.GetPage(area.PageNumber),
            area,
            DefaultViewerRenderDpi);
    }

    private static ViewerRect ToViewerRect(PdfPageRect area) =>
        new(area.X, area.Y, area.Width, area.Height);

    public bool IsTextSelectionMode
    {
        get => _activeTool == ActiveTool.TextSelection;
        set => SetTool(ActiveTool.TextSelection, value);
    }

    public PdfPageRect? CurrentTextSelectionPageArea
    {
        get => _currentTextSelectionPageArea;
        set
        {
            this.RaiseAndSetIfChanged(ref _currentTextSelectionPageArea, value);
            // The line rectangles describe the area they arrived with (#2009); a new area
            // starts without them until the viewer supplies its own.
            CurrentTextSelectionLineRectangles = Array.Empty<PdfRectangle>();
            _selectionSpansPages = false;
            this.RaisePropertyChanged(nameof(HasTextSelection));
            this.RaisePropertyChanged(nameof(HasCopyableSelection));
        }
    }

    /// <summary>
    /// The current text selection as one content-space rectangle per line run (#2009), set by
    /// the viewer after <see cref="CurrentTextSelectionPageArea"/>. Empty when the viewer gave
    /// none, in which case markup falls back to the area's single rectangle.
    /// </summary>
    public IReadOnlyList<PdfRectangle> CurrentTextSelectionLineRectangles { get; set; } = Array.Empty<PdfRectangle>();

    public string SelectedText
    {
        get => _selectedText;
        set
        {
            if (value != _selectedText) _formatSelection = null;
            this.RaiseAndSetIfChanged(ref _selectedText, value);
            this.RaisePropertyChanged(nameof(HasTextSelection));
            this.RaisePropertyChanged(nameof(HasCopyableSelection));
        }
    }

    /// <summary>Makes the formatted version of <see cref="SelectedText"/> (#2621); null when it has none.</summary>
    private Func<FormattedSelection>? _formatSelection;

    Func<FormattedSelection>? ITextCopyHost.FormatSelection => _formatSelection;

    /// <summary>
    /// The viewer's selection runs over more than one page (#2618), so it has text but no area:
    /// Copy works on it, and markup and redaction, which need one page's area, do not.
    /// </summary>
    private bool _selectionSpansPages;

    public bool HasTextSelection =>
        CurrentTextSelectionPageArea is { Width: > 0, Height: > 0 } &&
        !string.IsNullOrWhiteSpace(SelectedText);

    /// <summary>Selected text that Copy can take: on one page, or across several (#2618).</summary>
    public bool HasCopyableSelection =>
        HasTextSelection || (_selectionSpansPages && !string.IsNullOrWhiteSpace(SelectedText));

    /// <summary>
    /// Copy is available when text is selected, whichever tool selected it (#2320: a drag over
    /// text selects it with no tool active), or in the text-selection tool, where Copy with
    /// nothing selected copies the page's text. A selected annotation can be copied too (#2643),
    /// unless the keyboard is in a text box, whose own text Copy then takes.
    /// </summary>
    public bool CanCopyText =>
        IsDocumentLoaded && (IsTextSelectionMode || HasCopyableSelection || ActsOnSelectedAnnotation);

    private void RaisePageCommandStateWithItsInputs(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IsDocumentLoaded) or nameof(TotalPages))
            this.RaisePropertyChanged(nameof(CanRemovePages));
        if (e.PropertyName is nameof(IsDocumentLoaded) or nameof(PdfCoreDocument) or nameof(HasXfaRowSections))
        {
            this.RaisePropertyChanged(nameof(HasFormFields));
            this.RaisePropertyChanged(nameof(CanSaveFlattenedCopy));
        }
        // #2316: with no page to show, the window needs its menu and start screen back.
        if (e.PropertyName is nameof(IsDocumentLoaded) && !IsDocumentLoaded)
            IsFullScreen = false;
        // #2451: the status line was last computed mid-open, before the document counted as
        // loaded, and kept the file-state word "Original" for the whole session.
        if (e.PropertyName is nameof(IsDocumentLoaded) or nameof(DocumentName))
            this.RaisePropertyChanged(nameof(IsStartScreenVisible));
        if (e.PropertyName is nameof(IsDocumentLoaded))
        {
            this.RaisePropertyChanged(nameof(CanPaste)); // #2643: a page to paste on
            this.RaisePropertyChanged(nameof(StatusBarText));
            RedactionReview.RaiseCanStart();
        }
        if (e.PropertyName is nameof(CurrentModeText))
        {
            this.RaisePropertyChanged(nameof(IsViewModeShown));
            this.RaisePropertyChanged(nameof(ViewModeToolTip));
        }
        if (e.PropertyName is nameof(IsTwoPageView))
            this.RaisePropertyChanged(nameof(CurrentModeText));
        if (e.PropertyName is nameof(IsDocumentLoaded) or nameof(TotalPages) or nameof(CurrentPageIndex))
        {
            this.RaisePropertyChanged(nameof(CanMovePagesEarlier));
            this.RaisePropertyChanged(nameof(CanMovePagesLater));
            this.RaisePropertyChanged(nameof(CanMovePagesTo));
        }
    }

    private void RaiseCanCopyTextWithItsInputs(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IsDocumentLoaded) or nameof(IsTextSelectionMode) or nameof(HasCopyableSelection))
            this.RaisePropertyChanged(nameof(CanCopyText));
    }

    /// <inheritdoc cref="TextCopyActions.SetSelectedTextAndCopyAsync"/>
    public Task SetSelectedTextAndCopyAsync(string text) => TextCopy.SetSelectedTextAndCopyAsync(text);

    /// <summary>Copy, and the selection-drag copy, to the OS clipboard.</summary>
    internal TextCopyActions TextCopy { get; private set; }

    /// <summary>The Copy History pane (#2540); XAML binds to it directly.</summary>
    public CopyHistoryViewModel CopyHistory { get; private set; }

    string ITextCopyHost.SelectedText
    {
        get => SelectedText;
        set => SelectedText = value;
    }

    string ITextCopyHost.CurrentFilePath => _currentFilePath;

    int ITextCopyHost.CurrentPageIndex => CurrentPageIndex;

    public string OperationStatus
    {
        get => _operationStatus;
        set => this.RaiseAndSetIfChanged(ref _operationStatus, value);
    }

    /// <summary>The app's one recent-files list (#1551), shared by every window.</summary>
    public ObservableCollection<string> RecentFiles => _recentFilesList.Files;

    public bool HasRecentFiles => RecentFiles.Count > 0;

    /// <summary>
    /// File ▸ Recent Files: one entry per recent file (its name, the full path as the tooltip), or a
    /// disabled placeholder. Plain records the view templates (#2150); built fresh on every read.
    /// </summary>
    public ObservableCollection<MenuEntry> RecentFileMenuItems
    {
        get
        {
            var items = new ObservableCollection<MenuEntry>();

            if (RecentFiles.Count == 0)
            {
                // Show placeholder when no recent files
                items.Add(new MenuEntry("No recent files") { IsEnabled = false });
                return items;
            }

            var files = RecentFiles.ToList();
            var labels = Services.RecentFilesList.MenuLabels(files);
            for (var i = 0; i < files.Count; i++)
            {
                var filePath = files[i];
                items.Add(new MenuEntry(labels[i])
                {
                    Command = LoadRecentFileCommand,
                    CommandParameter = filePath,
                    ToolTip = filePath, // the full path
                });
            }
            return items;
        }
    }

    private bool _isStartScreenAllowed;

    /// <summary>
    /// No document is open and none is on its way (#2547). False until the window allows it, so
    /// launching with a PDF never spends time building a screen the page would replace.
    /// </summary>
    public bool IsStartScreenVisible =>
        _isStartScreenAllowed && !IsDocumentLoaded && string.IsNullOrEmpty(_currentFilePath);

    internal void AllowStartScreen()
    {
        _isStartScreenAllowed = true;
        this.RaisePropertyChanged(nameof(IsStartScreenVisible));
    }

    /// <summary>
    /// The start screen's recent files (#2547): the newest few, so the list fits a small window.
    /// Names and folders only; a preview would open every file at launch.
    /// </summary>
    public IReadOnlyList<RecentDocument> StartScreenFiles =>
        RecentFiles.Take(6).Select(RecentDocument.FromPath).ToList();

    // Viewport dimensions (set by the view for accurate zoom calculations); see PageNavigationViewModel.
    public double ViewportWidth
    {
        get => Navigation.ViewportWidth;
        set => Navigation.ViewportWidth = value;
    }

    public double ViewportHeight
    {
        get => Navigation.ViewportHeight;
        set => Navigation.ViewportHeight = value;
    }

    // Search highlight rectangles for current page. Stored in PDF content coordinates;
    // PdfViewerControl converts them to viewer DIPs when drawing overlays.
    public ObservableCollection<PdfPageRect> CurrentPageSearchHighlights
    {
        get => _currentPageSearchHighlights;
        set => this.RaiseAndSetIfChanged(ref _currentPageSearchHighlights, value);
    }

    // Document status property
    public bool IsDocumentLoaded => _documentService.IsDocumentLoaded;

    /// <summary>#2762: the open file holds Factur-X, ZUGFeRD or XRechnung invoice data.</summary>
    public bool CanShowInvoiceData => AttachedInvoice.CanShow;

    /// <summary>
    /// Test seam for #917's invariant: the viewer document and the save
    /// document must be the SAME instance. Exposed because reference identity
    /// is the only way to assert it, and it is the property that makes every
    /// hand-written mirror unnecessary.
    /// </summary>
    internal PdfCoreDocument? SaveDocumentForTests => _documentService.GetCurrentDocument();

    /// <summary>
    /// #1481: the one seam every close and replace goes through, because every
    /// one of them ends in the document service releasing its instance. The
    /// reclaimer POSTS the collection, so it runs after the rest of the close
    /// or open has dropped this view model's references too. A save's reload
    /// is not a close or replace and asks for nothing.
    /// </summary>
    private void OnDocumentReleased(DocumentReleaseReason reason, Excise.Core.Document.PdfDocument released)
    {
        // #2384: the collection waits for renders, thumbnails and the index build still
        // running on the released instance; until they end they keep it reachable.
        switch (reason)
        {
            case DocumentReleaseReason.Closed:
                _memoryReclaimer.RequestAfterWork(HeapReclaimTrigger.DocumentClosed, released);
                break;
            case DocumentReleaseReason.Replaced:
                _memoryReclaimer.RequestAfterWork(HeapReclaimTrigger.DocumentReplaced, released);
                break;
        }
    }

    /// <summary>
    /// Tracks the work running on each document (#2384): the viewer and the sidebar report
    /// here, and a released document's reclaim waits for it.
    /// </summary>
    internal Excise.Avalonia.Controls.IDocumentWorkTracker DocumentWork => _memoryReclaimer;

    internal async Task ShowErrorDialogAsync(string title, string message)
    {
        // #2159: one dialog path. This used to rebuild a second, plainer message
        // window from Application.Current.ApplicationLifetime; the injected
        // dialog service already shows the same message (and logs when there is
        // no window to own it), so a stand-alone view model no longer reaches
        // through the application singleton.
        try
        {
            await _dialogService.ShowMessageAsync(title, message);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception dialogEx)
        {
            _logger.LogError(dialogEx, "Failed to show error dialog");
        }
#pragma warning restore CA1031
    }

    // #638's "Encryption Will Be Removed" confirmation gate used to live
    // here. It is gone on purpose: since #643, every save path preserves the
    // source's encryption (same algorithm/permissions, same password) via
    // PdfDocumentService.GetReEncryptionOptions(), so there is no loss to
    // confirm. Dropping protection is only possible through the Security
    // dialog's explicit Remove Protection action (#641).


    internal DocumentSaveActions DocumentSave { get; private set; } = null!;

    internal Task ApplyAllRedactionsFromSaveAsync() => ApplyAllRedactionsAsync();

    internal void RaiseKeepPagesOnScreen(PdfCoreDocument saved) =>
        KeepPagesOnScreenRequested?.Invoke(this, saved);

    private Task<bool> SaveFileAsync(
        SaveOverOriginalDecision? original = null, MarkedAreasDecision? marks = null) =>
        DocumentSave.SaveFileAsync(original, marks);

    private Task SaveAsAsync() => DocumentSave.SaveAsAsync();

    public Task SaveFileAsAsync(string filePath) => DocumentSave.SaveFileAsAsync(filePath);

    private Task CloseDocumentAsync() => DocumentSave.CloseDocumentAsync();

    private void CloseDocument() => DocumentSave.CloseDocument();

    private Task ExitAsync() => DocumentSave.ExitAsync();

    private Task LoadRecentFileAsync(string filePath) => DocumentSave.LoadRecentFileAsync(filePath);

    public Task OpenSavedFileAsync(string path) => DocumentSave.OpenSavedFileAsync(path);

    private Task OpenPathAsync(string filePath) => DocumentSave.OpenPathAsync(filePath);

    private Task<IReadOnlyList<string>> PickPageFilesAsync(string title, bool allowMultiple) =>
        DocumentSave.PickPageFilesAsync(title, allowMultiple);

    private Task<string?> PickSavePdfPathAsync(string title, string suggestedName, bool isSaveAs = false) =>
        DocumentSave.PickSavePdfPathAsync(title, suggestedName, isSaveAs);

    private Task<string?> PickFolderAsync(string title) => DocumentSave.PickFolderAsync(title);

    internal Task RestoreDocumentStateAsync(string filePath) => DocumentSave.RestoreDocumentStateAsync(filePath);

    /// <summary>What a save can add to the signed file on disk, or why it would break the signatures in it.</summary>
    private (FormAnswers? Answers, string? Reason) AnswersForSignedFile()
    {
        var others = new System.Collections.Generic.List<string>();
        if (FileState.RemovedPagesCount + FileState.PageEditsCount > 0)
            others.Add("pages");
        if (FileState.AnnotationEditsCount > 0)
            others.Add("comments");
        if (FileState.TypewriterEditsCount + FileState.FlattenedTypewriterEditsCount > 0)
            others.Add("text on the page");
        if (FileState.PendingRedactionsCount + FileState.AppliedRedactionsCount > 0)
            others.Add("redactions");
        if (others.Count > 0)
            return (null, $"Only answers in a form can be added to a signed file, and you changed {string.Join(" and ", others)}.");
        if (FileState.UndoneSavedEditsCount > 0) // #2617
            return (null, "Only answers in a form can be added to a signed file, and you undid a change that was already saved.");
        try
        {
            return _documentService.AnswersForSignedFile();
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            _logger.LogWarning(ex, "Could not read the signed file again");
            return (null, null);
        }
    }

    /// <summary>Point every pending redaction mark at where its page is now.</summary>
    private void SyncPendingRedactionPages()
    {
        if (_documentService.GetCurrentDocument() is { } document)
            RedactionWorkflow.SyncPages(document);
    }

    private void FreezePendingMarksOnPage(int pageIndex)
    {
        if (_documentService.GetCurrentDocument() is { } document)
            RedactionWorkflow.FreezeToPageCoordinates(document, pageIndex + 1);
    }

    private void MarkPageOrganizationChanged(bool removedPage = false, int removedPageCount = 1, int direction = 1)
    {
        // Every page-structure change passes through here, undo and redo included: the pending
        // redaction marks follow their pages instead of keeping the old page numbers.
        SyncPendingRedactionPages();
        RedactionReview.Close(); // its matches have the old page numbers

        // An undo takes its change back off the count (#2437): undoing every edit leaves the
        // document with nothing unsaved, as it was when opened.
        var step = Math.Sign(direction == 0 ? 1 : direction);
        if (removedPage)
            FileState.RemovedPagesCount = Math.Max(0, FileState.RemovedPagesCount + (step * Math.Max(1, removedPageCount)));
        else
            FileState.PageEditsCount = Math.Max(0, FileState.PageEditsCount + step);
        if (_documentService.GetCurrentDocument() is { } document)
            BookmarksPane.SyncPages(document); // #2379: after the counts, which say whether pages differ from the file

        this.RaisePropertyChanged(nameof(SaveButtonText));
        this.RaisePropertyChanged(nameof(StatusBarText));
    }

    internal async Task RefreshAfterDocumentMutationAsync()
    {
        await ReloadPdfCoreDocumentFromCurrentDocumentAsync();
        // #846: a rotate can change which page is WIDEST (portrait->landscape),
        // so a latched fit is now stale — the rotated page overflows the viewport,
        // a horizontal scrollbar appears, and mixed-width pages (each centered
        // within the now-wider stack) shift horizontally as the reader scrolls
        // past them ("the center of the content shifts on the visible page").
        // Re-fit against the new widest page (#847) so every page fits and centres.
        Navigation.ReapplyFitModeIfNeeded();
        this.RaisePropertyChanged(nameof(TotalPages));
        RefreshAnnotationInventory();
        this.RaisePropertyChanged(nameof(StatusBarText));
    }

    /// <summary>
    /// Re-point the viewer at the current document and invalidate everything
    /// derived from it (caches, thumbnails, the text index).
    ///
    /// This USED to serialise the whole document with `SaveToBytes()` and
    /// reparse it, on every mutation including undo — that round trip is
    /// #922's 1401ms, and it existed only because the viewer held a SECOND
    /// document that went stale whenever the save document changed (#917).
    ///
    /// With one document there is nothing to re-sync: the object the viewer
    /// renders from is the object the mutation was applied to. What still has
    /// to happen is the invalidation below — rendered pages, thumbnails and
    /// the search index are all derived state and are still stale.
    /// </summary>
    private Task ReloadPdfCoreDocumentFromCurrentDocumentAsync()
    {
        var current = _documentService.GetCurrentDocument();
        if (current == null)
            return Task.CompletedTask;

        // Normally a no-op (they are the same instance). Kept as a defensive
        // resync for any future path that mutates the service's document
        // without also pointing this property at it (the headless scripting
        // load used to be exactly that gap; #1878 fixed it at the source).
        if (!ReferenceEquals(current, _pdfCoreDocument))
            PdfCoreDocument = current;

        // THE SIGNAL, which used to be a side effect of the reparse.
        //
        // The viewer rebuilds its continuous page layout from
        // `DocumentProperty.Changed`, and an Avalonia styled property only
        // raises that when the VALUE changes. The old serialize-and-reparse
        // handed it a NEW PdfDocument instance on every mutation, so the
        // rebuild came for free — the 1401ms round trip was load-bearing, just
        // not for the reason it looked like. With one document the reference
        // never changes and the continuous view would keep the pre-mutation
        // page order (caught by ContinuousRotateReadingAnchorTests, the single
        // failure in a 1326-test run).
        //
        // A RenderVersion bump is the wrong instrument here: it also disposes
        // the page bitmap the viewer is currently showing and re-renders
        // asynchronously, which leaves layout touching a disposed bitmap. Page
        // CONTENT did not change — only the page order — so ask for the layout
        // rebuild alone. In single-page view the same signal re-renders the
        // displayed page, which a rotation needs (#1983).
        DocumentStructureChanged?.Invoke(this, EventArgs.Empty);

        CurrentPageIndex = Math.Clamp(CurrentPageIndex, 0, Math.Max(0, _documentService.PageCount - 1));
        var mutationVersion = System.Threading.Interlocked.Increment(ref _documentMutationVersion);
        if (!string.IsNullOrWhiteSpace(_currentFilePath))
        {
            StartThumbnailSession(
                _currentFilePath,
                PdfCoreDocument!,
                cacheSalt: $"memory-version-{mutationVersion}");
        }
        else
        {
            ResetThumbnailSession();
        }

        _textIndexSession.Start(PdfCoreDocument!);

        RefreshCurrentPageBindings();
        return Task.CompletedTask;
    }

    internal void RequestViewerRenderRefresh()
    {
        RenderVersion++;
    }

    internal ClipboardEditActions ClipboardEdit { get; private set; } = null!;

    internal PreferencesActions Preferences { get; private set; } = null!;

    private void ToggleTextSelectionMode() => ClipboardEdit.ToggleTextSelectionMode();

    private void ToggleContinuousView()
    {
        ApplyContinuousScrollPreference(!IsContinuousView);
    }

    /// <summary>
    /// Clamp a viewer-originated zoom to the supported range. Both this method
    /// and direct <see cref="ZoomLevel"/> assignments explicitly end fit mode.
    /// </summary>
    internal void SetManualZoom(double zoom) => Navigation.SetManualZoom(zoom);

    internal Task GoToPageAsync(int pageIndex)
    {
        Navigation.GoToPage(pageIndex);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Raised by a structural page mutation, BEFORE the document is reloaded, so
    /// the continuous view can snapshot the reader's position (page + intra-page
    /// fraction) and restore it after the rebuild rather than jumping to the top of
    /// the page (#846). Opening/closing a document does NOT raise it — those
    /// intentionally reset the reading position. Raised by rotate, remove, and
    /// move; page identity across remove/move is handled by anchoring to
    /// CurrentPage (which the VM already remaps for the reader's content).
    /// </summary>
    public event EventHandler? PreserveReadingPositionRequested;

    /// <summary>
    /// Raised when the document's page structure changed but the document
    /// INSTANCE did not (#917). The viewer rebuilds its continuous layout from
    /// the Document property changing, and an Avalonia styled property does not
    /// raise that for an unchanged reference — so with one document this event
    /// is the only thing that tells it to re-lay-out.
    /// </summary>
    public event EventHandler? DocumentStructureChanged;

    /// <summary>Asks the viewer to select all text on the target page (#1814).</summary>
    public event EventHandler? SelectAllTextRequested;

    /// <summary>
    /// Whether the currently focused control is an editable text box that Cut can
    /// act on. Set by MainWindow's window-level GotFocus handler; the ViewModel
    /// never holds a reference to the control itself (#1888).
    /// </summary>
    public bool CanCutFocusedText
    {
        get => _canCutFocusedText;
        set
        {
            if (_canCutFocusedText == value) return;
            this.RaiseAndSetIfChanged(ref _canCutFocusedText, value);
            RaiseAnnotationSelection();
        }
    }

    /// <summary>Asks the view to cut the focused text box's selection (#1888). Always
    /// invocable, like Undo/Redo: it no-ops if nothing is focused to cut from, and
    /// the Edit menu binds IsEnabled to <see cref="CanCut"/> separately.</summary>
    public event EventHandler? CutFocusedTextRequested;

    internal void RaiseCutFocusedTextRequested() => CutFocusedTextRequested?.Invoke(this, EventArgs.Empty);

    private Task CutAsync() => ClipboardEdit.CutAsync();

    private Task CopyAsync() => ClipboardEdit.CopyAsync();

    private Task PasteAsync() => ClipboardEdit.PasteAsync();

    private bool _canPasteFocusedText;

    /// <summary>
    /// Whether an editable text box or form field has focus, so Paste has somewhere to put
    /// text. Set by MainWindow's window-level GotFocus handler, as <see cref="CanCutFocusedText"/>.
    /// </summary>
    public bool CanPasteFocusedText
    {
        get => _canPasteFocusedText;
        set
        {
            if (_canPasteFocusedText == value) return;
            this.RaiseAndSetIfChanged(ref _canPasteFocusedText, value);
            this.RaisePropertyChanged(nameof(CanPaste));
        }
    }

    /// <summary>Asks the view to paste the clipboard into the focused text box. The Edit menu
    /// binds IsEnabled to <see cref="CanPaste"/>.</summary>
    public event EventHandler? PasteFocusedTextRequested;

    internal void RaisePasteFocusedTextRequested() => PasteFocusedTextRequested?.Invoke(this, EventArgs.Empty);

    internal void RaiseSelectAllTextRequested() => SelectAllTextRequested?.Invoke(this, EventArgs.Empty);

    private void SelectAllText() => ClipboardEdit.SelectAllText();

    internal void SelectAllPageText(Action select) => ClipboardEdit.SelectAllPageText(select);

    /// <summary>
    /// A save wrote the document on screen unchanged and reopened it: the viewer
    /// keeps its pages up until the reopened document renders them (#1876).
    /// </summary>
    internal event EventHandler<PdfCoreDocument>? KeepPagesOnScreenRequested;

    private void RequestPreserveReadingPosition() =>
        PreserveReadingPositionRequested?.Invoke(this, EventArgs.Empty);

    private void UpdateThumbnailSelection() => PageSelection.ShowCurrentPage(CurrentPageIndex);

    public void MarkPageForOperation(int pageIndex, bool isSelected) => PageSelection.Mark(pageIndex, isSelected);

    private IReadOnlyList<int> GetSelectedPageIndices() => PageSelection.Indices;

    private void ClearSelectedPages() => PageSelection.Clear();

    private void RestoreSelectedPages(IEnumerable<int> pageIndices) => PageSelection.Restore(pageIndices);

    private void RaiseSelectedPagePropertiesChanged()
    {
        this.RaisePropertyChanged(nameof(SelectedPageCount));
        this.RaisePropertyChanged(nameof(HasSelectedPages));
        this.RaisePropertyChanged(nameof(CanRemoveSelectedPages));
        this.RaisePropertyChanged(nameof(CanMoveSelectedPagesEarlier));
        this.RaisePropertyChanged(nameof(CanMoveSelectedPagesLater));
        this.RaisePropertyChanged(nameof(PageSelectionSummary));
        this.RaisePropertyChanged(nameof(PageCommandTarget));
        this.RaisePropertyChanged(nameof(CanRemovePages));
        this.RaisePropertyChanged(nameof(CanMovePagesEarlier));
        this.RaisePropertyChanged(nameof(CanMovePagesLater));
        this.RaisePropertyChanged(nameof(CanMovePagesTo));
    }

    /// <summary>File ▸ Export of the current page or every page as images.</summary>
    internal PageImageExportActions PageImageExport { get; private set; }

    int IPageImageExportHost.CommandTargetPageIndex => CommandTargetPageIndex;

    /// <summary>Copy Page as Image and Copy Area as Image (#2327).</summary>
    internal PageImageCopyActions PageImageCopy { get; private set; }

    int IPageImageCopyHost.CommandTargetPageIndex => CommandTargetPageIndex;

    string IPageImageExportHost.CurrentFilePath => SuggestionPath;

    /// <summary>Tools ▸ Invoice Data (#2762).</summary>
    internal AttachedInvoiceActions AttachedInvoice { get; private set; }

    /// <summary>External and dangerous link clicks, and the hovered link or annotation.</summary>
    internal LinkActions Links { get; private set; }

    /// <summary>The Help menu.</summary>
    internal HelpActions Help { get; private set; }

    /// <summary>
    /// An internal link was clicked. <paramref name="pageNumber"/> is 1-based; a destination
    /// outside the document is ignored.
    /// </summary>
    internal void FollowInternalLink(int pageNumber) => Navigation.FollowInternalLink(pageNumber);

    /// <summary>
    /// The window host this view-model's pickers and dialogs resolve their owner from. A test
    /// points <see cref="IWindowHost.MainWindowResolver"/> at its own window through this (#816).
    /// </summary>
    internal IWindowHost WindowHost => _windowHost;

    /// <summary>The dialog presenter this view-model opens its modal windows through.</summary>
    internal IDialogPresenter Dialogs => _dialogs;

    // ── Test seams for the file/folder-picker page-organization commands (#816).
    //    Headless tests have no desktop ApplicationLifetime (GetMainWindow →
    //    null) AND Avalonia's IStorageProvider/IStorageFile are sealed against
    //    user implementation, so a fake provider is impossible. Instead these
    //    delegates intercept at the picked-PATH boundary: when set, the picker
    //    helpers below return the injected paths and skip the real dialog,
    //    letting a test drive the actual COMMAND end-to-end. All null in
    //    production — the real storage provider is always used. ────────────────
    internal Func<bool, Task<IReadOnlyList<string>>>? PickPdfFilesOverride { get; set; }
    internal Func<Task<string?>>? PickSavePdfPathOverride { get; set; }
    internal Func<Task<string?>>? PickFolderOverride { get; set; }

    /// <summary>
    /// The redacted-copy save picker. Its title states the pending count, and
    /// it opens beside the source document; both are preserved verbatim from
    /// the pre-#1500 dialog, as is its own "PDF Document" + MIME-typed filter,
    /// which differs from <see cref="FilePickerFilters.Pdf"/>.
    /// </summary>
    /// <remarks>
    /// Internal rather than private so a test can assert the request shape
    /// without a <c>Window</c>: the title's pending count, the MIME-typed
    /// filter and the start-beside-the-source behaviour were previously
    /// unreachable from a headless test. Internal keeps it out of the public
    /// API baseline.
    /// </remarks>
    internal SaveFileRequest BuildRedactedSaveRequest(string suggestedPath) => new()
    {
        Title = $"Save Redacted PDF ({RedactionWorkflow.PendingCount} {(RedactionWorkflow.PendingCount == 1 ? "area" : "areas")} will be redacted)",
        DefaultExtension = "pdf",
        SuggestedFileName = System.IO.Path.GetFileName(suggestedPath),
        Filters = new[] { FilePickerFilters.PdfDocumentWithMimeType },
        SuggestedStartDirectory = System.IO.Path.GetDirectoryName(suggestedPath),
    };

    // Recent Files Management

    internal void AddToRecentFiles(string filePath) => _recentFilesList.Add(filePath);

    private void ShowPreferences() => Preferences.ShowPreferences();

}
