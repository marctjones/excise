using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Excise.Avalonia.Controls;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Services.Host;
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

    // Single reusable UI-thread timer for toast auto-dismiss. A DispatcherTimer
    // (vs System.Timers.Timer) ticks on the dispatcher itself, so it stops when
    // the dispatcher stops and never marshals a callback (Dispatcher.InvokeAsync)
    // into a torn-down/foreign dispatcher. The old per-toast wall-clock timer
    // posted its dismiss continuation 5s later from a ThreadPool thread — often
    // after the owning test had finished — which deadlocked the headless
    // dispatcher under --blame-hang-timeout and made GUI tests (e.g.
    // CtrlS_SavesFile) flaky. See the KeyboardShortcutTests quarantine.
    private DispatcherTimer? _toastTimer;
    private Excise.App.Services.ToastService.ToastEventArgs? _shownToast;

    internal PdfViewerControl? Viewer =>
        _pdfViewerControl ??= this.FindControl<PdfViewerControl>("PdfViewerControl");

    internal MainWindowPreferences Preferences => _preferences;
    internal MainWindowNativeMenu NativeMenu => _nativeMenu;
    internal MainWindowSessionBinding SessionBinding => _sessionBinding;
    internal MainWindowViewerConnection ViewerConnection => _viewerConnection;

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

        InitializeComponent();
        SelectedTextDrag = new TextDrag();

        // #1788: "click away to collapse" for the sticky-note popup. Tunnel so
        // this runs BEFORE PdfViewerControl's own press handler — the popup is
        // committed first, then the SAME press continues on to place a new
        // note or reopen a different one, so one click can do both.
        var documentArea = this.FindControl<Control>("DocumentArea");
        documentArea?.AddHandler(PointerPressedEvent, OnDocumentAreaPointerPressedTunnel,
            RoutingStrategies.Tunnel);
        if (documentArea != null)
            WirePlacement(documentArea);
        WireStickyNoteCard();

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
        this.Closing += OnWindowClosing;
        AddHandler(TextBox.TextChangedEvent, (_, _) => (DataContext as MainWindowViewModel)?.NoteTyping()); // #2664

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
        AddHandler(GotFocusEvent, OnAnyControlGotFocus);

        // #1554: the tab strip binds to the window's tabs, never to the
        // session the window shows; a local null stops it inheriting one.
        DocumentTabStripHost.DataContext = null;
        // Tunnel: Ctrl+Tab must reach the tabs before keyboard navigation
        // treats Tab as a focus move.
        AddHandler(KeyDownEvent, OnTabSwitchKeyDown, RoutingStrategies.Tunnel);

        PropertyChanged += (_, e) => LeaveFullScreenWithTheWindow(e); // #2316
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
                    (DataContext as MainWindowViewModel)?.AllowStartScreen();
                    (DataContext as MainWindowViewModel)?.FindUnsavedWork(); // #2664
                },
                DispatcherPriority.ContextIdle);
        };
    }

    /// <summary>
    /// Set once the user has answered the unsaved-changes prompt and chosen to
    /// proceed, so the programmatic re-close does not ask again. Without it the
    /// re-issued <see cref="Window.Close"/> would re-enter this handler and
    /// prompt forever.
    /// </summary>
    private bool _closeApproved;

    /// <summary>
    /// #1233. <see cref="Window.Closing"/> is synchronous and the prompt is
    /// not, so the only workable shape is: cancel this close, ask, and re-issue
    /// the close if the answer allows it.
    /// </summary>
    /// <remarks>
    /// This stays in code-behind because cancelling a routed window event and
    /// re-invoking <c>Close()</c> is view mechanics that a ViewModel has no
    /// handle on. Every DECISION — whether anything is dirty, how a save is
    /// routed so an original is preserved, what a failed save means — belongs
    /// to <see cref="MainWindowViewModel.ConfirmDiscardUnsavedChangesAsync"/>
    /// and is tested there.
    /// </remarks>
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

    // #1888: whatever gains focus tells the current tab's ViewModel whether Cut has
    // something to act on; nothing here decides what Cut does, only whether it can run.
    private void OnAnyControlGotFocus(object? sender, FocusChangedEventArgs e) => NoteWhetherTyping(e.NewFocusedElement);

    private void NoteWhetherTyping(IInputElement? focused)
    {
        if (DataContext is MainWindowViewModel vm)
        {
            var editable = focused is TextBox { IsReadOnly: false, IsEffectivelyVisible: true };
            vm.CanCutFocusedText = editable;
            vm.CanPasteFocusedText = editable;
        }
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (!_closeApproved)
            (DataContext as MainWindowViewModel)?.FinishTypingOnPage();

        if (!_closeApproved && HasUnsavedChanges)
        {
            e.Cancel = true;

            // Fire-and-forget deliberately: the handler must return
            // synchronously with Cancel set, and the continuation re-enters
            // Close() on the UI thread once the user has answered.
            _ = PromptThenCloseAsync();
            return;
        }

        // #1546: a Windows print job still being sent is aborted, best
        // effort, rather than left for the process exit to cut short.
        (DataContext as MainWindowViewModel)?.CancelPrintInProgress();
        PersistWindowStateOnClose();
    }

    /// <summary>
    /// Whether closing would lose changes: in any of this window's tabs (#1554), or in the one
    /// session it shows. A window whose tabs were all merged elsewhere holds nothing, even though
    /// it still shows the last of them until it closes.
    /// </summary>
    private bool HasUnsavedChanges => _sessionBinding.HasUnsavedChanges;

    private async System.Threading.Tasks.Task PromptThenCloseAsync()
    {
        try
        {
            var proceed = _sessionBinding.DocumentTabs is { } tabs
                ? await tabs.ConfirmDiscardAllAsync("close this window")
                : DataContext is not MainWindowViewModel { HasUnsavedDocumentChanges: true } viewModel
                    || await viewModel.ConfirmDiscardUnsavedChangesAsync("close this window");
            if (!proceed)
                return;

            _closeApproved = true;
            Close();
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            // Nothing awaits this continuation, so an escaping exception would
            // be an unobserved task: the window would silently stay open with
            // no diagnostic. Fail toward keeping the document (do NOT set
            // _closeApproved) but say why.
            System.Diagnostics.Debug.WriteLine($"Unsaved-changes close prompt failed: {ex}");
        }
#pragma warning restore CA1031
    }

    private void PersistWindowStateOnClose()
    {
        // Through the store, never by saving the startup snapshot: saving that
        // would revert a Preferences save and every document state written since.
        var viewModel = DataContext as MainWindowViewModel;

        _settingsStore.Update(settings =>
        {
            viewModel?.WriteWindowStateTo(settings);
            settings.CaptureFrom(this);
        });
        // Cancel any pending toast auto-dismiss so nothing is left queued on
        // the dispatcher when the window/test tears down.
        _toastTimer?.Stop();
    }

    /// <summary>
    /// Advertise that a file drag is acceptable (#1002).
    /// </summary>
    /// <remarks>
    /// Required, not optional: with no DragOver handler setting an effect, the
    /// platform treats the drag as rejected, shows a "not allowed" cursor and
    /// never raises Drop — the feature would look unimplemented while the Drop
    /// handler sat there correctly written.
    /// </remarks>
    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        // Pages dragged out of Excise go between thumbnails; there is no file to open (#2462).
        if (e.DragEffects == DragDropEffects.Copy && ThumbnailsPanel.DragOver(e) == null && ThumbnailDrag.IsActive)
            e.DragEffects = DragDropEffects.None;
        e.Handled = true;
    }

    /// <summary>Selected text dragged out of this window (#2462).</summary>
    internal TextDrag SelectedTextDrag { get; }

    private void OnSelectionDragRequested(object? sender, PointerPressedEventArgs press)
    {
        if (DataContext is MainWindowViewModel viewModel)
            _ = SelectedTextDrag.StartAsync(viewModel, press);
    }

    /// <summary>
    /// Adapter only: turn the drag payload into storage items and hand them to
    /// the ViewModel, which owns every decision (#1002).
    /// </summary>
    private void OnDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        var insertAt = ThumbnailsPanel.Drop(e);

        if (DataContext is not MainWindowViewModel viewModel)
            return;

        // Back in the strip they came from: the pages move, they are not copied (#2462).
        if (insertAt is { } moveTo && ThumbnailsPanel.PagesDrag.PagesFrom(viewModel) is { } own)
        {
            _ = ThumbnailsPanel.MovePagesAsync(viewModel, own, moveTo);
            return;
        }

        var files = e.DataTransfer.TryGetFiles();
        if (files == null)
            return;

        if (insertAt == null && OfferPictureChoices(viewModel, [.. files], e))
            return;

        _ = AcceptDroppedFilesAsync(viewModel, [.. files], insertAt);
    }

    private static async System.Threading.Tasks.Task AcceptDroppedFilesAsync(
        MainWindowViewModel viewModel,
        System.Collections.Generic.IReadOnlyList<global::Avalonia.Platform.Storage.IStorageItem> files,
        int? insertAt)
    {
        try
        {
            if (insertAt is { } index)
            {
                await viewModel.InsertDroppedFilesAsync(Services.DroppedPdfResolver.ResolvePageFiles(files), index);
                return;
            }

            await viewModel.OpenDroppedFilesAsync(Services.DroppedPdfResolver.ResolvePageFiles(files), files.Count);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            // Drop delivers no place to await, so an escaping exception would
            // be an unobserved task and the drop would look ignored.
            System.Diagnostics.Debug.WriteLine($"Drop failed: {ex}");
        }
#pragma warning restore CA1031
    }

    private void OnDataContextChanged(object? sender, EventArgs e) =>
        _sessionBinding.OnDataContextChanged();

    private void UnbindViewModel() => _sessionBinding.UnbindViewModel();

    internal void Subscribe(MainWindowViewModel viewModel)
    {
        if (_nativeMenu.IsNativeWindowOpened)
            viewModel.AllowStartScreen(); // #2547: another tab's session; the first waits for Opened

        _preferences.SubscribeAppearance(viewModel, _sessionBinding.Remember);
        _preferences.SubscribePerformance(viewModel, _sessionBinding.Remember);

        // Subscribe to toast notifications
        var toasts = viewModel.ToastService;
        toasts.ToastRequested += OnToastRequested;
        _sessionBinding.Remember(() => toasts.ToastRequested -= OnToastRequested);
        toasts.ToastDismissed += OnToastDismissed;
        _sessionBinding.Remember(() => toasts.ToastDismissed -= OnToastDismissed);

        _viewerConnection.Connect(viewModel);

        // #1563: Document ▸ Attachments moves keyboard focus into the pane.
        viewModel.AttachmentsPaneFocusRequested += OnAttachmentsPaneFocusRequested;
        _sessionBinding.Remember(() => viewModel.AttachmentsPaneFocusRequested -= OnAttachmentsPaneFocusRequested);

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
        viewModel.CutFocusedTextRequested += cutFocusedTextRequested;
        _sessionBinding.Remember(() => viewModel.CutFocusedTextRequested -= cutFocusedTextRequested);
        EventHandler pasteFocusedTextRequested = (_, _) => PasteFocusedText(FocusManager?.GetFocusedElement());
        viewModel.PasteFocusedTextRequested += pasteFocusedTextRequested;
        _sessionBinding.Remember(() => viewModel.PasteFocusedTextRequested -= pasteFocusedTextRequested);

        // Subscribe to page changes to update redaction overlays
        System.ComponentModel.PropertyChangedEventHandler pageChanged = (_, args) =>
        {
            if (args.PropertyName == nameof(viewModel.CurrentPageIndex))
            {
                _viewerConnection.UpdateRedactionOverlays();
                ThumbnailsPanel.KeepPageInView(viewModel.CurrentPageIndex);
            }

            if (args.PropertyName == nameof(viewModel.IsSearchVisible) && !viewModel.IsSearchVisible)
                ReturnFocusToPageAfterSearch();

            // #1794: the card's overlay must track the note's on-screen
            // rect exactly, not just appear/disappear — a zoom change (or the
            // page navigation already covered by the unconditional `null`
            // case above) moves/resizes that rect just as much as opening or
            // closing the popup does.
            if (args.PropertyName is null
                or nameof(viewModel.StickyNotePopup)
                or nameof(viewModel.ZoomLevel)
                or nameof(viewModel.ViewMode))
            {
                RepositionStickyNotePopup(viewModel);
            }

            // A closed card or text box takes the focus with it, and no other control gains it.
            if (args.PropertyName is nameof(viewModel.StickyNotePopup) or nameof(viewModel.FreeTextEditor))
                Dispatcher.UIThread.Post(() => NoteWhetherTyping(FocusManager?.GetFocusedElement()), DispatcherPriority.Background);

            // #2455: the text box being typed tracks its page rect the same way.
            if (args.PropertyName is null
                or nameof(viewModel.FreeTextEditor)
                or nameof(viewModel.ZoomLevel)
                or nameof(viewModel.ViewMode))
            {
                RepositionFreeTextEditor(viewModel);
            }

            if (args.PropertyName is null
                or nameof(viewModel.Placement)
                or nameof(viewModel.ZoomLevel)
                or nameof(viewModel.ViewMode)
                or nameof(viewModel.CurrentPageIndex))
            {
                OnPlacementViewChanged(viewModel, args.PropertyName);
            }
        };
        viewModel.PropertyChanged += pageChanged;
        _sessionBinding.Remember(() => viewModel.PropertyChanged -= pageChanged);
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

    /// <summary>#1650: the page filling the viewport, for "current page" commands.</summary>
    internal int? MostVisibleViewerPage() => Viewer?.MostVisiblePage;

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
    internal void OnRedactionReviewReady(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!RedactionReviewList.IsEffectivelyVisible || RedactionReviewList.SelectedIndex < 0)
                return;
            RedactionReviewList.ScrollIntoView(RedactionReviewList.SelectedIndex);
            RedactionReviewList.UpdateLayout();
            RedactionReviewList.ContainerFromIndex(RedactionReviewList.SelectedIndex)?.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Background);
    }

    /// <summary>A click on the match already chosen goes back to it, as for comments.</summary>
    private void OnReviewedMatchTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel && (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) != null)
            viewModel.RedactionReview.RevealSelected();
    }

    /// <summary>
    /// Document ▸ Attachments (#1563): the ViewModel has already shown the
    /// pane; move keyboard focus into it once layout has made it visible.
    /// </summary>
    private void OnAttachmentsPaneFocusRequested(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(AttachmentsPanel.FocusList, DispatcherPriority.Background);

    /// <summary>
    /// A click on a search result jumps to it even when the row is already the selected one
    /// (the user scrolled away and wants to go back): the selection binding only sees changes.
    /// </summary>
    private void OnSearchResultTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm
            && (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is SearchMatch match)
            vm.JumpToSearchMatch(match);
    }

    /// <summary>
    /// Enter inside the search box searches at once (skips the debounce), then goes to
    /// the next match, or with Shift the previous one (#2600). Escape closes the search bar.
    /// </summary>
    private void OnSearchTextBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;

        if (e.Key == Key.Enter)
        {
            vm.Search.FindFromSearchBox(backwards: e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            vm.CloseSearchCommand?.Execute().Subscribe();
            e.Handled = true;
        }
    }

    internal bool IsFullScreen => _isFullScreen;
    internal bool? DarkPages
    {
        get => _isDarkPages;
        set => _isDarkPages = value;
    }

    private bool _isFullScreen;
    private bool? _isDarkPages; // null until the first session has restored it
    private WindowState _stateBeforeFullScreen;

    /// <summary>
    /// The window follows View ▸ Full Screen (#2316). Leaving puts back the state it had, which on
    /// macOS can be full screen too: the green button keeps the toolbar, this command hides it.
    /// </summary>
    internal void OnViewingModeChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.IsDarkPages))
            _isDarkPages = (sender as MainWindowViewModel)?.IsDarkPages;
        if (e.PropertyName == nameof(MainWindowViewModel.ShownViewRotation))
        {
            // #2324: these are laid out once, where the page was; the viewer turns it in this same turn.
            Dispatcher.UIThread.Post(() =>
            {
                _viewerConnection.UpdateSearchHighlightsCanvas();
                _viewerConnection.UpdateRedactionOverlays();
            });
        }
        if (e.PropertyName != nameof(MainWindowViewModel.IsFullScreen)
            || sender is not MainWindowViewModel viewModel || viewModel.IsFullScreen == _isFullScreen)
            return;
        _isFullScreen = viewModel.IsFullScreen;
        if (_isFullScreen)
        {
            _stateBeforeFullScreen = WindowState;
            WindowState = WindowState.FullScreen;
            // The control that had the focus may be hidden now, and the keys go to the focused one.
            Viewer?.Focus();
        }
        else if (WindowState == WindowState.FullScreen)
        {
            WindowState = _stateBeforeFullScreen;
        }
    }

    /// <summary>The system took the window out of full screen (a gesture, the green button): bring the toolbar back.</summary>
    private void LeaveFullScreenWithTheWindow(AvaloniaPropertyChangedEventArgs e)
    {
        if (_isFullScreen && e.Property == WindowStateProperty
            && e.GetOldValue<WindowState>() == WindowState.FullScreen
            && DataContext is MainWindowViewModel viewModel)
            viewModel.IsFullScreen = false;
    }

    private void MainWindow_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || DataContext is not MainWindowViewModel viewModel)
            return;

        var focused = FocusManager.GetFocusedElement();
        var action = Excise.App.Services.Input.WindowShortcutResolver.Resolve(e.Key, e.KeyModifiers,
            new(viewModel.IsSearchVisible, viewModel.IsRedactionMode, viewModel.CanCopyText,
                focused is TextBox, focused is ComboBox, viewModel.ArmedAnnotationTool is not null || viewModel.IsCropMode || viewModel.IsCopyAreaMode || viewModel.Placement is not null, viewModel.IsFullScreen,
                viewModel.AnnotationSelection.Selected is not null),
            OperatingSystem.IsMacOS());
        if (action == Excise.App.Services.Input.WindowShortcut.None)
            return;

        if (!TryMoveBetweenAreas(action))
            viewModel.ExecuteWindowShortcut(action);

        e.Handled = true;
    }

    /// <summary>#2315: Go to Page puts the caret in the status bar's page box, its text selected.</summary>
    private void FocusPageBox()
    {
        var box = this.FindControl<TextBox>("PageNumberBox");
        if (box is not { IsEffectivelyVisible: true })
            return;
        box.Focus();
        box.SelectAll();
    }

    /// <summary>#2315: leaving the page box without Enter shows the current page again.</summary>
    private void OnPageNumberBoxLostFocus(object? sender, RoutedEventArgs e) =>
        (DataContext as MainWindowViewModel)?.Navigation.RefreshPageBox();

    /// <summary>#2447: Find puts the caret in the search field, its text selected, however it was asked for.</summary>
    private void FocusSearchField(MainWindowViewModel viewModel)
    {
        if (!viewModel.IsSearchVisible)
            return;
        var searchBox = this.FindControl<TextBox>("SearchTextBox");
        // Visibility just changed: retain the original deferred focus/select-all after layout.
        Dispatcher.UIThread.Post(() =>
        {
            searchBox?.Focus();
            searchBox?.SelectAll();
        }, DispatcherPriority.Background);
    }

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

        if (viewModel.Placement != null)
        {
            OnPlacementPressed(viewModel, e);
            return;
        }
        NoteSignatureFieldPress(viewModel, e);

        // #2455: the text box being typed ends the same way, on a press outside it.
        if (viewModel.FreeTextEditor != null && !PressedInside("FreeTextEditorHost", e))
            _ = viewModel.CommitOpenFreeTextEditorAsync();

        // The card is on its own layer over this area (#1647), so a press here is outside it.
        if (viewModel.StickyNotePopup != null)
            viewModel.CommitOpenStickyNotePopup();
    }

    private bool PressedInside(string hostName, PointerPressedEventArgs e)
    {
        var host = this.FindControl<Border>(hostName);
        return host != null && e.Source is Visual sourceVisual &&
            (ReferenceEquals(sourceVisual, host) || sourceVisual.GetVisualAncestors().Contains(host));
    }

    /// <summary>
    /// Lays the text-box editor (#2455) over the box's on-screen rect, with the font size and
    /// 2 pt inset the saved FreeText appearance uses (<c>PdfAnnotationAuthoring</c>), scaled to
    /// the zoom, so the text does not move when it becomes an annotation.
    /// <see cref="PdfViewerControl.GetViewerPositionForPageRect"/> is the one coordinate
    /// conversion; the scale is the ratio of the rect it returns to the rect in points.
    /// </summary>
    internal void RepositionFreeTextEditor(MainWindowViewModel viewModel)
    {
        var editor = viewModel.FreeTextEditor;
        if (editor == null)
            return;

        var host = this.FindControl<Border>("FreeTextEditorHost");
        var documentArea = this.FindControl<Control>("DocumentArea");
        if (host == null || documentArea == null || Viewer == null)
            return;

        var dips = Viewer.GetViewerPositionForPageRect(editor.PageNumber, editor.Rect);
        if (dips == null)
            return;

        var anchor = new Point(dips.Value.Left, dips.Value.Top);
        var inDocumentArea = Viewer.TranslatePoint(anchor, documentArea) ?? anchor;
        // Not clamped to the area: a box scrolled half out of view stays on its page.
        host.Margin = new Thickness(inDocumentArea.X, inDocumentArea.Y, 0, 0);

        // The viewer only ever enlarges a rect it maps (to a minimum editing size), so the smaller
        // of the two ratios is the zoom.
        var points = editor.Rect.Normalize();
        var scale = points.Width > 0 && points.Height > 0
            ? Math.Min(dips.Value.Width / points.Width, dips.Value.Height / points.Height)
            : 1;
        editor.BoxWidthDips = Math.Max(1, dips.Value.Width);
        editor.BoxHeightDips = Math.Max(1, dips.Value.Height);
        editor.FontSizeDips = Math.Max(1, editor.FontSizePoints * scale);
        if (host.Child is ContentControl { Presenter.Child: Control view } &&
            view.FindControl<TextBox>("FreeTextBox") is { } textBox)
        {
            // The appearance puts the first baseline 0.8 font sizes below the inset; the text
            // box puts it one ascent below its top padding. Match them, so the text does not
            // ride up to the box's edge while typing and then jump when it is saved.
            var inset = FreeTextInsetPoints * scale;
            var top = inset + 0.8 * editor.FontSizeDips - AscentDips(textBox, editor.FontSizeDips);
            textBox.Padding = new Thickness(inset, Math.Max(0, top), inset, inset);
        }
    }

    /// <summary>The ascent, in DIPs, of the first font of <paramref name="textBox"/>'s family that resolves.</summary>
    private static double AscentDips(TextBox textBox, double fontSize)
    {
        var typeface = new Typeface(textBox.FontFamily, textBox.FontStyle, textBox.FontWeight);
        return FontManager.Current.TryGetGlyphTypeface(typeface, out var glyphs) && glyphs.Metrics.DesignEmHeight > 0
            ? -glyphs.Metrics.Ascent * fontSize / glyphs.Metrics.DesignEmHeight
            : 0.8 * fontSize;
    }

    /// <summary>The FreeText appearance's text inset in points: no border plus 2 pt (<c>BuildFreeTextAppearanceStream</c>).</summary>
    private const double FreeTextInsetPoints = 2;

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

    /// <summary>
    /// Handle toast notifications from the ViewModel.
    /// Shows a notice for 5 seconds, or 8 when it has a button to press, then auto-dismisses.
    /// </summary>
    private void OnToastRequested(object? sender, Excise.App.Services.ToastService.ToastEventArgs e)
    {
        try
        {
            var notice = this.FindControl<Excise.App.Controls.NoticeBar>("ToastInfoBar");
            if (notice == null)
                return;

            notice.Severity = e.Severity switch
            {
                Excise.App.Services.ToastService.ToastSeverity.Error => Excise.App.Models.NoticeSeverity.Error,
                Excise.App.Services.ToastService.ToastSeverity.Warning => Excise.App.Models.NoticeSeverity.Warning,
                Excise.App.Services.ToastService.ToastSeverity.Success => Excise.App.Models.NoticeSeverity.Success,
                _ => Excise.App.Models.NoticeSeverity.Informational
            };
            notice.Title = e.Message;
            notice.Message = e.Details;
            notice.ActionLabel = e.Action?.Label;
            notice.IsOpen = true;
            _shownToast = e;

            // Auto-dismiss using a single reusable UI-thread
            // timer. Restarting an existing timer (rather than spawning a new
            // System.Timers.Timer per toast) means at most one pending dismiss
            // exists, it runs on the dispatcher, and it cannot leak a callback
            // past the dispatcher's lifetime — which is what made headless GUI
            // tests flaky.
            _toastTimer ??= CreateToastTimer(notice);
            _toastTimer.Stop();
            _toastTimer.Interval = TimeSpan.FromSeconds(e.Action == null ? 5 : 8);
            _toastTimer.Start();
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            System.Console.WriteLine($"Error displaying toast: {ex.Message}");
        }
#pragma warning restore CA1031
    }

    /// <summary>What a toast says or offers is out of date: close it, unless another has replaced it.</summary>
    private void OnToastDismissed(object? sender, Excise.App.Services.ToastService.ToastEventArgs e)
    {
        if (ReferenceEquals(e, _shownToast))
            CloseToast();
    }

    private void OnUnsavedWorkNoticeAction(object? sender, EventArgs e) =>
        _ = (DataContext as MainWindowViewModel)?.ActOnUnsavedWorkNoticeAsync();

    /// <summary>The toast's button (#2598): the toast goes first, so its button works once.</summary>
    private void OnSignatureDetailsRequested(object? sender, EventArgs e) =>
        _ = (DataContext as MainWindowViewModel)?.ShowSignatureDetailsAsync();

    private void OnToastActionRequested(object? sender, EventArgs e)
    {
        var action = _shownToast?.Action;
        CloseToast();
        _ = action?.RunAsync();
    }

    /// <summary>Close the toast now.</summary>
    internal void CloseToast()
    {
        _toastTimer?.Stop();
        _shownToast = null;
        if (this.FindControl<Excise.App.Controls.NoticeBar>("ToastInfoBar") is { } notice)
            notice.IsOpen = false;
    }

    /// <summary>
    /// Build the reusable toast auto-dismiss timer. It runs on the UI thread, so it is inherently
    /// bound to the dispatcher's lifetime — no cross-thread marshaling, nothing left to drain at
    /// teardown. A toast with a button waits while the pointer or the keyboard focus is on it.
    /// </summary>
    private DispatcherTimer CreateToastTimer(Excise.App.Controls.NoticeBar notice)
    {
        var timer = new DispatcherTimer();
        timer.Tick += (_, _) =>
        {
            if (_shownToast?.Action == null || !(notice.IsPointerOver || notice.IsKeyboardFocusWithin))
                CloseToast();
        };
        return timer;
    }
}
