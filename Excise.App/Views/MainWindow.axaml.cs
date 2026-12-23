using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.App.ViewModels;
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;

namespace Excise.App.Views;

internal partial class MainWindow : Window
{
    private PdfViewerControl? _pdfViewerControl;
    private readonly ISettingsStore _settingsStore;
    private readonly WindowSettings _windowSettings;
    // #1584: ONE native menu for the window's life. Avalonia.Native throws if
    // a window is given a second NativeMenu instance. #2473: it mirrors
    // MainMenuBar, whose bindings follow a tab switch (see MacNativeMenuBuilder).
    private NativeMenu? _nativeMenu;
    private bool _isNativeWindowOpened;
    private bool _nativeMenuAttachScheduled;
    private int _nativeMenuAttachAttempts;
    private ThumbnailPress? _thumbnailPress;

    /// <summary>
    /// A press on a thumbnail that may become a click or a drag of <paramref name="Pages"/>.
    /// <paramref name="ClickIsPending"/>: the click's selection rule waits for the release, so that
    /// pressing one of several selected pages can drag them all (#2462).
    /// </summary>
    private sealed record ThumbnailPress(
        PointerPressedEventArgs Args, int PageIndex, IReadOnlyList<int> Pages, bool ClickIsPending);
    private const int MaxNativeMenuAttachAttempts = 40;
    private static readonly TimeSpan NativeMenuAttachRetryDelay = TimeSpan.FromMilliseconds(50);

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

    /// <summary>
    /// The viewer and the #1478 cache-trim policy from this window's settings.
    /// App wires the trim coordinator; the window only reports what to wire.
    /// </summary>
    internal (PdfViewerControl? Viewer, Excise.App.Services.CacheTrimPolicy Policy) CacheTrimTarget() =>
        (_pdfViewerControl ??= this.FindControl<PdfViewerControl>("PdfViewerControl"),
         CacheTrimPolicyFor(_performanceSettings));

    /// <summary>
    /// Join (or, with null, leave) the app-wide tile budget every document
    /// window shares (#1551 follow-up). Set by App when the window is created
    /// and cleared when it closes. The shared budget takes this window's
    /// Preferences → Performance tile budget, like every later apply does, so
    /// the most recently applied value is the app-wide one.
    /// </summary>
    internal void UseSharedTileBudget(PdfViewerTileBudget? budget)
    {
        _pdfViewerControl ??= this.FindControl<PdfViewerControl>("PdfViewerControl");
        if (_pdfViewerControl == null)
            return;
        if (budget != null)
            budget.ByteBudget = _performanceSettings.TileCacheBudgetBytes;
        _pdfViewerControl.SharedTileBudget = budget;
    }

    /// <summary>
    /// The performance settings last applied to this window's viewer. Starts as
    /// the persisted values so <see cref="CacheTrimTarget"/> is right even when
    /// it is read before a DataContext is set.
    /// </summary>
    private PerformanceSettings _performanceSettings = PerformanceSettings.Balanced;

    /// <summary>
    /// Raised on the UI thread when Preferences → Performance changes the soft
    /// cache-trim policy; App forwards it to the live trim coordinator.
    /// </summary>
    internal event Action<Excise.App.Services.CacheTrimPolicy>? CacheTrimPolicyChanged;

    private Excise.App.Services.CacheTrimPolicy CacheTrimPolicyFor(PerformanceSettings settings) =>
        Excise.App.Services.CacheTrimPolicy.For(_windowSettings.CacheTrimOnMemoryPressure, settings);

    /// <summary>
    /// Push performance settings into the viewer (UI thread): tile budget,
    /// single-page cache, render concurrency; then the trim policy to App.
    /// </summary>
    private void OnPerformanceSettingsApplied(object? sender, PerformanceSettings settings)
    {
        _performanceSettings = settings;
        _pdfViewerControl ??= this.FindControl<PdfViewerControl>("PdfViewerControl");
        if (_pdfViewerControl != null)
        {
            _pdfViewerControl.ContinuousTileCacheByteBudget = settings.TileCacheBudgetBytes;
            if (_pdfViewerControl.SharedTileBudget is { } shared)
                shared.ByteBudget = settings.TileCacheBudgetBytes;
            _pdfViewerControl.SinglePageCacheCapacity = settings.SinglePageCachedPages;
            _pdfViewerControl.ContinuousRenderConcurrency = settings.RenderThreads;
        }
        CacheTrimPolicyChanged?.Invoke(CacheTrimPolicyFor(settings));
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

        InitializeComponent();
        _thumbnailDrag = new ThumbnailDrag(this);
        SelectedTextDrag = new TextDrag();

        // Thumbnail clicks and drag-to-reorder are driven from the thumbnails list with
        // handledEventsToo:true, so they see every press and release whatever the item
        // template does with them (#827). The list never changes its selection from input
        // (ViewModelSelectionListBox, #2472); these pass the gesture to the view model.
        //
        // Tunnel is load-bearing (do NOT reduce to Bubble): a modified click is handled on the
        // tunnel so nothing below it acts on it, and a drop is decided before anything else
        // sees the release.
        var thumbStrip = this.FindControl<ListBox>("ThumbnailsItemsControl");
        if (thumbStrip != null)
        {
            thumbStrip.AddHandler(PointerPressedEvent, OnThumbnailPointerPressed,
                RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
            thumbStrip.AddHandler(PointerReleasedEvent, OnThumbnailPointerReleased,
                RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
            thumbStrip.AddHandler(PointerMovedEvent, OnThumbnailPointerMoved,
                RoutingStrategies.Tunnel, handledEventsToo: true);
            thumbStrip.AddHandler(KeyDownEvent, OnThumbnailKeyDown, RoutingStrategies.Tunnel);
            thumbStrip.PointerCaptureLost += (_, _) => _thumbnailReorder?.Cancel();
        }

        // #2445: only a left click follows an outline entry. TreeViewItem selects on a right press
        // too, and selecting navigates, so the press is stopped on the tunnel, before the row sees it.
        this.FindControl<TreeView>("OutlineTree")?.AddHandler(PointerPressedEvent, (_, e) =>
            e.Handled |= !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed, RoutingStrategies.Tunnel);

        // #1788: "click away to collapse" for the sticky-note popup. Tunnel so
        // this runs BEFORE PdfViewerControl's own press handler — the popup is
        // committed first, then the SAME press continues on to place a new
        // note or reopen a different one, so one click can do both.
        var documentArea = this.FindControl<Control>("DocumentArea");
        documentArea?.AddHandler(PointerPressedEvent, OnDocumentAreaPointerPressedTunnel,
            RoutingStrategies.Tunnel);
        if (documentArea != null)
            WirePlacement(documentArea);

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
        _windowSettings = _settingsStore.Load();
        _windowSettings.ApplyTo(this);
        // #2402: Restore from maximized can leave the window huge at 175 % (Windows).
        WindowScalingWorkarounds.KeepRestoreSize(this);
        _performanceSettings = PerformanceSettings.FromWindowSettings(_windowSettings);

        // Save settings on close, and guard unsaved document changes (#1233)
        this.Closing += OnWindowClosing;

        // Drag-and-drop a PDF onto the window to open it (#1002). Registered
        // in code rather than as XAML attributes so the DragOver handler that
        // ADVERTISES the drop (without it the OS shows a "no entry" cursor and
        // never delivers a Drop) cannot be separated from the Drop handler
        // itself.
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => _thumbnailDrop?.Hide());
        if (this.FindControl<ListBox>("ThumbnailsItemsControl") is { } dropStrip
            && this.FindControl<Control>("ThumbnailDropLine") is { } dropLine)
        {
            _thumbnailDrop = new ThumbnailDropTarget(dropStrip, dropLine);
            _thumbnailReorder = new ThumbnailReorder(dropStrip, _thumbnailDrop);
            // On the window, because the focus may be anywhere while pages are dragged.
            AddHandler(KeyDownEvent, OnKeyDownWhileReordering, RoutingStrategies.Tunnel);
        }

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
            (_pdfViewerControl ?? this.FindControl<PdfViewerControl>("PdfViewerControl"))?.Dispose();
        };
        this.Opened += (_, _) =>
        {
            _isNativeWindowOpened = true;
            SchedulePlatformMenuConfigure();
            // After Background, where a document given at launch starts to open (#2547).
            Dispatcher.UIThread.Post(
                () => (DataContext as MainWindowViewModel)?.AllowStartScreen(),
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
    private void OnAnyControlGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
        {
            var editable = e.NewFocusedElement is TextBox { IsReadOnly: false };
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
    private bool HasUnsavedChanges => _documentTabs is { } tabs
        ? tabs.HasUnsavedChanges
        : DataContext is MainWindowViewModel { HasUnsavedDocumentChanges: true };

    private async System.Threading.Tasks.Task PromptThenCloseAsync()
    {
        try
        {
            var proceed = _documentTabs is { } tabs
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
        // Through the store, never by saving _windowSettings: that snapshot is
        // from startup, so saving it would revert a Preferences save and every
        // document state written since.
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
        if (e.DragEffects == DragDropEffects.Copy && PagesDraggedOver(e) == null && ThumbnailDrag.IsActive)
            e.DragEffects = DragDropEffects.None;
        e.Handled = true;
    }

    private int? PagesDraggedOver(DragEventArgs e) =>
        this.FindControl<ListBox>("ThumbnailsItemsControl") is { } strip ? _thumbnailDrop?.DragOver(e.GetPosition(strip)) : null;

    private ThumbnailDropTarget? _thumbnailDrop;
    private ThumbnailReorder? _thumbnailReorder;
    private readonly ThumbnailDrag _thumbnailDrag;

    /// <summary>Selected text dragged out of this window (#2462).</summary>
    internal TextDrag SelectedTextDrag { get; }

    private void OnSelectionDragRequested(object? sender, PointerPressedEventArgs press)
    {
        if (DataContext is MainWindowViewModel viewModel)
            _ = SelectedTextDrag.StartAsync(viewModel, press);
    }

    /// <summary>The pages being dragged out of this window's thumbnails.</summary>
    internal ThumbnailDrag PagesDrag => _thumbnailDrag;

    /// <summary>
    /// Adapter only: turn the drag payload into storage items and hand them to
    /// the ViewModel, which owns every decision (#1002).
    /// </summary>
    private void OnDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        var insertAt = this.FindControl<ListBox>("ThumbnailsItemsControl") is { } strip
            ? _thumbnailDrop?.Drop(e.GetPosition(strip))
            : null;

        if (DataContext is not MainWindowViewModel viewModel)
            return;

        // Back in the strip they came from: the pages move, they are not copied (#2462).
        if (insertAt is { } moveTo && _thumbnailDrag.PagesFrom(viewModel) is { } own)
        {
            _ = MoveDroppedPagesAsync(viewModel, own, moveTo);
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

    // #1551: the session this window is bound to, and how to let go of it.
    // Every subscription made in BindViewModel is undone in UnbindViewModel,
    // so a window can show another session (a tab switch) and a closed
    // session is not kept alive by its window's handlers.
    private MainWindowViewModel? _boundViewModel;
    private readonly List<Action> _viewModelUnsubscribers = new();
    private bool _hasBoundViewModel;

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        // Get reference to PdfViewerControl
        _pdfViewerControl ??= this.FindControl<PdfViewerControl>("PdfViewerControl");

        var next = DataContext as MainWindowViewModel;
        if (ReferenceEquals(next, _boundViewModel))
            return;

        _thumbnailPress = null;
        _thumbnailReorder?.Cancel();
        UnbindViewModel();
        if (next != null)
            BindViewModel(next);
    }

    private void BindViewModel(MainWindowViewModel viewModel)
    {
        var rebinding = _hasBoundViewModel;
        _hasBoundViewModel = true;
        _boundViewModel = viewModel;

        if (!viewModel.WindowPreferencesApplied)
        {
            // The first session shown by this window takes the settings loaded
            // when the window was built, exactly as before #1551. A session
            // shown later reads them again, because a Preferences save since
            // then changed them.
            ApplyPersistedPreferences(viewModel, rebinding ? _settingsStore.Load() : _windowSettings);
        }
        else
        {
            Subscribe(viewModel);
            OnPerformanceSettingsApplied(viewModel, viewModel.PerformanceSettings);
        }

        // #2316: full screen and dark pages are the window's, so the session it shows next takes them over.
        viewModel.IsFullScreen = _isFullScreen;
        if (_isDarkPages is { } darkPages)
            viewModel.IsDarkPages = darkPages;
        _isDarkPages = viewModel.IsDarkPages;
        viewModel.PropertyChanged += OnViewingModeChanged;
        _viewModelUnsubscribers.Add(() => viewModel.PropertyChanged -= OnViewingModeChanged);

        // #1650: the page a "current page" command acts on, which is the page
        // filling the viewport rather than the one owning its top edge.
        viewModel.ViewerMostVisiblePageProvider = MostVisibleViewerPage;
        SchedulePlatformMenuConfigure();

        // Push the viewer's *visible* viewport (inside-the-scrollbars)
        // into the VM so Fit Width / Fit Page fit against what the user
        // actually sees, not the outer control bounds. Using outer
        // bounds gave a result ~16-20 DIPs too big — exactly the strip
        // a vertical scrollbar reserves — which made Fit Width pop a
        // horizontal scrollbar that then stole more space and broke
        // the fit recursively.
        if (_pdfViewerControl != null)
        {
            var initial = _pdfViewerControl.GetVisibleViewportSize();
            viewModel.ViewportWidth = initial.Width;
            viewModel.ViewportHeight = initial.Height;
        }

        if (rebinding)
        {
            // The overlays and the toast belonged to the session shown before.
            CloseToast();
            UpdateContinuousSearchHighlights();
            UpdateSearchHighlightsCanvas();
            UpdateRedactionOverlays();
        }
    }

    private void ApplyPersistedPreferences(MainWindowViewModel viewModel, WindowSettings settings)
    {
        viewModel.ApplyPersistedPreferences(settings);
        // Preferences → Performance: subscribe first so the restore below
        // reaches the viewer through the same path a Save does.
        Subscribe(viewModel);
        viewModel.ApplyPersistedPerformanceSettings(settings);
    }

    private void Subscribe(MainWindowViewModel viewModel)
    {
        if (_isNativeWindowOpened)
            viewModel.AllowStartScreen(); // #2547: another tab's session; the first waits for Opened

        // #2002: the Appearance preference applies app-wide, now and on change.
        AppearanceService.Apply(Application.Current, viewModel.Appearance);
        System.ComponentModel.PropertyChangedEventHandler appearanceChanged = (_, e) =>
        {
            if (e.PropertyName == nameof(MainWindowViewModel.Appearance))
                AppearanceService.Apply(Application.Current, viewModel.Appearance);
            else if (e.PropertyName == nameof(MainWindowViewModel.TranslucentSidebar))
                AppearanceService.RequestTranslucency(this, viewModel.TranslucentSidebar);
        };
        AppearanceService.RequestTranslucency(this, viewModel.TranslucentSidebar);
        viewModel.PropertyChanged += appearanceChanged;
        _viewModelUnsubscribers.Add(() => viewModel.PropertyChanged -= appearanceChanged);

        viewModel.PerformanceSettingsApplied += OnPerformanceSettingsApplied;
        _viewModelUnsubscribers.Add(() => viewModel.PerformanceSettingsApplied -= OnPerformanceSettingsApplied);

        // Subscribe to toast notifications
        var toasts = viewModel.ToastService;
        toasts.ToastRequested += OnToastRequested;
        _viewModelUnsubscribers.Add(() => toasts.ToastRequested -= OnToastRequested);
        toasts.ToastDismissed += OnToastDismissed;
        _viewModelUnsubscribers.Add(() => toasts.ToastDismissed -= OnToastDismissed);

        // #2384: the viewer's renders report to the reclaimer that waits for them.
        _pdfViewerControl ??= this.FindControl<PdfViewerControl>("PdfViewerControl");
        if (_pdfViewerControl != null)
        {
            _pdfViewerControl.DocumentWorkTracker = viewModel.DocumentWork;
            _pdfViewerControl.FormFieldRefusal = viewModel.RefusalToFill;
        }

        // Subscribe to search highlights collection changes
        var highlights = viewModel.CurrentPageSearchHighlights;
        highlights.CollectionChanged += OnSearchHighlightsChanged;
        _viewModelUnsubscribers.Add(() => highlights.CollectionChanged -= OnSearchHighlightsChanged);

        // #2523: the continuous view draws every shown page's matches, and Find Next scrolls the
        // match itself into view, not only its page.
        var search = viewModel.Search;
        search.SearchHighlightsChanged += OnSearchResultsChanged;
        search.SearchMatchRevealRequested += OnSearchMatchRevealRequested;
        _viewModelUnsubscribers.Add(() =>
        {
            search.SearchHighlightsChanged -= OnSearchResultsChanged;
            search.SearchMatchRevealRequested -= OnSearchMatchRevealRequested;
        });

        // #2372: the Comments pane scrolls the chosen comment into view and marks it as a match is marked.
        var comments = viewModel.CommentsPane;
        comments.RevealRequested += OnSearchMatchRevealRequested;
        viewModel.PropertyChanged += OnMarkedCommentChanged;
        _viewModelUnsubscribers.Add(() =>
        {
            comments.RevealRequested -= OnSearchMatchRevealRequested;
            viewModel.PropertyChanged -= OnMarkedCommentChanged;
        });

        // #2568: the review of matches to redact, likewise.
        var review = viewModel.RedactionReview;
        review.HighlightsChanged += OnSearchResultsChanged;
        review.RevealRequested += OnSearchMatchRevealRequested;
        review.ListReady += OnRedactionReviewReady;
        _viewModelUnsubscribers.Add(() =>
        {
            review.HighlightsChanged -= OnSearchResultsChanged;
            review.RevealRequested -= OnSearchMatchRevealRequested;
            review.ListReady -= OnRedactionReviewReady;
        });

        // #2553: the Form rows panel scrolls to a row the same way, clear of itself.
        var formFields = viewModel.FormFields;
        formFields.XfaRowRevealRequested += OnXfaRowRevealRequested;
        _viewModelUnsubscribers.Add(() => formFields.XfaRowRevealRequested -= OnXfaRowRevealRequested);

        // Subscribe to redaction collection changes
        var pending = viewModel.RedactionWorkflow.PendingRedactions;
        var applied = viewModel.RedactionWorkflow.AppliedRedactions;
        pending.CollectionChanged += OnRedactionsChanged;
        applied.CollectionChanged += OnRedactionsChanged;
        _viewModelUnsubscribers.Add(() =>
        {
            pending.CollectionChanged -= OnRedactionsChanged;
            applied.CollectionChanged -= OnRedactionsChanged;
        });

        viewModel.AnnotationsChanged += OnAnnotationsChanged;
        _viewModelUnsubscribers.Add(() => viewModel.AnnotationsChanged -= OnAnnotationsChanged);

        // #1563: Document ▸ Attachments moves keyboard focus into the pane.
        viewModel.AttachmentsPaneFocusRequested += OnAttachmentsPaneFocusRequested;
        _viewModelUnsubscribers.Add(() => viewModel.AttachmentsPaneFocusRequested -= OnAttachmentsPaneFocusRequested);

        // #846: before a structural mutation reloads the document, let the
        // continuous view snapshot the reader's position so the rebuild
        // restores it instead of jumping to the top of the page.
        EventHandler preserveReadingPosition = (_, _) =>
            _pdfViewerControl?.PreserveContinuousReadingPositionOnNextRebuild();
        viewModel.PreserveReadingPositionRequested += preserveReadingPosition;
        _viewModelUnsubscribers.Add(() => viewModel.PreserveReadingPositionRequested -= preserveReadingPosition);

        // #1876: a save's reload keeps the pages on screen until they re-render.
        EventHandler<PdfDocument> keepPagesOnScreen = (_, reopened) =>
            _pdfViewerControl?.KeepPagesOnScreenUntilRendered(reopened);
        viewModel.KeepPagesOnScreenRequested += keepPagesOnScreen;
        _viewModelUnsubscribers.Add(() => viewModel.KeepPagesOnScreenRequested -= keepPagesOnScreen);

        // #2284: text typed in a form field and not yet committed counts before a save or a close.
        EventHandler commitFormFieldTyping = (_, _) => _pdfViewerControl?.CommitFormFieldTyping();
        viewModel.CommitFormFieldTypingRequested += commitFormFieldTyping;
        _viewModelUnsubscribers.Add(() => viewModel.CommitFormFieldTypingRequested -= commitFormFieldTyping);

        // #917: one document means the viewer's Document reference no
        // longer changes on a structural mutation, so nothing tells the
        // continuous view to re-lay-out, nor the single page to re-render
        // (#1983: a rotated page kept its old bitmap). This does.
        EventHandler structureChanged = (_, _) => _pdfViewerControl?.RefreshAfterStructureChange();
        viewModel.DocumentStructureChanged += structureChanged;
        _viewModelUnsubscribers.Add(() => viewModel.DocumentStructureChanged -= structureChanged);

        // #1814: Select All is a request to the viewer; the ViewModel owns no selection state.
        EventHandler selectAllRequested = (_, _) =>
        {
            // Text can be selected in a read-only box too.
            if (FocusManager?.GetFocusedElement() is TextBox box)
                box.SelectAll();
            else
                viewModel.SelectAllPageText(() => _pdfViewerControl?.SelectAllText());
        };
        viewModel.SelectAllTextRequested += selectAllRequested;
        _viewModelUnsubscribers.Add(() => viewModel.SelectAllTextRequested -= selectAllRequested);

        // #2447: Find (menu, native menu or shortcut) focuses the search field.
        EventHandler searchFocusRequested = (_, _) => FocusSearchField(viewModel);
        viewModel.Search.SearchFocusRequested += searchFocusRequested;
        _viewModelUnsubscribers.Add(() => viewModel.Search.SearchFocusRequested -= searchFocusRequested);

        // #2315: Go to Page focuses the status bar's page box.
        EventHandler focusPageBoxRequested = (_, _) => FocusPageBox();
        viewModel.FocusPageBoxRequested += focusPageBoxRequested;
        _viewModelUnsubscribers.Add(() => viewModel.FocusPageBoxRequested -= focusPageBoxRequested);

        // #1888: Cut is a request to whatever text box has focus; the ViewModel owns
        // no reference to it, only whether CanCutFocusedText makes the menu item live.
        EventHandler cutFocusedTextRequested = (_, _) => CutFocusedText(FocusManager?.GetFocusedElement());
        viewModel.CutFocusedTextRequested += cutFocusedTextRequested;
        _viewModelUnsubscribers.Add(() => viewModel.CutFocusedTextRequested -= cutFocusedTextRequested);
        EventHandler pasteFocusedTextRequested = (_, _) => PasteFocusedText(FocusManager?.GetFocusedElement());
        viewModel.PasteFocusedTextRequested += pasteFocusedTextRequested;
        _viewModelUnsubscribers.Add(() => viewModel.PasteFocusedTextRequested -= pasteFocusedTextRequested);

        // Subscribe to page changes to update redaction overlays
        System.ComponentModel.PropertyChangedEventHandler pageChanged = (_, args) =>
        {
            if (args.PropertyName == nameof(viewModel.CurrentPageIndex))
            {
                UpdateRedactionOverlays();
                KeepThumbnailInView(viewModel.CurrentPageIndex);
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
        _viewModelUnsubscribers.Add(() => viewModel.PropertyChanged -= pageChanged);

        if (_pdfViewerControl != null)
        {
            var viewer = _pdfViewerControl;
            EventHandler<Size> viewportChanged = (_, size) =>
            {
                viewModel.ViewportWidth = size.Width;
                viewModel.ViewportHeight = size.Height;
            };
            viewer.VisibleViewportChanged += viewportChanged;
            _viewModelUnsubscribers.Add(() => viewer.VisibleViewportChanged -= viewportChanged);

            // #2455: in Continuous view a scroll moves the page under an open text box or
            // note card, so they follow it.
            EventHandler<ScrollChangedEventArgs> scrolled = (_, _) =>
            {
                RepositionStickyNotePopup(viewModel);
                RepositionFreeTextEditor(viewModel);
                FollowPlacementAfterScroll(viewModel);
            };
            viewer.AddHandler(ScrollViewer.ScrollChangedEvent, scrolled);
            _viewModelUnsubscribers.Add(() => viewer.RemoveHandler(ScrollViewer.ScrollChangedEvent, scrolled));
        }

    }

    private void UnbindViewModel()
    {
        var viewModel = _boundViewModel;
        if (viewModel == null)
            return;

        _boundViewModel = null;
        foreach (var unsubscribe in _viewModelUnsubscribers)
            unsubscribe();
        _viewModelUnsubscribers.Clear();

        // Only clear the provider if it is still this window's.
        if (viewModel.ViewerMostVisiblePageProvider == (Func<int?>)MostVisibleViewerPage)
            viewModel.ViewerMostVisiblePageProvider = null;
    }

    // ── #1554: in-app document tabs ─────────────────────────────────────────

    private ViewModels.DocumentTabsViewModel? _documentTabs;
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<MainWindowViewModel, System.Runtime.CompilerServices.StrongBox<double>> _scrollFractions = new();
    private bool _switchingSession;
    private int _switchGeneration;

    /// <summary>
    /// The tabs this window holds. The window shows the selected tab's
    /// session; set by the workspace.
    /// </summary>
    internal ViewModels.DocumentTabsViewModel? DocumentTabs
    {
        get => _documentTabs;
        set
        {
            if (ReferenceEquals(value, _documentTabs))
                return;
            if (_documentTabs != null)
                _documentTabs.PropertyChanged -= OnDocumentTabsPropertyChanged;

            _documentTabs = value;
            DocumentTabStripHost.DataContext = value;
            DocumentTabStripHost.IsVisible = value != null;
            if (value != null)
            {
                value.PropertyChanged += OnDocumentTabsPropertyChanged;
                ShowSelectedTab();
            }
        }
    }

    private void OnDocumentTabsPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ViewModels.DocumentTabsViewModel.SelectedTab))
            ShowSelectedTab();
    }

    private void ShowSelectedTab()
    {
        var next = _documentTabs?.SelectedTab?.Session.ViewModel;
        // No selection means the last tab is leaving and the window is about
        // to close: keep what is shown.
        if (next == null || ReferenceEquals(next, DataContext))
            return;

        SwitchSession(next);
    }

    /// <summary>
    /// Show <paramref name="next"/> in this window. The outgoing session's
    /// scroll position is remembered and the incoming one's restored once the
    /// viewer has laid the document out again.
    /// </summary>
    private void SwitchSession(MainWindowViewModel next)
    {
        if (DataContext is MainWindowViewModel current && _pdfViewerControl != null)
        {
            var viewport = _pdfViewerControl.GetViewportDiagnostics();
            if (viewport.IsAvailable)
                _scrollFractions.AddOrUpdate(current, new System.Runtime.CompilerServices.StrongBox<double>(VerticalFraction(viewport)));
        }

        var generation = ++_switchGeneration;
        _switchingSession = true;
        DataContext = next;

        double? saved = _scrollFractions.TryGetValue(next, out var box) ? box.Value : null;
        Dispatcher.UIThread.Post(() =>
        {
            if (generation != _switchGeneration)
                return;
            try
            {
                if (ReferenceEquals(DataContext, next))
                    // #1974: a new tab has no saved viewport, but the shared
                    // scroller can still hold the outgoing tab's late offset.
                    // Restore its initial top explicitly, just as we restore an
                    // existing tab's saved fraction, before enabling feedback.
                    _pdfViewerControl?.TrySetViewportVerticalFraction(saved ?? 0);
            }
            finally
            {
                _switchingSession = false;
            }
        }, DispatcherPriority.ContextIdle);
    }

    internal static double VerticalFraction(PdfViewerViewportDiagnostics viewport)
    {
        var range = viewport.Extent.Height - viewport.Viewport.Height;
        if (!(range > 0))
            return 0;
        return Math.Clamp(viewport.Offset.Y / range, 0, 1);
    }

    /// <summary>
    /// Ctrl+Tab / Ctrl+Shift+Tab and Ctrl+PageDown / Ctrl+PageUp switch tabs;
    /// on macOS also Cmd+Shift+] / Cmd+Shift+[. Only with more than one tab,
    /// so Tab keeps moving focus everywhere else.
    /// </summary>
    private void OnTabSwitchKeyDown(object? sender, KeyEventArgs e)
    {
        if (_documentTabs is not { Tabs.Count: > 1 } tabs)
            return;

        var step = Excise.App.Services.Input.TabSwitchGesture.Step(e.Key, e.KeyModifiers, OperatingSystem.IsMacOS());
        if (step == 0)
            return;

        e.Handled = true;
        (step > 0 ? tabs.SelectNextTabCommand : tabs.SelectPreviousTabCommand).Execute().Subscribe();
    }

    /// <summary>#1650: the page filling the viewport, for "current page" commands.</summary>
    private int? MostVisibleViewerPage() => _pdfViewerControl?.MostVisiblePage;

    private void ConfigurePlatformMenu()
    {
        // NativeMenu caches the platform exporter lookup. Attaching before the
        // native window/exporter exists can cache a null exporter and leave
        // macOS with only its default app menu, so wait until the exporter is
        // actually available before setting the attached menu property.
        if (!AttachesNativeMenuWithoutExporterForTesting)
        {
            if (!OperatingSystem.IsMacOS() || !_isNativeWindowOpened)
            {
                return;
            }

            if (PlatformImpl?.TryGetFeature<ITopLevelNativeMenuExporter>() is null)
            {
                if (_nativeMenuAttachAttempts++ < MaxNativeMenuAttachAttempts)
                    SchedulePlatformMenuConfigure(NativeMenuAttachRetryDelay);
                return;
            }
        }

        _nativeMenuAttachAttempts = 0;
        _nativeMenu ??= MacNativeMenuBuilder.Create(MainMenuBar);

        // The application (app-name) menu is owned by App and set on the
        // Application before the first window exists (#834) — it must precede
        // Avalonia's one-shot app-menu exporter, which a window-side set cannot.
        // Here we only attach the window (menu-bar) menu; the TopLevel exporter
        // does subscribe to changes, so setting it after the window opens works.
        // Always the same instance, so after the first call this is a no-op
        // for the exporter; the mirrored items' changes are what it re-exports.
        NativeMenu.SetMenu(this, _nativeMenu);
    }

    /// <summary>
    /// #1584: the headless platform has no native-menu exporter, so the window
    /// never attaches its menu there. Tests set this to run the attach path
    /// anyway (NativeMenu.SetMenu is a no-op without an exporter) and observe
    /// the menu a tab switch leaves on the window.
    /// </summary>
    internal bool AttachesNativeMenuWithoutExporterForTesting { get; set; }

    private void SchedulePlatformMenuConfigure(TimeSpan? delay = null)
    {
        if ((!OperatingSystem.IsMacOS() && !AttachesNativeMenuWithoutExporterForTesting)
            || _nativeMenuAttachScheduled)
            return;

        _nativeMenuAttachScheduled = true;

        void Configure()
        {
            _nativeMenuAttachScheduled = false;
            if (DataContext is MainWindowViewModel)
                ConfigurePlatformMenu();
        }

        if (delay is { } retryDelay)
            DispatcherTimer.RunOnce(Configure, retryDelay, DispatcherPriority.Background);
        else
            Dispatcher.UIThread.Post(Configure, DispatcherPriority.ApplicationIdle);
    }

    private void OnSearchHighlightsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // The view model fills the collection one match at a time; redrawing on each change
        // rebuilt the page's highlights once per match, quadratic in the hits (#2516). Redraw
        // once, after the batch that changed it.
        if (_searchHighlightsCanvasPending)
            return;
        _searchHighlightsCanvasPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _searchHighlightsCanvasPending = false;
            UpdateSearchHighlightsCanvas();
        });
    }

    private bool _searchHighlightsCanvasPending;

    /// <summary>A click on the bookmark already chosen goes back to it (#2379), as for comments.</summary>
    private void OnBookmarkTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel && e.Source is Visual source
            && source.FindAncestorOfType<TextBox>(includeSelf: true) == null
            && source.FindAncestorOfType<ListBoxItem>(includeSelf: true) != null)
            viewModel.BookmarksPane.RevealSelected();
    }

    private void OnBookmarkDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel && e.Source is Visual source
            && source.FindAncestorOfType<TextBox>(includeSelf: true) == null
            && source.FindAncestorOfType<ListBoxItem>(includeSelf: true) != null)
            viewModel.BookmarksPane.RenameCommand.Execute().Subscribe();
    }

    /// <summary>
    /// The Bookmarks list's keys (#2379). A handler and not key bindings: Avalonia runs those before
    /// the focused text box sees the key, so Delete would remove the bookmark being renamed.
    /// </summary>
    private void OnBookmarksListKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel { BookmarksPane: var pane } || e.KeyModifiers != KeyModifiers.None)
            return;
        if (e.Source is TextBox { DataContext: ReaderBookmark bookmark })
        {
            if (e.Key is not (Key.Enter or Key.Escape))
                return;
            if (e.Key == Key.Enter)
                pane.CommitRename(bookmark);
            else
                bookmark.IsRenaming = false;
            BookmarksList.ContainerFromItem(bookmark)?.Focus();
            e.Handled = true;
            return;
        }

        switch (e.Key)
        {
            case Key.Delete or Key.Back:
                pane.DeleteCommand.Execute().Subscribe();
                break;
            case Key.F2:
                pane.RenameCommand.Execute().Subscribe();
                break;
            case Key.Enter:
                pane.RevealSelected();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    /// <summary>The name box takes the caret, with the old name selected, when it appears.</summary>
    private void OnBookmarkNameBoxPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty && sender is TextBox { IsVisible: true, DataContext: ReaderBookmark { IsRenaming: true } } box)
            Dispatcher.UIThread.Post(() =>
            {
                box.Focus();
                box.SelectAll();
            });
    }

    /// <summary>Clicking elsewhere keeps what was typed.</summary>
    private void OnBookmarkNameBoxLostFocus(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel && sender is TextBox { DataContext: ReaderBookmark bookmark })
            viewModel.BookmarksPane.CommitRename(bookmark);
    }

    /// <summary>A click on the comment already chosen goes back to it (#2372): the selection does not change, so the binding says nothing.</summary>
    private void OnCommentTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel && (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) != null)
            viewModel.CommentsPane.RevealSelected();
    }

    /// <summary>The matches to redact are listed (#2568): the keyboard goes to the chosen one, so arrows and Space work.</summary>
    private void OnRedactionReviewReady(object? sender, EventArgs e)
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
    private void OnAttachmentsPaneFocusRequested(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            // The ListBox itself is not focusable; its rows are. Focus the
            // selected row, else the first, so arrow keys work straight away.
            // An empty pane has nothing to focus and is left alone.
            if (!AttachmentsList.IsEffectivelyVisible || AttachmentsList.ItemCount == 0)
                return;
            var index = AttachmentsList.SelectedIndex >= 0 ? AttachmentsList.SelectedIndex : 0;
            AttachmentsList.ScrollIntoView(index);
            AttachmentsList.UpdateLayout();
            AttachmentsList.ContainerFromIndex(index)?.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Background);
    }

    /// <summary>
    /// A click on the outline entry that is already selected goes to its page again (the reader
    /// scrolled away and wants to go back): the selection binding only sees changes. A click on
    /// the arrow that opens an entry only opens it.
    /// </summary>
    private void OnOutlineEntryTapped(object? sender, TappedEventArgs e)
    {
        var source = e.Source as Visual;
        if (DataContext is MainWindowViewModel vm
            && source?.FindAncestorOfType<ToggleButton>(includeSelf: true) == null
            && source?.FindAncestorOfType<TreeViewItem>(includeSelf: true)?.DataContext is Excise.App.Models.OutlineNode node)
            vm.JumpToOutline(node);
    }

    /// <summary>
    /// Fires whenever a thumbnail Image's effective visible area changes
    /// (item virtualisation, scrolling the strip, sidebar toggling). When
    /// the area is non-empty we ask the VM to ensure that page's thumbnail
    /// is loaded — VM dedupes already-loaded pages and coalesces concurrent
    /// requests, so we can call this freely.
    /// </summary>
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

    private void OnThumbnailViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        if (sender is not Image img) return;
        if (DataContext is not MainWindowViewModel vm) return;
        if (img.Tag is not int pageIndex) return;

        var visible = e.EffectiveViewport.Width > 0 && e.EffectiveViewport.Height > 0;

        // Both transitions feed the VM's viewport window: visible items anchor
        // the ±prefetch window (#688), items scrolled far out get their decoded
        // bitmap released (#687).
        vm.NotifyThumbnailViewport(pageIndex, visible);
        if (!visible) return;

        // Fire-and-forget — VM handles its own dispatching to the UI thread.
        _ = vm.EnsureThumbnailLoadedAsync(pageIndex);
    }

    /// <summary>
    /// #2440: the thumbnail strip follows the reader, as Preview's sidebar does: when the
    /// current page changes, its thumbnail is scrolled into view (the least scroll that shows it).
    /// Posted, so a page change made while the strip lays out lands after the layout.
    /// </summary>
    private void KeepThumbnailInView(int pageIndex)
    {
        var strip = this.FindControl<ListBox>("ThumbnailsItemsControl");
        if (strip is not { IsEffectivelyVisible: true } || pageIndex < 0)
            return;
        Dispatcher.UIThread.Post(() =>
        {
            if (pageIndex < strip.ItemCount)
                strip.ScrollIntoView(pageIndex);
        }, DispatcherPriority.Background);
    }

    private void OnThumbnailPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Route != RoutingStrategies.Tunnel)
            return;
        _thumbnailPress = null;
        _thumbnailReorder?.Cancel();
        if (DataContext is not MainWindowViewModel viewModel || ThumbnailUnderPointer(e) is not { } pressed)
            return;

        // #2411: Preview-style selection. The view model decides; this only passes the
        // modifiers. A Ctrl/Cmd- or Shift-click changes the selection and nothing else.
        var properties = e.GetCurrentPoint(this).Properties;
        if (properties.IsRightButtonPressed)
        {
            viewModel.SelectThumbnailForContextMenu(pressed.PageIndex);
            return;
        }
        if (!properties.IsLeftButtonPressed)
            return;

        var toggle = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        var extend = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        var dragged = viewModel.PageSelection.DraggedWith(pressed.PageIndex);
        var clickIsPending = !toggle && !extend && dragged.Count > 1;
        if (!clickIsPending && !viewModel.SelectThumbnail(pressed.PageIndex, toggle, extend))
        {
            e.Handled = true;
            return;
        }

        // A plain press: the release goes to this page, unless the pointer moves first. Then the
        // pages are dragged to another place (#827), or out of the window (#2462).
        _thumbnailPress = new ThumbnailPress(e, pressed.PageIndex, dragged, clickIsPending);
    }

    private void OnThumbnailPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Route != RoutingStrategies.Tunnel || sender is not Control strip || DataContext is not MainWindowViewModel vm)
            return;

        if (_thumbnailReorder is { IsActive: true } reorder)
        {
            _thumbnailPress = null;
            e.Handled = true;
            if (reorder.Drop(e.GetPosition(strip)) is { } drop)
                _ = MoveDroppedPagesAsync(vm, drop.Pages, drop.InsertAt);
            return;
        }

        if (_thumbnailPress is not { } press)
            return;

        // A click, on the page that was pressed even when the pointer slipped onto the next (#2596).
        _thumbnailPress = null;
        e.Handled = true;
        if (!press.ClickIsPending || vm.SelectThumbnail(press.PageIndex, toggle: false, extend: false))
            vm.GoToPageCommand.Execute(press.PageIndex).Subscribe();
    }

    /// <summary>
    /// A press that has clearly moved drags its pages (#2596): inside the strip the line shows where
    /// they would go, and out of it they become a drag the system carries, as a PDF for whatever they
    /// are dropped on (#2462).
    /// </summary>
    private void OnThumbnailPointerMoved(object? sender, PointerEventArgs e)
    {
        if (sender is not Control strip || DataContext is not MainWindowViewModel viewModel
            || _thumbnailReorder is not { } reorder)
            return;
        if (!e.GetCurrentPoint(strip).Properties.IsLeftButtonPressed)
        {
            reorder.Cancel(); // the release went elsewhere
            return;
        }

        var at = e.GetPosition(strip);
        if (!reorder.IsActive)
        {
            if (_thumbnailPress is not { } press || !ThumbnailReorder.IsClearMove(press.Args.GetPosition(strip), at))
                return;
            // A finger scrolls the strip; it can only take pages out of it.
            if (e.Pointer.Type != PointerType.Mouse && new Rect(strip.Bounds.Size).Contains(at))
                return;
            reorder.Start(viewModel, press.Pages, e.Pointer);
        }

        e.Handled = true;
        if (reorder.MoveTo(at))
            return;

        reorder.Cancel();
        if (_thumbnailPress is { } dragged)
            _ = _thumbnailDrag.StartAsync(viewModel, dragged.Args, dragged.Pages);
        _thumbnailPress = null;
    }

    private void OnKeyDownWhileReordering(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || _thumbnailReorder is not { IsActive: true } reorder)
            return;
        reorder.Cancel();
        _thumbnailPress = null; // so the release is not a click
        e.Handled = true;
    }

    /// <summary>
    /// Move pages dropped in the strip, and show them: the thumbnails are rebuilt after a move,
    /// which takes the strip back to its top.
    /// </summary>
    private async System.Threading.Tasks.Task MoveDroppedPagesAsync(
        MainWindowViewModel viewModel, IReadOnlyList<int> pages, int insertAt)
    {
        await viewModel.PageOrganization.MovePagesToAsync(pages, insertAt);
        if (ReferenceEquals(DataContext, viewModel))
            KeepThumbnailInView(insertAt - pages.Count(p => p < insertAt));
    }

    /// <summary>
    /// Keys in the thumbnail list (#2472), as in Preview's sidebar: Up/Down, Page Up/Down, Home
    /// and End go to that page (Shift extends the selection to it, Ctrl/Cmd only moves the
    /// focus), Space adds or removes the focused page, Enter goes to it, Escape clears the selection.
    /// </summary>
    private void OnThumbnailKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not ListBox list || DataContext is not MainWindowViewModel vm || list.ItemCount == 0)
            return;

        var focusedPage = (FocusManager?.GetFocusedElement() as Control)
            ?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is PageThumbnail focused
            ? focused.PageIndex
            : vm.CurrentPageIndex;
        var shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        var focusOnly = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        var pageStep = Math.Max(1, list.GetRealizedContainers().Count() - 2);

        int? target = e.Key switch
        {
            Key.Up => focusedPage - 1,
            Key.Down => focusedPage + 1,
            Key.PageUp => focusedPage - pageStep,
            Key.PageDown => focusedPage + pageStep,
            Key.Home => 0,
            Key.End => list.ItemCount - 1,
            _ => null,
        };

        if (target is int page)
        {
            page = Math.Clamp(page, 0, list.ItemCount - 1);
            if (shift)
                vm.ActivateThumbnail(page, toggle: false, extend: true);
            else if (!focusOnly)
                vm.ActivateThumbnail(page, toggle: false, extend: false);
            FocusThumbnail(list, page);
            e.Handled = true;
        }
        else if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.None)
        {
            vm.ActivateThumbnail(focusedPage, toggle: true, extend: false);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
        {
            vm.GoToPageCommand.Execute(focusedPage).Subscribe();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            // Not a KeyBinding: those run before the window can end a drag with the same key (#2596).
            vm.ClearSelectedPagesCommand.Execute().Subscribe();
            e.Handled = true;
        }
    }

    private static void FocusThumbnail(ListBox list, int pageIndex)
    {
        list.ScrollIntoView(pageIndex);
        list.UpdateLayout();
        list.ContainerFromIndex(pageIndex)?.Focus(NavigationMethod.Directional);
    }

    /// <summary>
    /// The <see cref="PageThumbnail"/> whose visual sits under the pointer, or
    /// null when there is none.
    /// </summary>
    private PageThumbnail? ThumbnailUnderPointer(PointerEventArgs e)
    {
        var hit = this.InputHitTest(e.GetPosition(this)) as Visual;
        while (hit is not null)
        {
            if (hit is Control { DataContext: PageThumbnail thumbnail })
                return thumbnail;
            hit = hit.GetVisualParent();
        }
        return null;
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

    private void UpdateSearchHighlightsCanvas()
    {
        if (_pdfViewerControl == null)
            return;

        if (DataContext is not MainWindowViewModel viewModel)
        {
            _pdfViewerControl.ClearSearchHighlights();
            return;
        }

        if (viewModel.RedactionReview is { IsListed: true } review)
        {
            _pdfViewerControl.SetCurrentPageSearchHighlights(review.AreasOn(viewModel.DisplayPageNumber), review.SelectedArea);
            return;
        }

        if (MarkedComment(viewModel) is { } comment)
        {
            _pdfViewerControl.SetCurrentPageSearchHighlights(
                comment.PageNumber == viewModel.DisplayPageNumber ? [comment] : [], comment);
            return;
        }

        // One pass over the page's matches (#2516): the layer draws them all in one render.
        _pdfViewerControl.SetCurrentPageSearchHighlights(
            viewModel.CurrentPageSearchHighlights, viewModel.Search.CurrentSearchMatchArea);
    }

    /// <summary>The matches or the current match changed (#2523): redraw both views' highlights.</summary>
    private void OnSearchResultsChanged(object? sender, EventArgs e)
    {
        UpdateContinuousSearchHighlights();
        UpdateSearchHighlightsCanvas();
    }

    private void UpdateContinuousSearchHighlights()
    {
        _pdfViewerControl ??= this.FindControl<PdfViewerControl>("PdfViewerControl");
        if (_pdfViewerControl == null || DataContext is not MainWindowViewModel viewModel)
            return;
        if (viewModel.RedactionReview is { IsListed: true } review)
        {
            _pdfViewerControl.SetSearchHighlights(review.AreasOn, review.SelectedArea);
            return;
        }
        if (MarkedComment(viewModel) is { } comment)
        {
            _pdfViewerControl.SetSearchHighlights(page => page == comment.PageNumber ? [comment] : [], comment);
            return;
        }
        var search = viewModel.Search;
        _pdfViewerControl.SetSearchHighlights(
            search.SearchMatches.Count > 0 ? search.GetPageSearchHighlights : null,
            search.CurrentSearchMatchArea);
    }

    /// <summary>The comment chosen in the Comments pane (#2372); the find bar's matches take its place while there are any.</summary>
    private static PdfPageRect? MarkedComment(MainWindowViewModel viewModel) =>
        viewModel.Search.SearchMatches.Count > 0 ? null : viewModel.MarkedCommentArea;

    private PdfPageRect? _markedComment;

    private void OnMarkedCommentChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainWindowViewModel.MarkedCommentArea)
            || sender is not MainWindowViewModel viewModel
            || Equals(viewModel.MarkedCommentArea, _markedComment))
        {
            return;
        }
        _markedComment = viewModel.MarkedCommentArea;
        OnSearchResultsChanged(sender, EventArgs.Empty);
    }

    /// <summary>
    /// Scroll the match into view once the page change it may have caused has been laid out (#2523).
    /// </summary>
    private void OnSearchMatchRevealRequested(object? sender, PdfPageRect area)
    {
        Dispatcher.UIThread.Post(() => _pdfViewerControl?.RevealPageArea(area), DispatcherPriority.Background);
    }

    /// <summary>
    /// Scroll the form row into view below the Form rows panel, which lies over the page's top right
    /// (#2553). Where the window or the page leaves no room for that, the panel folds up.
    /// </summary>
    private void OnXfaRowRevealRequested(object? sender, PdfPageRect area)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_pdfViewerControl is not { } viewer)
                return;
            const double gap = 8;
            if (XfaRowsPanelInViewer() is { } open && XfaRowsExpander.IsExpanded &&
                open.Bottom + gap + (XfaRowInViewer(area)?.Height ?? 0) > viewer.Bounds.Height)
            {
                XfaRowsExpander.IsExpanded = false;
                UpdateLayout();
            }
            viewer.RevealPageArea(area, XfaRowsPanelInViewer() is { } panel ? panel.Bottom + gap : 0);

            Dispatcher.UIThread.Post(() =>
            {
                if (XfaRowsPanelInViewer() is { } panel && XfaRowInViewer(area) is { } row && row.Intersects(panel))
                    XfaRowsExpander.IsExpanded = false;
            }, DispatcherPriority.Background);
        }, DispatcherPriority.Background);
    }

    private Rect? XfaRowInViewer(PdfPageRect area) =>
        _pdfViewerControl?.Document is { } document && area.PageNumber <= document.PageCount
            ? _pdfViewerControl.GetViewerPositionForPageRect(
                area.PageNumber,
                PdfCoordinateMapper.ToContentPoints(document.GetPage(area.PageNumber), area).ToPdfRectangle())
            : null;

    /// <summary>Where the Form rows panel lies over the viewer; null when it is not shown.</summary>
    private Rect? XfaRowsPanelInViewer() =>
        _pdfViewerControl != null && XfaRowsPanel.IsEffectivelyVisible &&
        XfaRowsPanel.TranslatePoint(default, _pdfViewerControl) is { } topLeft
            ? new Rect(topLeft, XfaRowsPanel.Bounds.Size)
            : null;

    private void OnRedactionsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        UpdateRedactionOverlays();
    }

    private void OnAnnotationsChanged(object? sender, EventArgs e)
    {
        _pdfViewerControl ??= this.FindControl<PdfViewerControl>("PdfViewerControl");
        if (_pdfViewerControl?.Document == null ||
            _pdfViewerControl.CurrentPage < 1 ||
            _pdfViewerControl.CurrentPage > _pdfViewerControl.Document.PageCount)
        {
            if (_pdfViewerControl != null)
                _pdfViewerControl.Annotations = null;
            return;
        }

        _pdfViewerControl.Annotations = _pdfViewerControl.Document
            .GetPage(_pdfViewerControl.CurrentPage)
            .GetAnnotations();
    }

    private void UpdateRedactionOverlays()
    {
        if (_pdfViewerControl == null)
            return;

        _pdfViewerControl.ClearPendingRedactions();
        _pdfViewerControl.ClearAppliedRedactions();

        if (DataContext is not MainWindowViewModel viewModel)
        {
            _pdfViewerControl.SetRedactionMarks(null);
            return;
        }

        var workflow = viewModel.RedactionWorkflow;
        _pdfViewerControl.SetRedactionMarks(workflow.HasPendingRedactions
            ? page => workflow.GetPendingForPage(page).SelectMany(p => p.DrawnAreas).ToArray()
            : null);

        var currentPage = viewModel.CurrentPageIndex + 1; // DisplayPageNumber is 1-based

        // Draw pending redactions (red dashed border)
        foreach (var pending in viewModel.RedactionWorkflow.GetPendingForPage(currentPage))
        {
            foreach (var area in pending.DrawnAreas)
                _pdfViewerControl.AddPendingRedaction(area);
        }

        // Draw applied redactions (black solid rectangle)
        foreach (var applied in viewModel.RedactionWorkflow.GetAppliedForPage(currentPage))
        {
            _pdfViewerControl.AddAppliedRedaction(applied.PageArea);
        }
    }

    private bool _isFullScreen;
    private bool? _isDarkPages; // null until the first session has restored it
    private WindowState _stateBeforeFullScreen;

    /// <summary>
    /// The window follows View ▸ Full Screen (#2316). Leaving puts back the state it had, which on
    /// macOS can be full screen too: the green button keeps the toolbar, this command hides it.
    /// </summary>
    private void OnViewingModeChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.IsDarkPages))
            _isDarkPages = (sender as MainWindowViewModel)?.IsDarkPages;
        if (e.PropertyName == nameof(MainWindowViewModel.ShownViewRotation))
        {
            // #2324: these are laid out once, where the page was; the viewer turns it in this same turn.
            Dispatcher.UIThread.Post(() =>
            {
                UpdateSearchHighlightsCanvas();
                UpdateRedactionOverlays();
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
            _pdfViewerControl?.Focus();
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
                focused is TextBox, focused is ComboBox, viewModel.ArmedAnnotationTool is not null || viewModel.IsCropMode || viewModel.IsCopyAreaMode || viewModel.Placement is not null, viewModel.IsFullScreen),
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

        if (viewModel.StickyNotePopup != null && !PressedInside("StickyNotePopupHost", e))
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
    private void RepositionFreeTextEditor(MainWindowViewModel viewModel)
    {
        var editor = viewModel.FreeTextEditor;
        if (editor == null)
            return;

        var host = this.FindControl<Border>("FreeTextEditorHost");
        var documentArea = this.FindControl<Control>("DocumentArea");
        if (host == null || documentArea == null || _pdfViewerControl == null)
            return;

        var dips = _pdfViewerControl.GetViewerPositionForPageRect(editor.PageNumber, editor.Rect);
        if (dips == null)
            return;

        var anchor = new Point(dips.Value.Left, dips.Value.Top);
        var inDocumentArea = _pdfViewerControl.TranslatePoint(anchor, documentArea) ?? anchor;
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

    /// <summary>
    /// Positions AND SIZES the card host at the note's /Popup /Rect, where the
    /// card opens (#1788, #1797; at rest the note is only its icon, #2455).
    /// <see cref="PdfViewerControl.GetViewerPositionForPageRect"/> is the one
    /// coordinate-conversion boundary crossed here — no independent DPI/zoom
    /// math lives in this file. Best-effort: if the viewer or the host is not
    /// ready yet (document not loaded, popup null), this simply no-ops — the
    /// host's IsVisible binding already hides it while StickyNotePopup is null.
    /// </summary>
    private void RepositionStickyNotePopup(MainWindowViewModel viewModel)
    {
        var popup = viewModel.StickyNotePopup;
        if (popup == null)
            return;

        var host = this.FindControl<Border>("StickyNotePopupHost");
        var documentArea = this.FindControl<Control>("DocumentArea");
        if (host == null || documentArea == null || _pdfViewerControl == null)
            return;

        // #1797: DisplayRect (the linked /Popup's own /Rect), not popup.Rect
        // (the note's TRUE anchor, which stays fixed — see StickyNotePopupViewModel).
        var dips = _pdfViewerControl.GetViewerPositionForPageRect(popup.PageNumber, popup.DisplayRect);
        if (dips == null)
            return;

        // #1794: the card's editing overlay covers exactly the same on-screen
        // rect the resting-state card occupies — the note's own top-left
        // corner, at its own size — not offset beside an icon.
        var anchor = new Point(dips.Value.Left, dips.Value.Top);
        var inDocumentArea = _pdfViewerControl.TranslatePoint(anchor, documentArea) ?? anchor;

        // #2455: a new card placed near the window's edge would open partly off-screen. Move
        // it, once, by the overflow, in points, so the saved card is where it was typed.
        var area = documentArea.Bounds.Size;
        if (popup.NeedsBringIntoView && area.Width > 0 && area.Height > 0 &&
            popup.DisplayRect.Width > 0 && popup.DisplayRect.Height > 0)
        {
            popup.NeedsBringIntoView = false;
            const double edge = 8;
            var dx = IntoView(inDocumentArea.X - edge, dips.Value.Width, area.Width - 2 * edge);
            var dy = IntoView(inDocumentArea.Y - edge, dips.Value.Height, area.Height - 2 * edge);
            if (dx != 0 || dy != 0)
            {
                var dipsPerPoint = dips.Value.Width / popup.DisplayRect.Width;
                // Screen y grows down, PDF y up.
                popup.MoveNewCardBy(dx / dipsPerPoint, -dy / dipsPerPoint);
                RepositionStickyNotePopup(viewModel);
                return;
            }
        }

        var top = Math.Max(0, inDocumentArea.Y);
        // #2524: the notices float over the top of the page (the XFA notice stays until closed),
        // above this card. Open the card below them rather than under them; the note keeps its place.
        if (this.FindControl<Control>("NoticeOverlay") is { IsVisible: true } notices &&
            notices.Bounds.Height > 0 &&
            notices.TranslatePoint(new Point(0, notices.Bounds.Height), documentArea) is { } noticesBottom &&
            top < noticesBottom.Y)
        {
            top = noticesBottom.Y + 4;
        }

        host.Margin = new Thickness(Math.Max(0, inDocumentArea.X), top, 0, 0);
        popup.CardWidthDips = Math.Max(1, dips.Value.Width);
        popup.CardHeightDips = Math.Max(1, dips.Value.Height);
    }

    /// <summary>How far to move a span starting at <paramref name="start"/> so it lies within [0, <paramref name="limit"/>]; the start wins when it cannot fit.</summary>
    private static double IntoView(double start, double length, double limit)
    {
        var shift = start + length > limit ? limit - (start + length) : 0;
        return start + shift < 0 ? -start : shift;
    }

    private void OnPageChanged(object? sender, PageChangedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel)
            return;

        // #1554: while the viewer swaps documents it reports pages of its own
        // rebuild; the incoming tab's page is the view model's, not those.
        if (_switchingSession)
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
    private void CloseToast()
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
