using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Excise.Avalonia.Controls;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.App.Services.Input;
using Excise.App.ViewModels;
using System;
using System.ComponentModel;

namespace Excise.App.Views;

/// <summary>
/// View wiring that cannot be bound: window events, named controls, drag and
/// drop, keyboard, toast, and overlays laid over named hosts. Session bind,
/// native-menu attach, preference apply and viewer connection live on
/// <see cref="MainWindowSessionBinding"/>, <see cref="MainWindowNativeMenu"/>,
/// <see cref="MainWindowPreferences"/> and <see cref="MainWindowViewerConnection"/>.
/// Search, attachments focus, signature-details, toast, full screen, keyboard,
/// the free-text editor and close live on their own owners. XAML keeps the handler names.
/// The remaining file is still one job: the window's own view mechanics.
/// </summary>
internal partial class MainWindow : Window
{
    private PdfViewerControl? _pdfViewerControl;
    private readonly ISettingsStore _settingsStore;
    private readonly MainWindowPreferences _preferences;
    private readonly MainWindowNativeMenu _nativeMenu;
    private readonly MainWindowSessionBinding _sessionBinding;
    private readonly MainWindowViewerConnection _viewerConnection;
    private readonly MainWindowSearchSurface _searchSurface;
    private readonly MainWindowAttachmentsFocus _attachmentsFocus;
    private readonly MainWindowSignatureDetails _signatureDetails;
    private readonly MainWindowToastSurface _toastSurface;
    private readonly MainWindowFullScreen _fullScreen;
    private readonly MainWindowKeyboard _keyboard;
    private readonly MainWindowFreeTextEditor _freeTextEditor;
    private readonly MainWindowCloseGuard _closeGuard;
    private readonly MainWindowDropSurface _dropSurface;
    private readonly MainWindowPlacement _placement;
    private readonly MainWindowSignatureField _signatureField;
    private readonly MainWindowStickyNoteCard _stickyNoteCard;
    private readonly MainWindowPictureDrop _pictureDrop;
    private readonly MainWindowAreas _areas;
    private readonly MainWindowRedactionReviewSurface _redactionReview;

    internal PdfViewerControl? Viewer =>
        _pdfViewerControl ??= this.FindControl<PdfViewerControl>("PdfViewerControl");

    internal MainWindowPreferences Preferences => _preferences;
    internal MainWindowNativeMenu NativeMenu => _nativeMenu;
    internal MainWindowSessionBinding SessionBinding => _sessionBinding;
    internal MainWindowViewerConnection ViewerConnection => _viewerConnection;
    internal MainWindowToastSurface ToastSurface => _toastSurface;
    internal ISettingsStore SettingsStore => _settingsStore;

    /// <summary>
    /// The viewer and the #1478 cache-trim policy from this window's settings.
    /// App wires the trim coordinator; the window only reports what to wire.
    /// </summary>
    internal (PdfViewerControl? Viewer, Excise.App.Services.CacheTrimPolicy Policy) CacheTrimTarget() =>
        _preferences.CacheTrimTarget();

    /// <summary>
    /// Join (or, with null, leave) the app-wide tile budget every document
    /// window shares (#1551 follow-up). Set by App when the window is created
    /// and cleared when it closes.
    /// </summary>
    internal void UseSharedTileBudget(PdfViewerTileBudget? budget) =>
        _preferences.UseSharedTileBudget(budget);

    /// <summary>
    /// Raised on the UI thread when Preferences → Performance changes the soft
    /// cache-trim policy; App forwards it to the live trim coordinator.
    /// </summary>
    internal event Action<Excise.App.Services.CacheTrimPolicy>? CacheTrimPolicyChanged
    {
        add => _preferences.CacheTrimPolicyChanged += value;
        remove => _preferences.CacheTrimPolicyChanged -= value;
    }

    /// <summary>
    /// Window geometry capture and apply is view state, so it stays here — but
    /// through <see cref="ISettingsStore"/> since #1500 step 2, so a caller can
    /// supply an in-memory store and the window stops writing
    /// <c>window.json</c>. The parameterless constructor keeps the production
    /// (and current test) behaviour: there are 266 <c>new MainWindow { … }</c>
    /// sites, so the file-backed store has to remain the default.
    /// </summary>
    public MainWindow() : this(new FileSettingsStore())
    {
    }

    internal MainWindow(ISettingsStore settingsStore)
    {
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _preferences = new MainWindowPreferences(this, _settingsStore);
        _nativeMenu = new MainWindowNativeMenu(this);
        _sessionBinding = new MainWindowSessionBinding(this);
        _viewerConnection = new MainWindowViewerConnection(this);
        _searchSurface = new MainWindowSearchSurface(this);
        _attachmentsFocus = new MainWindowAttachmentsFocus(this);
        _signatureDetails = new MainWindowSignatureDetails(this);
        _toastSurface = new MainWindowToastSurface(this);
        _fullScreen = new MainWindowFullScreen(this);
        _keyboard = new MainWindowKeyboard(this);
        _freeTextEditor = new MainWindowFreeTextEditor(this);
        _closeGuard = new MainWindowCloseGuard(this);
        _dropSurface = new MainWindowDropSurface(this);
        _placement = new MainWindowPlacement(this);
        _signatureField = new MainWindowSignatureField(this);
        _stickyNoteCard = new MainWindowStickyNoteCard(this);
        _pictureDrop = new MainWindowPictureDrop(this);
        _areas = new MainWindowAreas(this);
        _redactionReview = new MainWindowRedactionReviewSurface(this);

        InitializeComponent();
        InputWhileBusy.Refuse(this, () => DataContext as MainWindowViewModel); // before any other handler
        SelectedTextDrag = new TextDrag();

        // #1788: "click away to collapse" for the sticky-note popup. Tunnel so
        // this runs BEFORE PdfViewerControl's own press handler — the popup is
        // committed first, then the SAME press continues on to place a new
        // note or reopen a different one, so one click can do both.
        var documentArea = this.FindControl<Control>("DocumentArea");
        documentArea?.AddHandler(PointerPressedEvent, OnDocumentAreaPointerPressedTunnel,
            RoutingStrategies.Tunnel);
        if (documentArea != null)
            _placement.WirePlacement(documentArea);
        _stickyNoteCard.WireStickyNoteCard();

        if (OperatingSystem.IsMacOS())
        {
            MainMenuBar.IsVisible = false;
        }

        this.PropertyChanged += (_, e) =>
        {
            if (e.Property == ActualTransparencyLevelProperty)
                AppearanceService.FollowGrantedTranslucency(this);
        };

        // Load and apply window settings (Issue #23)
        _preferences.LoadAndApplyWindowSettings();
        // #2402: Restore from maximized can leave the window huge at 175 % (Windows).
        WindowScalingWorkarounds.KeepRestoreSize(this);

        // Save settings on close, and guard unsaved document changes (#1233)
        this.Closing += (sender, e) => _closeGuard.OnWindowClosing(sender, e);
        AddHandler(TextBox.TextChangedEvent, (_, _) => (DataContext as MainWindowViewModel)?.RecoveryActions.NoteTyping()); // #2664

        // Drag-and-drop a PDF onto the window to open it (#1002). Registered
        // in code rather than as XAML attributes so the DragOver handler that
        // ADVERTISES the drop (without it the OS shows a "no entry" cursor and
        // never delivers a Drop) cannot be separated from the Drop handler
        // itself.
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => ThumbnailsPanel.HideDropLine());

        // Add keyboard handler for Ctrl+C
        this.KeyDown += MainWindow_KeyDown;

        // #1888: reads DataContext fresh on every focus change rather than being wired
        // per-ViewModel, so Cut keeps tracking the focused control across tab switches.
        AddHandler(GotFocusEvent, (sender, e) => _keyboard.OnAnyControlGotFocus(sender, e));

        // #1554: the tab strip binds to the window's tabs, never to the
        // session the window shows; a local null stops it inheriting one.
        DocumentTabStripHost.DataContext = null;
        // Tunnel: Ctrl+Tab must reach the tabs before keyboard navigation
        // treats Tab as a focus move.
        AddHandler(KeyDownEvent, OnTabSwitchKeyDown, RoutingStrategies.Tunnel);

        PropertyChanged += (_, e) => _fullScreen.LeaveFullScreenWithTheWindow(e); // #2316
        Services.MacFullScreenTitleBar.Attach(this, ToolbarRows); // #2554

        // Subscribe to search highlights changes
        this.DataContextChanged += OnDataContextChanged;
        // #1551: a closed window lets go of its session, so the session's
        // memory can be released with it.
        this.Closed += (_, _) =>
        {
            UnbindViewModel();
            // #2165: the viewer owns bitmap caches and token sources; the window's end is its end.
            Viewer?.Dispose();
        };
        this.Opened += (_, _) =>
        {
            _nativeMenu.NoteOpened();
            // After Background, where a document given at launch starts to open (#2547).
            Dispatcher.UIThread.Post(
                () =>
                {
                    (DataContext as MainWindowViewModel)?.RecentFiles.AllowStartScreen();
                    (DataContext as MainWindowViewModel)?.RecoveryActions.FindUnsavedWork(); // #2664
                },
                DispatcherPriority.ContextIdle);
        };
    }

    // #1173/#1888: Edit > Cut acts on the focused text box; page body text has nothing to cut.
    internal static void CutFocusedText(IInputElement? focused)
    {
        if (focused is TextBox { IsReadOnly: false } box)
            box.Cut();
    }

    // Edit > Paste puts the clipboard's text into the focused text box or form field. On macOS
    // the menu's ⌘V reaches AppKit first, so the item, not the text box's own key handler, pastes.
    internal static void PasteFocusedText(IInputElement? focused)
    {
        if (focused is TextBox { IsReadOnly: false } box)
            box.Paste();
    }

    private void OnDragOver(object? sender, DragEventArgs e) => _dropSurface.OnDragOver(sender, e);

    /// <summary>Selected text dragged out of this window (#2462).</summary>
    internal TextDrag SelectedTextDrag { get; }

    private void OnSelectionDragRequested(object? sender, PointerPressedEventArgs press)
    {
        if (DataContext is MainWindowViewModel viewModel)
            _ = SelectedTextDrag.StartAsync(viewModel, press);
    }

    private void OnDrop(object? sender, DragEventArgs e) => _dropSurface.OnDrop(sender, e);

    private void OnDataContextChanged(object? sender, EventArgs e) =>
        _sessionBinding.OnDataContextChanged();

    private void UnbindViewModel() => _sessionBinding.UnbindViewModel();

    internal void Subscribe(MainWindowViewModel viewModel)
    {
        if (_nativeMenu.IsNativeWindowOpened)
            viewModel.RecentFiles.AllowStartScreen(); // #2547: another tab's session; the first waits for Opened

        _preferences.SubscribeAppearance(viewModel, _sessionBinding.Remember);
        _preferences.SubscribePerformance(viewModel, _sessionBinding.Remember);

        // #2890: the Mac's menu bar is not in the window, so its items are turned off while a save or an import works on the document.
        if (OperatingSystem.IsMacOS())
        {
            void TurnMenuBarOffWhileBusy(object? sender, PropertyChangedEventArgs? e) =>
                MainMenuBar.IsEnabled = !viewModel.Document.IsBusy;
            TurnMenuBarOffWhileBusy(null, null);
            viewModel.Document.PropertyChanged += TurnMenuBarOffWhileBusy;
            _sessionBinding.Remember(() => viewModel.Document.PropertyChanged -= TurnMenuBarOffWhileBusy);
        }

        // Subscribe to toast notifications
        var toasts = viewModel.ToastService;
        toasts.ToastRequested += OnToastRequested;
        _sessionBinding.Remember(() => toasts.ToastRequested -= OnToastRequested);
        toasts.ToastDismissed += OnToastDismissed;
        _sessionBinding.Remember(() => toasts.ToastDismissed -= OnToastDismissed);

        // #1563: Document ▸ Attachments moves keyboard focus into the pane.
        viewModel.AttachmentsPane.AttachmentsPaneFocusRequested += OnAttachmentsPaneFocusRequested;
        _sessionBinding.Remember(() => viewModel.AttachmentsPane.AttachmentsPaneFocusRequested -= OnAttachmentsPaneFocusRequested);

        // #2447: Find (menu, native menu or shortcut) focuses the search field.
        EventHandler searchFocusRequested = (_, _) => FocusSearchField(viewModel);
        viewModel.Search.SearchFocusRequested += searchFocusRequested;
        _sessionBinding.Remember(() => viewModel.Search.SearchFocusRequested -= searchFocusRequested);

        // #2315: Go to Page focuses the status bar's page box.
        EventHandler focusPageBoxRequested = (_, _) => FocusPageBox();
        viewModel.FocusPageBoxRequested += focusPageBoxRequested;
        _sessionBinding.Remember(() => viewModel.FocusPageBoxRequested -= focusPageBoxRequested);

        // #1888: Cut is a request to whatever text box has focus; the ViewModel owns
        // no reference to it, only whether CanCutFocusedText makes the menu item live.
        EventHandler cutFocusedTextRequested = (_, _) => CutFocusedText(FocusManager?.GetFocusedElement());
        viewModel.ClipboardEdit.CutFocusedTextRequested += cutFocusedTextRequested;
        _sessionBinding.Remember(() => viewModel.ClipboardEdit.CutFocusedTextRequested -= cutFocusedTextRequested);
        EventHandler pasteFocusedTextRequested = (_, _) => PasteFocusedText(FocusManager?.GetFocusedElement());
        viewModel.ClipboardEdit.PasteFocusedTextRequested += pasteFocusedTextRequested;
        _sessionBinding.Remember(() => viewModel.ClipboardEdit.PasteFocusedTextRequested -= pasteFocusedTextRequested);

        System.ComponentModel.PropertyChangedEventHandler searchChanged = (_, args) =>
        {
            if (args.PropertyName == nameof(viewModel.Search.IsSearchVisible) && !viewModel.Search.IsSearchVisible)
                _areas.ReturnFocusToPageAfterSearch();
        };
        viewModel.Search.PropertyChanged += searchChanged;
        _sessionBinding.Remember(() => viewModel.Search.PropertyChanged -= searchChanged);

        // Subscribe to page changes to update redaction overlays
        System.ComponentModel.PropertyChangedEventHandler pageChanged = (_, args) =>
        {
            if (args.PropertyName == nameof(viewModel.CurrentPageIndex))
            {
                _viewerConnection.UpdateRedactionOverlays();
                ThumbnailsPanel.KeepPageInView(viewModel.CurrentPageIndex);
            }

            // #1794: the card's overlay must track the note's on-screen
            // rect exactly, not just appear/disappear — a zoom change (or the
            // page navigation already covered by the unconditional `null`
            // case above) moves/resizes that rect just as much as opening or
            // closing the popup does.
            if (args.PropertyName is null
                or nameof(viewModel.StickyNotes.StickyNotePopup)
                or nameof(viewModel.ZoomLevel)
                or nameof(viewModel.PageLayout.ViewMode))
            {
                _stickyNoteCard.RepositionStickyNotePopup(viewModel);
            }

            // A closed card or text box takes the focus with it, and no other control gains it.
            if (args.PropertyName is nameof(viewModel.StickyNotes.StickyNotePopup) or nameof(viewModel.Annotations.FreeTextEditor))
                Dispatcher.UIThread.Post(() => _keyboard.NoteWhetherTyping(FocusManager?.GetFocusedElement()), DispatcherPriority.Background);

            // #2455: the text box being typed tracks its page rect the same way.
            if (args.PropertyName is null
                or nameof(viewModel.Annotations.FreeTextEditor)
                or nameof(viewModel.ZoomLevel)
                or nameof(viewModel.PageLayout.ViewMode))
            {
                RepositionFreeTextEditor(viewModel);
            }

            if (args.PropertyName is null
                or nameof(viewModel.Placing.Placement)
                or nameof(viewModel.ZoomLevel)
                or nameof(viewModel.PageLayout.ViewMode)
                or nameof(viewModel.CurrentPageIndex))
            {
                _placement.OnPlacementViewChanged(viewModel, args.PropertyName);
            }
        };
        foreach (var watched in new ViewModelBase[]
                 {
                     viewModel, viewModel.PageLayout, viewModel.StickyNotes, viewModel.Annotations, viewModel.Placing,
                 })
        {
            watched.PropertyChanged += pageChanged;
            _sessionBinding.Remember(() => watched.PropertyChanged -= pageChanged);
        }
    }

    // ── #1554: in-app document tabs ─────────────────────────────────────────

    /// <summary>
    /// The tabs this window holds. The window shows the selected tab's
    /// session; set by the workspace.
    /// </summary>
    internal ViewModels.DocumentTabsViewModel? DocumentTabs
    {
        get => _sessionBinding.DocumentTabs;
        set => _sessionBinding.DocumentTabs = value;
    }

    /// <summary>
    /// Ctrl+Tab / Ctrl+Shift+Tab and Ctrl+PageDown / Ctrl+PageUp switch tabs;
    /// on macOS also Cmd+Shift+] / Cmd+Shift+[. Only with more than one tab,
    /// so Tab keeps moving focus everywhere else.
    /// </summary>
    private void OnTabSwitchKeyDown(object? sender, KeyEventArgs e)
    {
        if (_sessionBinding.DocumentTabs is not { Tabs.Count: > 1 } tabs)
            return;

        var step = Excise.App.Services.Input.TabSwitchGesture.Step(e.Key, e.KeyModifiers, OperatingSystem.IsMacOS());
        if (step == 0)
            return;

        e.Handled = true;
        (step > 0 ? tabs.SelectNextTabCommand : tabs.SelectPreviousTabCommand).Execute().Subscribe();
    }

    /// <summary>
    /// #1584: the headless platform has no native-menu exporter, so the window
    /// never attaches its menu there. Tests set this to run the attach path
    /// anyway (NativeMenu.SetMenu is a no-op without an exporter) and observe
    /// the menu a tab switch leaves on the window.
    /// </summary>
    internal bool AttachesNativeMenuWithoutExporterForTesting
    {
        get => _nativeMenu.AttachesWithoutExporterForTesting;
        set => _nativeMenu.AttachesWithoutExporterForTesting = value;
    }

    internal static double VerticalFraction(PdfViewerViewportDiagnostics viewport) =>
        MainWindowSessionBinding.VerticalFraction(viewport);

    /// <summary>The matches to redact are listed (#2568): the keyboard goes to the chosen one, so arrows and Space work.</summary>
    internal void OnRedactionReviewReady(object? sender, EventArgs e) =>
        _redactionReview.OnRedactionReviewReady(sender, e);

    /// <summary>A click on the match already chosen goes back to it, as for comments.</summary>
    private void OnReviewedMatchTapped(object? sender, TappedEventArgs e) =>
        _redactionReview.OnReviewedMatchTapped(sender, e);

    private void OnStampChosen(object? sender, RoutedEventArgs e) => _placement.OnStampChosen(sender, e);

    /// <summary>
    /// Document ▸ Attachments (#1563): the ViewModel has already shown the
    /// pane; move keyboard focus into it once layout has made it visible.
    /// </summary>
    internal void FocusAttachmentsList() => AttachmentsPanel.FocusList();

    private void OnAttachmentsPaneFocusRequested(object? sender, EventArgs e) =>
        _attachmentsFocus.OnAttachmentsPaneFocusRequested(sender, e);

    /// <summary>
    /// A click on a search result jumps to it even when the row is already the selected one
    /// (the user scrolled away and wants to go back): the selection binding only sees changes.
    /// </summary>
    private void OnSearchResultTapped(object? sender, TappedEventArgs e) =>
        _searchSurface.OnSearchResultTapped(sender, e);

    /// <summary>
    /// Enter inside the search box searches at once (skips the debounce), then goes to
    /// the next match, or with Shift the previous one (#2600). Escape closes the search bar.
    /// </summary>
    private void OnSearchTextBoxKeyDown(object? sender, KeyEventArgs e) =>
        _searchSurface.OnSearchTextBoxKeyDown(sender, e);

    internal bool IsFullScreen => _fullScreen.IsFullScreen;
    internal bool? DarkPages
    {
        get => _fullScreen.DarkPages;
        set => _fullScreen.DarkPages = value;
    }

    /// <summary>
    /// The window follows View ▸ Full Screen (#2316). Leaving puts back the state it had, which on
    /// macOS can be full screen too: the green button keeps the toolbar, this command hides it.
    /// </summary>
    internal void OnViewingModeChanged(MainWindowViewModel viewModel, PropertyChangedEventArgs e) =>
        _fullScreen.OnViewingModeChanged(viewModel, e);

    private void MainWindow_KeyDown(object? sender, KeyEventArgs e) =>
        _keyboard.OnKeyDown(sender, e);

    /// <summary>#2315: Go to Page puts the caret in the status bar's page box, its text selected.</summary>
    private void FocusPageBox() => _keyboard.FocusPageBox();

    /// <summary>#2315: leaving the page box without Enter shows the current page again.</summary>
    private void OnPageNumberBoxLostFocus(object? sender, RoutedEventArgs e) =>
        _keyboard.OnPageNumberBoxLostFocus(sender, e);

    /// <summary>#2447: Find puts the caret in the search field, its text selected, however it was asked for.</summary>
    private void FocusSearchField(MainWindowViewModel viewModel) =>
        _searchSurface.FocusSearchField(viewModel);

    // ==================================================================================
    // PDF VIEWER CONTROL EVENT HANDLERS
    // ==================================================================================

    /// <summary>
    /// Light-dismiss for the sticky-note popup (#1788): any press on the
    /// document area while a popup is open commits it, UNLESS the press
    /// landed inside the popup itself (typing, or its own commit affordance).
    /// Registered Tunnel in the constructor so this runs before
    /// PdfViewerControl sees the same press — see that registration's comment.
    /// </summary>
    private void OnDocumentAreaPointerPressedTunnel(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel)
            return;

        if (viewModel.Placing.Placement != null)
        {
            _placement.OnPlacementPressed(viewModel, e);
            return;
        }
        _signatureField.NoteSignatureFieldPress(viewModel, e);

        // #2455: the text box being typed ends the same way, on a press outside it.
        if (viewModel.Annotations.FreeTextEditor != null && !PressedInside("FreeTextEditorHost", e))
            _ = viewModel.Annotations.CommitOpenFreeTextEditorAsync();

        // The card is on its own layer over this area (#1647), so a press here is outside it.
        if (viewModel.StickyNotes.StickyNotePopup != null)
            viewModel.StickyNotes.CommitOpenStickyNotePopup();
    }

    internal bool PressedInside(string hostName, PointerPressedEventArgs e)
    {
        var host = this.FindControl<Border>(hostName);
        return host != null && e.Source is Visual sourceVisual &&
            (ReferenceEquals(sourceVisual, host) || sourceVisual.GetVisualAncestors().Contains(host));
    }

    /// <summary>
    /// Lays the text-box editor (#2455) over the box's on-screen rect, with the font size and
    /// 2 pt inset the saved FreeText appearance uses (<c>PdfAnnotationAuthoring</c>), scaled to
    /// the zoom, so the text does not move when it becomes an annotation.
    /// </summary>
    internal void RepositionFreeTextEditor(MainWindowViewModel viewModel) =>
        _freeTextEditor.RepositionFreeTextEditor(viewModel);

    private void OnPageChanged(object? sender, PageChangedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel)
            return;

        // #1554: while the viewer swaps documents it reports pages of its own
        // rebuild; the incoming tab's page is the view model's, not those.
        if (_sessionBinding.SwitchingSession)
            return;

        // Update ViewModel page index (convert from 1-based to 0-based)
        viewModel.CurrentPageIndex = e.PageNumber - 1;
    }

    private void OnToastRequested(object? sender, Excise.App.Services.ToastService.ToastEventArgs e) =>
        _toastSurface.OnToastRequested(sender, e);

    private void OnToastDismissed(object? sender, Excise.App.Services.ToastService.ToastEventArgs e) =>
        _toastSurface.OnToastDismissed(sender, e);

    private void OnUnsavedWorkNoticeAction(object? sender, EventArgs e) =>
        _toastSurface.OnUnsavedWorkNoticeAction(sender, e);

    private void OnSignatureDetailsRequested(object? sender, EventArgs e) =>
        _signatureDetails.OnSignatureDetailsRequested(sender, e);

    private void OnSafetyDetailsRequested(object? sender, EventArgs e) =>
        _ = (DataContext as MainWindowViewModel)?.RepairNotice.ShowDetailsAsync();

    private void OnSaveCleanedCopyRequested(object? sender, EventArgs e) =>
        _ = (DataContext as MainWindowViewModel)?.RepairNotice.SaveCleanedCopyAsync();

    private void OnStopXfaScripts(object? sender, EventArgs e) =>
        (DataContext as MainWindowViewModel)?.FormFields.XfaRuns.StopCommand.Execute().Subscribe();

    private void OnToastActionRequested(object? sender, EventArgs e) =>
        _toastSurface.OnToastActionRequested(sender, e);

    /// <summary>Close the toast now.</summary>
    internal void CloseToast() => _toastSurface.CloseToast();

    internal void RepositionStickyNotePopup(MainWindowViewModel viewModel) =>
        _stickyNoteCard.RepositionStickyNotePopup(viewModel);

    internal void FollowPlacementAfterScroll(MainWindowViewModel viewModel) =>
        _placement.FollowPlacementAfterScroll(viewModel);

    internal bool TryMoveBetweenAreas(WindowShortcut action) => _areas.TryMoveBetweenAreas(action);

    internal bool OfferPictureChoices(MainWindowViewModel viewModel, System.Collections.Generic.IReadOnlyList<global::Avalonia.Platform.Storage.IStorageItem> files, DragEventArgs e) =>
        _pictureDrop.OfferPictureChoices(viewModel, files, e);

    internal ContextMenu? PictureDropMenu => _pictureDrop.PictureDropMenu;

    internal void OnSignatureFieldReleased(object? sender, PointerReleasedEventArgs e) =>
        _signatureField.OnSignatureFieldReleased(sender, e);

    internal static MenuFlyout SignatureFieldMenu(MainWindowViewModel viewModel, int pageNumber, Excise.Core.Document.PdfField field) =>
        MainWindowSignatureField.SignatureFieldMenu(viewModel, pageNumber, field);

    internal static Excise.Objects.Primitives.PdfRectangle ResizedCard(Excise.Objects.Primitives.PdfRectangle card, double width, double height, int rotation) =>
        MainWindowStickyNoteCard.ResizedCard(card, width, height, rotation);

    internal ThumbnailsPaneView Thumbnails => ThumbnailsPanel;
}
