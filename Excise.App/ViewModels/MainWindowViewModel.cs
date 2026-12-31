using System.Reactive;
using Excise.Core.Document;
using Microsoft.Extensions.Logging;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Services.Host;
using ReactiveUI;
using System.Collections.ObjectModel;
using System.ComponentModel;
using PdfCoreDocument = Excise.Core.Document.PdfDocument;

namespace Excise.App.ViewModels;

/// <summary>
/// One document window. It builds the features (<see cref="FeatureContext"/> and the <c>…Feature</c> classes),
/// and keeps what belongs to the window itself: its texts and tool switches, the open and save commands, and
/// the order in which the features follow the document.
/// </summary>
internal partial class MainWindowViewModel : ViewModelBase, IDisposable
{
    internal const int DefaultViewerRenderDpi = 120;

    private readonly AnnotationWorkflowService _annotationWorkflow;
    private readonly RecentFilesList _recentFilesList;

    // Each is built from the shared parts and the ones above it, so no feature can use one below it while it
    // is being built. FeatureContext.Files is the way back, for commands.
    private readonly FeatureContext _context;
    private readonly PageViewFeature _view;
    private readonly SignatureCheckFeature _signatureCheck;
    private readonly TypewriterFeature _typing;
    private readonly UnwrittenWork _unwritten;
    private readonly TextFeature _text;
    private readonly PagesFeature _pages;
    private readonly FormsFeature _forms;
    private readonly CommentsFeature _comments;
    private readonly SigningFeature _signing;
    private readonly RedactionFeature _redaction;
    private readonly PanesFeature _panes;
    private readonly DocumentToolsFeature _tools;
    private readonly FilesFeature _files;

    internal ILogger _logger => _context.Logger;
    internal PdfDocumentService _documentService => _context.DocumentService;
    internal IUserDialogService _dialogService => _context.Messages;
    internal IDialogPresenter _dialogs => _context.Dialogs;
    internal ISettingsStore _settingsStore => _context.Settings;
    internal DocumentTextIndexSession _textIndexSession => _text.Index;

    public DocumentStateManager FileState => _context.FileState;

    /// <summary>
    /// Toast notification service for displaying error/info messages.
    /// </summary>
    public ToastService ToastService => _context.Toasts;

    /// <inheritdoc cref="DocumentLoadActions.LastTiming"/>
    public DocumentOpenTiming? LastDocumentOpenTiming => DocumentLoad.LastTiming;

    private Excise.Content.Text.ReadingOrderStrategy _readingOrderStrategy =
        Excise.Content.Text.ReadingOrderStrategy.ColumnAware;
    private Excise.Content.Text.WhitespaceMode _whitespaceMode =
        Excise.Content.Text.WhitespaceMode.Smart;

    internal Services.DocumentTextIndex? TextIndex => _text.Index.Current;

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
        Services.Recovery.UnsavedWorkList? unsavedWork = null,
        Services.Assistant.ILanguageModels? languageModels = null,
        Services.Assistant.ISecretStore? secretStore = null)
    {
        ArgumentNullException.ThrowIfNull(printWorkflow);
        _annotationWorkflow = annotationWorkflow;
        _recentFilesList = recentFilesList ?? throw new ArgumentNullException(nameof(recentFilesList));
        _context = new FeatureContext(
            logger, documentService, toastService, dialogService, dialogPresenter, filePicker, windowHost, settingsStore,
            memoryReclaimer);
        _view = new PageViewFeature(_context, textExtractionService);
        _signatureCheck = new SignatureCheckFeature(
            _context, _view, signatureWorkflowService, knownCertificates, installedCertificates, clipboard);
        _typing = new TypewriterFeature(_context, _view);
        _unwritten = new UnwrittenWork(_context, _typing.Typewriter, redactionWorkflowService, redactedCopyDialogFormatter);
        _text = new TextFeature(
            _context, _view, _typing, textExtractionService, searchSession, textIndexSession, clipboard);
        _pages = new PagesFeature(
            _context, _view, _unwritten, _signatureCheck.Notice, pageOrganizationWorkflow, imageExportWorkflow, imageClipboard);
        _forms = new FormsFeature(_context, _view, _unwritten, _pages.Reload);
        _comments = new CommentsFeature(
            _context, _view, _unwritten, _text, _forms, _pages.Reload, annotationWorkflow, annotationClipboard, clipboard);
        _signing = new SigningFeature(
            _context, _unwritten, _pages, _forms, _comments, _signatureCheck, signatureStore, installedCertificates,
            signatureWorkflowService, annotationWorkflow);
        _redaction = new RedactionFeature(
            _context, _view, _unwritten, _typing.Typewriter, _text, _pages, redactionWorkflowService,
            redactedCopyDialogFormatter, filenameSuggestionService);
        _panes = new PanesFeature(
            _context, _view, _unwritten, _pages, _comments, bookmarkStore, languageModels, secretStore);
        _tools = new DocumentToolsFeature(_context, _unwritten, _forms, _comments, _panes, printWorkflow);
        _files = new FilesFeature(
            _context, _view, _typing.Typewriter, _unwritten, _text, _signatureCheck, _pages, _forms, _comments, _signing,
            _redaction, _panes, _recentFilesList, filenameSuggestionService, unsavedWork);

        // These work on the whole window: the shortcuts reach every command, and the preferences every feature.
        WindowShortcuts = new WindowShortcutActions(this);
        PerformancePrefs = new PerformancePreferenceActions(this);
        Preferences = new PreferencesActions(this);
        WindowMode = new WindowModeActions(PageTool, AnnotationTools, Placing, Annotations, PageLayout);
        Scripting = new DocumentScriptingApi(
            logger, documentService, redactionWorkflowService, textExtractionService, FileState, RedactionWorkflow, this);
        RecentFiles = new RecentFilesViewModel(_recentFilesList, Document, () => LoadRecentFileCommand);
        InitializeCommands();
        FollowDocument();
        FollowTools();
        FollowPanels();
        RecoveryActions.Initialize(); // #2664
        Navigation.LoadZoomPreference(); // Issue #32: Persist zoom level
        _logger.LogInformation("MainWindowViewModel initialized");
    }

    /// <summary>What the window shows of the document, and what it has the features do when it changes.</summary>
    private void FollowDocument()
    {
        Document.PropertyChanged += OnDocumentPropertyChanged;
        Document.EditsChanged += OnDocumentEditsChanged;
        Document.Edited += (_, change) => FollowDocumentChange(change);
        Lifecycle.Opened += (_, _) => LookAtOpenedDocument();
        PropertyChanged += OnOwnPropertyChanged;
        RedactionWorkflow.PropertyChanged += OnRedactionWorkflowChanged;
        _view.CurrentPageChanging += (_, _) => this.RaisePropertyChanging(nameof(CurrentPageIndex));
        _view.CurrentPageChanged += (_, _) =>
        {
            this.RaisePropertyChanged(nameof(CurrentPageIndex));
            RefreshCurrentPageBindings();
            BookmarksPane.RaiseCurrentPageChanged();
            // #1565: turning a page is the reader working; the thumbnail
            // pre-warm must not render 126 pages underneath them.
            ThumbnailSession.NotifyActivity();
        };
        _view.CurrentPageRefreshed += (_, _) => RefreshCurrentPageBindings();
        _view.ZoomChanged += (_, _) =>
        {
            this.RaisePropertyChanged(nameof(ZoomLevel));
            // #1565: a zoom change re-renders the page; the pre-warm waits again.
            ThumbnailSession.NotifyActivity();
        };
        DocumentLoad.PropertyChanged += (_, _) => this.RaisePropertyChanged(nameof(LastDocumentOpenTiming));
        _files.Closed += (_, _) =>
        {
            this.RaisePropertyChanged(nameof(IsRedactionMode));
            this.RaisePropertyChanged(nameof(IsTypewriterMode));
        };
        _context.Status.PropertyChanged += (_, _) => this.RaisePropertyChanged(nameof(OperationStatus));
        Links.PropertyChanged += (_, _) => this.RaisePropertyChanged(nameof(StatusBarText));
        AnnotationInventory.PropertyChanged += (_, e) => this.RaisePropertyChanged(e.PropertyName switch
        {
            nameof(AnnotationInventory.RedactMarkCount) => nameof(RedactAnnotationCount),
            nameof(AnnotationInventory.HasSignaturePictures) => nameof(CanSaveFlattenedCopy),
            _ => nameof(RedactAnnotationNotice),
        });
        FormFields.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(FormFieldActions.HasXfaRowSections))
                RaiseFormAvailability();
        };
    }

    /// <summary>What the tool in hand, the selection and the page's menu change in the window.</summary>
    private void FollowTools()
    {
        PageTool.Choosing += OnToolChoosing;
        PageTool.Changed += OnToolChanged;
        Placing.PropertyChanged += OnPlacingPropertyChanged;
        ContextMenu.PropertyChanged += OnContextMenuPropertyChanged;
        _comments.ArmedToolChanged += (_, _) =>
        {
            this.RaisePropertyChanged(nameof(CurrentModeText));
            this.RaisePropertyChanged(nameof(ArmedAnnotationTool));
            RaiseToolSelection(); // #1988: arming Highlight moves the selection off Select Text
        };
        AnnotationSelection.PropertyChanged += (_, _) => RaiseAnnotationSelection();
        ClipboardEdit.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ClipboardEditActions.CanCutFocusedText))
                RaiseAnnotationSelection();
            else if (e.PropertyName == nameof(ClipboardEditActions.CanPasteFocusedText))
                this.RaisePropertyChanged(nameof(CanPaste));
        };
        TextSelection.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PageTextSelection.IsCopyable))
                this.RaisePropertyChanged(nameof(CanCopyText));
        };
        // The status bar's mode word names the layout.
        PageLayout.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PageLayoutActions.IsContinuousView) or nameof(PageLayoutActions.IsTwoPageView))
                this.RaisePropertyChanged(nameof(CurrentModeText));
        };
    }

    /// <summary>The panels at the sides, and the area a pane has the viewer mark.</summary>
    private void FollowPanels()
    {
        Search.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DocumentSearchViewModel.IsSearchVisible))
                RaiseTaskPanel();
        };
        RedactionReview.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(RedactionReviewViewModel.IsOpen))
                RaiseTaskPanel();
        };
        _panes.AssistantPreferencesRequested += (_, _) => Preferences.ShowPreferences(PreferencesViewModel.AssistantSection);
        FollowMark(CommentsPane, nameof(CommentsPaneViewModel.SelectedArea),
            nameof(SidebarActions.IsCommentsSidebarVisible), nameof(MarkedCommentArea));
        FollowMark(RedactionAudit, nameof(RedactionAuditPaneViewModel.SelectedArea),
            nameof(SidebarActions.IsRedactionAuditSidebarVisible), nameof(MarkedRedactionAuditArea));
        FollowMark(HiddenContent, nameof(HiddenContentPaneViewModel.SelectedArea),
            nameof(SidebarActions.IsHiddenContentSidebarVisible), nameof(MarkedHiddenContentArea));
    }

    /// <summary>The viewer marks what is chosen in a pane, while that pane is shown.</summary>
    private void FollowMark(ViewModelBase pane, string selected, string shown, string marked)
    {
        pane.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == selected)
                this.RaisePropertyChanged(marked);
        };
        Sidebar.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == shown)
                this.RaisePropertyChanged(marked);
        };
    }

    /// <summary>What follows the window's own state, in this order.</summary>
    private void OnOwnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // The page box shows labels of the open document and its page count (#2315).
        if (e.PropertyName is nameof(TotalPages) or nameof(PdfCoreDocument) or nameof(IsDocumentLoaded))
            Navigation.RefreshPageBox();
        if (e.PropertyName is nameof(TotalPages) or nameof(PdfCoreDocument))
            _view.ForgetHistoryOfOtherPages();
        if (e.PropertyName is nameof(IsDocumentLoaded) or nameof(PdfCoreDocument))
            Permissions.RaiseContentPermissionsChanged(); // #1816: the context menu's Copy/annotate items follow /P too
        if (e.PropertyName is nameof(IsDocumentLoaded) or nameof(IsTextSelectionMode))
            this.RaisePropertyChanged(nameof(CanCopyText)); // #2320
        RaisePageCommandStateWithItsInputs(e); // #2411
        if (e.PropertyName is nameof(IsDocumentLoaded)) // #2452
        {
            Sidebar.RaiseSidebarChanged();
            this.RaisePropertyChanged(nameof(IsSelectTextToolSelected));
            this.RaisePropertyChanged(nameof(HasSignatures));
        }
        RaiseWindowTitleWithDocumentState(e);
        // #1989: every dirty-state change raises SaveButtonText or StatusBarText, and the status bar's
        // editing-state indicators follow it.
        if (e.PropertyName is null or nameof(SaveButtonText) or nameof(StatusBarText) or nameof(IsDocumentLoaded))
            EditingState.Raise();
    }

    private void OnRedactionWorkflowChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(RedactionWorkflowManager.HasGroups):
                RaiseTaskPanel();
                break;
            case nameof(RedactionWorkflowManager.Preferences):
                this.RaisePropertyChanged(nameof(RedactionPreferences));
                break;
            case nameof(RedactionWorkflowManager.PendingCount) or nameof(RedactionWorkflowManager.AppliedCount):
                // One count for the marks: the list Apply works from. A mark added or removed by
                // any path (the pending list's own Remove, a test, the scripting API) moves the
                // dirty counter, the title and the close guard with it.
                if (FileState.PendingRedactionsCount != RedactionWorkflow.PendingCount)
                {
                    FileState.PendingRedactionsCount = RedactionWorkflow.PendingCount;
                    this.RaisePropertyChanged(nameof(SaveButtonText));
                }
                EditingState.Raise(); // #1989
                break;
        }
    }

    /// <summary>
    /// Bring everything made from the document up to date with an edit. Find comes after its index, which it reads.
    /// </summary>
    private void FollowDocumentChange(DocumentChange change)
    {
        if (Document.Pdf is not { } pdf)
            return;
        _text.Index.Follow(pdf, change);
        Thumbnails.Follow(Document.WorkingPath, pdf, change);
        AnnotationInventory.Follow(change);
        Search.DocumentChanged();
    }

    /// <summary>What each feature reads from a document just opened, in the order the window shows it.</summary>
    private void LookAtOpenedDocument()
    {
        BookmarksPane.LoadForOpenDocument(); // #2379
        Sidebar.ApplyDocumentPageMode(); // #2452

        // #1547: a dynamic XFA form shows only a placeholder page here; say why.
        _forms.RefreshXfaNotice();

        // #2276: the parser repaired a damaged file, or the file has signs of an attack.
        RepairNotice.ShowOnOpen();

        // #2369: totals and formats only a script would work out.
        FormScriptsNotice.ShowOnOpen();

        // #2558: what the certificate signatures in the file come to, once the page is on screen.
        SignatureNotice.StartCheck();
    }

    // Properties
    public ObservableCollection<PageThumbnail> PageThumbnails => ThumbnailSession.Items;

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

    /// <summary>
    /// Reading-order strategy for text selection/copy (#774), bound two-way to
    /// the viewer control's <c>ReadingOrderStrategy</c>. Persisted with the
    /// window settings via <see cref="ApplyReadingOrderStrategyPreference"/>.
    /// Default is <see cref="Excise.Content.Text.ReadingOrderStrategy.ColumnAware"/>.
    /// </summary>
    public Excise.Content.Text.ReadingOrderStrategy ReadingOrderStrategy
    {
        get => _readingOrderStrategy;
        set => this.RaiseAndSetIfChanged(ref _readingOrderStrategy, value);
    }

    /// <summary>Apply a persisted reading-order strategy on startup (#774).</summary>
    public void ApplyReadingOrderStrategyPreference(Excise.Content.Text.ReadingOrderStrategy strategy)
    {
        ReadingOrderStrategy = strategy;
    }

    /// <summary>
    /// Copied-text whitespace mode, bound two-way to the viewer control's
    /// <c>WhitespaceMode</c>. Persisted with the window settings. Default is
    /// paragraph/list-aware <see cref="Excise.Content.Text.WhitespaceMode.Smart"/>.
    /// </summary>
    public Excise.Content.Text.WhitespaceMode WhitespaceMode
    {
        get => _whitespaceMode;
        set => this.RaiseAndSetIfChanged(ref _whitespaceMode, value);
    }

    /// <summary>Apply a persisted whitespace mode on startup.</summary>
    public void ApplyWhitespaceModePreference(Excise.Content.Text.WhitespaceMode mode)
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
        get => RedactionWorkflow.Preferences;
        set => RedactionWorkflow.Preferences = value;
    }

    public int CurrentPage => Navigation.CurrentPage; // 1-based for PdfViewerControl

    public int CurrentPageIndex
    {
        get => Navigation.CurrentPageIndex;
        set => Navigation.CurrentPageIndex = value;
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
        FormFields.RaisePageFields();
        UpdateThumbnailSelection();
        HiddenText.RefreshHiddenTextHighlights();
        TextSelection.Clear();
    }

    /// <inheritdoc cref="AnnotationInventory.RedactMarkCount"/>
    public int RedactAnnotationCount => AnnotationInventory.RedactMarkCount;

    /// <inheritdoc cref="AnnotationInventory.RedactMarkNotice"/>
    public string? RedactAnnotationNotice => AnnotationInventory.RedactMarkNotice;

    public int DisplayPageNumber => Navigation.DisplayPageNumber;

    /// <summary>
    /// Context-aware text for Save button.
    /// Shows "Save Redacted Version" when working on original file with changes.
    /// Shows "Save" otherwise.
    /// </summary>
    public string SaveButtonText => Document.SaveButtonText;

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
            return IsDocumentLoaded ? Strings.Ready : FileState.FileType;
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
    /// Click handler for an outline tree row. Jumps to the node's page
    /// (1-based) if the destination resolved during parse; no-op otherwise.
    /// Called when <see cref="SelectedOutlineNode"/> changes.
    /// </summary>
    public void JumpToOutline(Models.OutlineNode? node) => OutlineJump.JumpToOutline(node);

    /// <summary>
    /// Gets the text content of the currently displayed page via the text extraction service.
    /// Returns empty string if no document is loaded or extraction fails.
    /// Used for testing: verifies that redacted text has been removed from the PDF structure.
    /// </summary>
    public string CurrentPageText => OutlineJump.CurrentPageText;

    public bool IsRedactionMode
    {
        get => PageTool.Is(ActiveTool.Redaction);
        set => PageTool.Set(ActiveTool.Redaction, value);
    }

    public bool IsTextSelectionMode
    {
        get => PageTool.Is(ActiveTool.TextSelection);
        set => PageTool.Set(ActiveTool.TextSelection, value);
    }

    /// <summary>
    /// Copy is available when text is selected, whichever tool selected it (#2320: a drag over
    /// text selects it with no tool active), or in the text-selection tool, where Copy with
    /// nothing selected copies the page's text. A selected annotation can be copied too (#2643),
    /// unless the keyboard is in a text box, whose own text Copy then takes.
    /// </summary>
    public bool CanCopyText =>
        IsDocumentLoaded && (IsTextSelectionMode || TextSelection.IsCopyable || ClipboardEdit.ActsOnSelectedAnnotation);

    private void RaisePageCommandStateWithItsInputs(PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IsDocumentLoaded) or nameof(PdfCoreDocument))
            RaiseFormAvailability();
        // #2316: with no page to show, the window needs its menu and start screen back.
        if (e.PropertyName is nameof(IsDocumentLoaded) && !IsDocumentLoaded)
            FullScreen.IsOn = false;
        if (e.PropertyName is nameof(IsDocumentLoaded))
        {
            this.RaisePropertyChanged(nameof(CanPaste)); // #2643: a page to paste on
            // #2451: the status line was last computed mid-open, before the document counted as
            // loaded, and kept the file-state word "Original" for the whole session.
            this.RaisePropertyChanged(nameof(StatusBarText));
            RedactionReview.RaiseCanStart();
        }
        if (e.PropertyName is nameof(CurrentModeText))
        {
            this.RaisePropertyChanged(nameof(IsViewModeShown));
            this.RaisePropertyChanged(nameof(ViewModeToolTip));
        }
        if (e.PropertyName is nameof(IsDocumentLoaded) or nameof(TotalPages) or nameof(CurrentPageIndex))
            PageCommands.RaiseAvailability();
    }

    /// <inheritdoc cref="TextCopyActions.SetSelectedTextAndCopyAsync"/>
    public Task SetSelectedTextAndCopyAsync(string text) => TextCopy.SetSelectedTextAndCopyAsync(text);

    public string OperationStatus
    {
        get => _context.Status.OperationStatus;
        set => _context.Status.OperationStatus = value;
    }

    /// <summary>The recent files, in the menu and on the start screen; XAML binds to it directly.</summary>
    public RecentFilesViewModel RecentFiles { get; }

    /// <summary>
    /// Test seam for #917's invariant: the viewer document and the save
    /// document must be the SAME instance. Exposed because reference identity
    /// is the only way to assert it, and it is the property that makes every
    /// hand-written mirror unnecessary.
    /// </summary>
    internal PdfCoreDocument? SaveDocumentForTests => _documentService.GetCurrentDocument();

    /// <summary>
    /// Tracks the work running on each document (#2384): the viewer and the sidebar report
    /// here, and a released document's reclaim waits for it.
    /// </summary>
    internal Excise.Avalonia.Controls.IDocumentWorkTracker DocumentWork => _context.Reclaimer;

    // #638's "Encryption Will Be Removed" confirmation gate used to live
    // here. It is gone on purpose: since #643, every save path preserves the
    // source's encryption (same algorithm/permissions, same password) via
    // PdfDocumentService.GetReEncryptionOptions(), so there is no loss to
    // confirm. Dropping protection is only possible through the Security
    // dialog's explicit Remove Protection action (#641).

    public Task SaveFileAsAsync(string filePath) => DocumentSave.SaveFileAsAsync(filePath);

    public Task OpenSavedFileAsync(string path) => DocumentOpen.OpenSavedFileAsync(path);

    internal PerformancePreferenceActions PerformancePrefs { get; }

    private void UpdateThumbnailSelection() => PageSelection.ShowCurrentPage(CurrentPageIndex);

    /// <summary>
    /// The window host this view-model's pickers and dialogs resolve their owner from. A test
    /// points <see cref="IWindowHost.MainWindowResolver"/> at its own window through this (#816).
    /// </summary>
    internal IWindowHost WindowHost => _context.WindowHost;

    /// <summary>The dialog presenter this view-model opens its modal windows through.</summary>
    internal IDialogPresenter Dialogs => _dialogs;

    /// <inheritdoc cref="DocumentFilePicker.PickPdfFilesOverride"/>
    internal Func<bool, Task<IReadOnlyList<string>>>? PickPdfFilesOverride
    {
        get => FilePicker.PickPdfFilesOverride;
        set => FilePicker.PickPdfFilesOverride = value;
    }

    /// <inheritdoc cref="DocumentFilePicker.PickSavePdfPathOverride"/>
    internal Func<Task<string?>>? PickSavePdfPathOverride
    {
        get => FilePicker.PickSavePdfPathOverride;
        set => FilePicker.PickSavePdfPathOverride = value;
    }

    /// <inheritdoc cref="DocumentFilePicker.PickFolderOverride"/>
    internal Func<Task<string?>>? PickFolderOverride
    {
        get => FilePicker.PickFolderOverride;
        set => FilePicker.PickFolderOverride = value;
    }

    /// <summary>The place of the chosen comment for the viewer to mark, while the pane is open.</summary>
    internal PdfPageRect? MarkedCommentArea => Sidebar.IsCommentsSidebarVisible ? CommentsPane.SelectedArea : null;

    /// <summary>The chosen place in the Redactions pane for the viewer to mark, while the pane is open.</summary>
    internal PdfPageRect? MarkedRedactionAuditArea => Sidebar.IsRedactionAuditSidebarVisible ? RedactionAudit.SelectedArea : null;

    /// <summary>The chosen place in the Hidden Content pane for the viewer to mark, while the pane is open.</summary>
    internal PdfPageRect? MarkedHiddenContentArea => Sidebar.IsHiddenContentSidebarVisible ? HiddenContent.SelectedArea : null;

    /// <summary>The author written into new comments (#2509); empty writes none.</summary>
    public string CommentAuthorName
    {
        get => _annotationWorkflow.AuthorName;
        set => _annotationWorkflow.AuthorName = value;
    }

    /// <summary>
    /// #2493: the open document has a signed signature field, so Check Certificate Signatures has
    /// something to check; the command is disabled otherwise instead of opening an alert to say
    /// there is nothing. Raised with <see cref="IsDocumentLoaded"/>.
    /// </summary>
    public bool HasSignatures => _documentService.HasSignatures;

    /// <inheritdoc cref="FormsFeature.CanSaveFlattenedCopy"/>
    public bool CanSaveFlattenedCopy => _forms.CanSaveFlattenedCopy;

    private void RaiseFormAvailability()
    {
        FormFields.RaiseHasFormFields();
        this.RaisePropertyChanged(nameof(CanSaveFlattenedCopy));
    }

    /// <summary>What the features ask of the page viewer.</summary>
    internal ViewerRequests ViewerRequests => _view.Viewer;

    /// <inheritdoc cref="PageViewFeature.CommandTargetPageIndex"/>
    internal int CommandTargetPageIndex => _view.CommandTargetPageIndex;

    /// <summary>File ▸ Preferences (#2000).</summary>
    public PreferencesActions Preferences { get; }

    internal AssistantPreferencesViewModel? CreateAssistantPreferences() => _panes.CreateAssistantPreferences();

    internal CommentsFeature Comments => _comments;

    internal RedactionFeature Redaction => _redaction;

    /// <inheritdoc cref="FilesFeature.ReadUncommittedFormFieldText"/>
    internal Func<IReadOnlyList<(PdfField Field, string Text)>>? ReadUncommittedFormFieldText
    {
        get => _files.ReadUncommittedFormFieldText;
        set => _files.ReadUncommittedFormFieldText = value;
    }

    /// <summary>
    /// The Open picker, shared by File &gt; Open and by the tab strip's "+"
    /// button (#1628) so both offer the same filters and the same title.
    /// </summary>
    internal Task<IReadOnlyList<string>> PickPdfFilesAsync() => FilePicker.PickDocumentsToOpenAsync(allowMultiple: true);

    public Task LoadDocumentAsync(string filePath) => _files.LoadDocumentAsync(filePath);

    /// <inheritdoc cref="FileDropActions.OpenDroppedFilesAsync"/>
    public Task<bool> OpenDroppedFilesAsync(IReadOnlyList<string> pdfPaths, int droppedItemCount) =>
        FileDrop.OpenDroppedFilesAsync(pdfPaths, droppedItemCount);

    /// <inheritdoc cref="FileDropActions.InsertDroppedFilesAsync"/>
    public Task InsertDroppedFilesAsync(IReadOnlyList<string> paths, int insertAtIndex) =>
        FileDrop.InsertDroppedFilesAsync(paths, insertAtIndex);

    public Task InsertPagesFromFileAsync(string sourcePdfPath, int insertAtIndex) =>
        PageOrganization.InsertPagesFromFilesAsync([sourcePdfPath], insertAtIndex);

    /// <summary>
    /// Test seam for the app's own dialogs (Insert Pages, Combine Files, Document Properties),
    /// like <see cref="PickPdfFilesOverride"/>: it receives the dialog view-model, answers it by
    /// setting its fields and running its Confirm or Cancel command, and returns true.
    /// </summary>
    internal Func<object, Task<bool>>? ShowDialogOverride
    {
        get => _context.AppDialogs.Override;
        set => _context.AppDialogs.Override = value;
    }

    /// <summary>Go to Page (Ctrl+G; Cmd+Option+G on macOS): puts the caret in the status bar's page box (#2315).</summary>
    public ReactiveCommand<Unit, Unit> FocusPageBoxCommand { get; private set; } = null!;

    /// <summary>Raised by Go to Page; the view focuses the page box, which the view-model has no reference to.</summary>
    public event EventHandler? FocusPageBoxRequested;

    internal void FocusPageBox()
    {
        if (IsDocumentLoaded)
            FocusPageBoxRequested?.Invoke(this, EventArgs.Empty);
    }

    private bool _sessionReleased;

    /// <summary>The open document's path; empty when none is open.</summary>
    internal string CurrentFilePath => Document.WorkingPath;

    /// <summary>Ends the session (#2165); the session's DI scope calls this too. Idempotent.</summary>
    public void Dispose() => ReleaseSessionResources();

    /// <summary>
    /// The session is ending: close its document without a prompt (the
    /// caller already asked), and release what the view model owns directly.
    /// Scoped services are released by the session's scope.
    /// </summary>
    internal void ReleaseSessionResources()
    {
        if (_sessionReleased)
            return;
        _sessionReleased = true;
        try
        {
            DocumentClose.CloseDocument();
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            _logger.LogWarning(ex, "Closing the document of an ending session failed");
        }
        _files.Release();
        RecentFiles.Dispose();
        ThumbnailSession.Dispose();
        SignatureNotice.Dispose();
        RepairNotice.Dispose();
        PerformancePrefs.Release();
        _logger.LogInformation("Document session released");
    }

    // Recent Files Management

    internal void AddToRecentFiles(string filePath) => _recentFilesList.Add(filePath);
}
