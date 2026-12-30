using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Reactive.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Avalonia.Controls;

namespace Excise.App.SingleView;

/// <summary>
/// The app where there is one screen and no windows (#2678): the page, two bars over it, and
/// <see cref="Panels"/> over both. Over the same view model as the desktop's main window.
/// </summary>
/// <remarks>
/// What the main window also connects and this does not, because the screen has nothing for it
/// yet: sticky notes, typing on the page, redaction marks.
/// </remarks>
internal partial class SingleMainView : UserControl
{
    private readonly ISettingsStore _settings;
    private readonly List<Action> _disconnect = [];
    private MainWindowViewModel? _connected;
    private readonly SingleMainViewSigning _signing;
    private readonly SingleMainViewFind _find;
    private readonly SingleMainViewFormFill _formFill;
    private readonly SingleMainViewPrint _print;
    private readonly SingleMainViewKeyboard _keyboard;
    private ToastService.ToastEventArgs? _shownToast;
    private DispatcherTimer? _toastTimer;
    private bool _closing;
    private DispatcherTimer? _tapTimer;
    private int _pagesTab;
    private (IShownDialog Sheet, PagesSheet Pages)? _pagesSheet;
    private bool _sideways; // a phone
    private bool _tablet;
    private bool _startsBelowTopBar;
    private double _sideWidth, _widthBeforeDrag;
    private bool _twoPages, _coverAlone;
    private double? _edgeDragStart;
    private bool _pagesBeside; // the Pages panel stays open beside the page, on a tablet or a phone held sideways
    /// <summary>The least width that has room for a panel, the page and the buttons side by side.</summary>
    private const double LeastSideways = 560;

    /// <summary>
    /// From this size on it is a tablet: what Android calls a medium window. By the window and not the device, so
    /// a narrow half of a tablet's screen gets the phone's layout.
    /// </summary>
    private const double TabletWidth = 600, TabletHeight = 480;

    /// <summary>Panels open beside the page and not over it.</summary>
    internal bool OpensBeside => _sideways || _tablet;

    internal bool IsTablet => _tablet;

    public SingleMainView() : this(new FileSettingsStore())
    {
    }

    internal SingleMainView(ISettingsStore settings)
    {
        _settings = settings;
        _signing = new SingleMainViewSigning(this);
        _find = new SingleMainViewFind(this);
        _formFill = new SingleMainViewFormFill(this);
        _print = new SingleMainViewPrint(this);
        _keyboard = new SingleMainViewKeyboard(this);
        InitializeComponent();
        InputWhileBusy.Refuse(this, () => _connected);
        Viewer.FocusHolder = FocusHolder;
        // The buttons at the side stay where they are and the keyboard covers the lower ones: in the room above it
        // they would lie on top of each other.
        KeyboardRoom.PropertyChanged += (_, e) =>
        {
            if (e.Property == Decorator.PaddingProperty)
                SideBar.Margin = new Thickness(0, 0, 0, -KeyboardRoom.Padding.Bottom);
        };
        Bars.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty)
                ArrangeForBars();
        };
        TopBar.SizeChanged += (_, _) => Arrange();
        Viewer.AddHandler(GotFocusEvent, (_, _) => _formFill.UpdateFormBarSoon(), RoutingStrategies.Bubble, handledEventsToo: true);
        Viewer.AddHandler(LostFocusEvent, (_, _) => _formFill.UpdateFormBarSoon(), RoutingStrategies.Bubble, handledEventsToo: true);
        Viewer.AddHandler(PointerPressedEvent, _keyboard.OnPagePressed, RoutingStrategies.Tunnel);
        Viewer.AddHandler(PointerPressedEvent, OnPagePressed, RoutingStrategies.Tunnel);
        Viewer.AddHandler(PointerWheelChangedEvent, (_, _) => _keyboard.HideMenu(), RoutingStrategies.Tunnel);
        SelectionMenu.AddHandler(Button.ClickEvent, (_, _) => _keyboard.HideMenu(), RoutingStrategies.Bubble, handledEventsToo: true);
        // Measured against this view and not the edge, which moves along only at the next layout.
        SidePaneEdge.AddHandler(PointerPressedEvent, (_, e) =>
        {
            _widthBeforeDrag = _sideWidth;
            _edgeDragStart = e.GetPosition(this).X;
        }, handledEventsToo: true);
        SidePaneEdge.AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (_edgeDragStart is { } start)
                SetSideWidth(_widthBeforeDrag + e.GetPosition(this).X - start);
        }, handledEventsToo: true);
        SidePaneEdge.DragCompleted += (_, _) =>
        {
            _edgeDragStart = null;
            if (_sideWidth != _widthBeforeDrag)
                _settings.Update(settings => settings.TabletPaneWidth = _sideWidth);
        };
        Viewer.AddHandler(KeyDownEvent, _formFill.OnViewerKeyDown, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    /// <summary>The open documents, this view's among them.</summary>
    internal SingleViewSession? Session { get; init; }

    internal MainWindowViewModel? Connected => _connected;
    internal List<Action> Disconnect => _disconnect;
    internal PagePlacementViewModel? Placement => _signing.Placement;
    internal bool PagesBeside { get => _pagesBeside; set => _pagesBeside = value; }

    internal void ShowDocumentCount()
    {
        var count = Session?.Documents.Count ?? 1;
        DocumentCount.Text = SideDocumentCount.Text = TabletDocumentCount.Text = count.ToString(CultureInfo.CurrentCulture);
        var name = UiText.Plural(nameof(Strings.OpenDocuments3_Other), count);
        AutomationProperties.SetName(DocumentsButton, name);
        AutomationProperties.SetName(SideDocumentsButton, name);
        AutomationProperties.SetName(TabletDocumentsButton, name);

        // The start screen has no bars, and documents can be open behind it.
        var others = Session?.Documents.Count(document => document != Session.Current && document.Path != null) ?? 0;
        StartDocumentsButton.IsVisible = others > 0;
        StartDocumentsButton.Content = UiText.Plural(nameof(Strings.OpenDocuments3_Other), others);
    }

    // ── a tablet, or a phone held upright or sideways (#2696) ────────────────────────────────────

    /// <summary>By this view's own size, which the keyboard does not take from.</summary>
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        var tablet = e.NewSize is { Width: >= TabletWidth, Height: >= TabletHeight };
        var sideways = !tablet && e.NewSize.Width > e.NewSize.Height && e.NewSize.Width >= LeastSideways;
        var turned = sideways != _sideways || tablet != _tablet;
        _sideways = sideways;
        _tablet = tablet;
        if (tablet)
            Bars.IsVisible = true;
        Panels.SheetsUnder = tablet ? TabletBar.Height : null;
        if (turned)
            ApplyTabletSettings();
        var chosen = tablet ? _settings.Load().TabletPaneWidth : null;
        SetSideWidth(chosen ?? Math.Min(e.NewSize.Width * 0.4, 360));
        if (turned && OpensBeside && _pagesSheet is { } open)
        {
            _pagesBeside = true;
            _pagesTab = open.Pages.SelectedTab;
            open.Sheet.Close();
        }
        Arrange();
        if (turned)
            Dispatcher.UIThread.Post(() =>
            {
                Arrange(); // the bars that have come on show have their height by now
                MakeRoomForKeyboard();
            }, DispatcherPriority.Background);
        if (turned && Placement is { IsPlaced: true })
            Dispatcher.UIThread.Post(_signing.BringPlacedIntoView, DispatcherPriority.Background);
    }

    /// <summary>
    /// The width of the panel beside the page. From the narrowest that has room for three thumbnails to half
    /// the screen.
    /// </summary>
    private void SetSideWidth(double width)
    {
        const double least = 340; // the names of the four tabs
        _sideWidth = Math.Clamp(width, least, Math.Max(least, Bounds.Width / 2));
        PagesPane.Width = _sideWidth;
        Find.WidthBeside = OpensBeside ? _sideWidth : null;
        Arrange();
    }

    /// <summary>What a tablet keeps from one document to the next. A narrow window is a phone's and has neither.</summary>
    private void ApplyTabletSettings()
    {
        if (_connected is not { } viewModel)
            return;
        var settings = _settings.Load();
        if (_tablet && viewModel.IsDocumentLoaded)
            _pagesBeside = settings.TabletPaneOpen;
        (_twoPages, _coverAlone) = (settings.TwoPageView, settings.CoverPageAlone);
        ShowPagesThatFit();
    }

    /// <summary>
    /// Two pages need room for both: beside a wide panel on a tablet held upright, they would not fit at the least zoom.
    /// </summary>
    private bool HasRoomForTwoPages => _tablet && Bounds.Width - Viewer.Margin.Left - Viewer.Margin.Right >= 560;

    private void ShowPagesThatFit()
    {
        if (_connected is { IsDocumentLoaded: true } viewModel)
            viewModel.PageLayout.ApplyPageSpreadPreference(_twoPages && HasRoomForTwoPages, _coverAlone);
    }

    /// <summary>
    /// Shows what goes with the way the phone is held and with what the reader is doing, and gives the page the
    /// room that is left. Upright, the bars lie over the page; what is there while something is done does not.
    /// </summary>
    internal void Arrange()
    {
        var loaded = _connected?.IsDocumentLoaded == true;
        var busy = FormBar.IsVisible || PlacementBar.IsVisible;
        UprightBars.IsVisible = !OpensBeside;
        TabletBar.IsVisible = _tablet && loaded;
        SideBar.IsVisible = _sideways && loaded && !busy;
        ShowPagesPane(OpensBeside && loaded && _pagesBeside);
        PagesPane.IsVisible = PagesPane.Child != null && (_tablet || !busy) && !Find.IsVisible;
        foreach (var button in new[] { SidePagesButton, TabletPagesButton })
            button.Classes.Set("active", PagesPane.IsVisible);
        foreach (var button in new[] { SideFindButton, TabletFindButton })
            button.Classes.Set("active", Find.IsVisible);

        var top = _sideways ? 0 : TopBar.Bounds.Height;
        var beside = PagesPane.IsVisible ? new Thickness(PagesPane.Width, 0, 0, 0)
            : Find.IsVisible ? Find.Covered
            : PlacementBar.IsVisible ? new Thickness(0, top, 0, PlacementBar.Bounds.Height)
            : FormBar.IsVisible ? new Thickness(0, top, 0, FormBar.Bounds.Height)
            : loaded && _startsBelowTopBar ? new Thickness(0, top, 0, 0)
            : default;
        if (_tablet)
        {
            var left = PagesPane.IsVisible ? PagesPane.Width : Find.IsVisible ? Find.Covered.Left : 0;
            var bottom = PlacementBar.IsVisible ? PlacementBar.Bounds.Height : FormBar.IsVisible ? FormBar.Bounds.Height : 0;
            beside = new Thickness(left, loaded ? TabletBar.Height : 0, 0, bottom);
        }
        PagesPane.Margin = Find.Margin = _tablet ? new Thickness(0, beside.Top, 0, beside.Bottom) : default;
        SidePaneEdge.IsVisible = _tablet && beside.Left > 0;
        SidePaneEdge.Margin = new Thickness(beside.Left - (SidePaneEdge.Width / 2), beside.Top, 0, beside.Bottom);
        Viewer.Margin = SideBar.IsVisible ? beside + new Thickness(0, 0, SideBar.Width, 0) : beside;
        ShowPagesThatFit();
        // Over the page and not over what is beside it.
        PageNumber.Margin = new Thickness(16 + Viewer.Margin.Left, 16, 16 + Viewer.Margin.Right, 16);
        Toast.Margin = PageNumber.Margin + new Thickness(0, _tablet ? beside.Top : 0, 0, 0);
        ShowPageNumber();
    }

    /// <summary>
    /// The bars lie over the page, so that it does not move when a tap brings them. At the very top of a document
    /// nothing could be scrolled out from under the upper one, so there the page begins below it.
    /// </summary>
    private void ArrangeForBars()
    {
        _startsBelowTopBar = Bars.IsVisible && Viewer.GetViewportDiagnostics().Offset.Y < 1;
        Arrange();
    }

    /// <summary>
    /// Avalonia asks how high the keyboard is only when it opens or closes. It has another height once the phone is
    /// turned, and what is at the bottom would be behind it.
    /// </summary>
    private void MakeRoomForKeyboard()
    {
        if (TopLevel.GetTopLevel(this)?.InputPane is not { State: InputPaneState.Open } keyboard
            || Math.Abs(keyboard.OccludedRect.Height - KeyboardRoom.Padding.Bottom) < 1)
            return;
        KeyboardRoom.Behavior = InputPaneAwareBehavior.None;
        KeyboardRoom.Behavior = InputPaneAwareBehavior.Resize; // asks again
    }

    private void ShowPageNumber() => PageNumber.IsVisible = _sideways
        ? SideBar.IsVisible && !PagesPane.IsVisible && !Find.IsVisible
        : !Bars.IsVisible; // a tablet has it in its bar

    internal void HideBars()
    {
        if (!_tablet)
            Bars.IsVisible = false;
    }

    private void ShowPagesPane(bool show)
    {
        if (!show || _connected is not { } viewModel)
        {
            if (PagesPane.Child is PagesSheet open)
                _pagesTab = open.SelectedTab;
            PagesPane.Child = null;
        }
        else if (PagesPane.Child == null)
        {
            PagesPane.Child = new PagesSheet(viewModel, _pagesTab, jump => jump()) { Classes = { "beside" } };
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ShowDocumentCount();
        Bars.IsVisible = true; // a document that comes to the front starts with its bars on show
        if (DataContext is MainWindowViewModel viewModel)
            Connect(viewModel);
        if (TopLevel.GetTopLevel(this) is { } topLevel)
        {
            topLevel.BackRequested += OnBackRequested;
            // Android gives the new size and the new keyboard in either order.
            EventHandler<SafeAreaChangedArgs> insetsChanged = (_, _) => MakeRoomForKeyboard();
            if (topLevel.InsetsManager is { } insets)
            {
                insets.SafeAreaChanged += insetsChanged;
                _disconnect.Add(() => insets.SafeAreaChanged -= insetsChanged);
            }
            topLevel.AddHandler(KeyDownEvent, _keyboard.OnKeyDown, RoutingStrategies.Bubble);
            _disconnect.Add(() =>
            {
                topLevel.BackRequested -= OnBackRequested;
                topLevel.RemoveHandler(KeyDownEvent, _keyboard.OnKeyDown);
            });
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        CloseToast();
        _tapTimer?.Stop();
        ShowPagesPane(false); // it lets go of its pictures, and is made again when this view is back
        foreach (var disconnect in _disconnect)
            disconnect();
        _disconnect.Clear();
        _connected = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void Connect(MainWindowViewModel viewModel)
    {
        _connected = viewModel;

        viewModel.PerformancePrefs.SettingsApplied += OnPerformanceSettingsApplied;
        _disconnect.Add(() => viewModel.PerformancePrefs.SettingsApplied -= OnPerformanceSettingsApplied);
        var settings = _settings.Load();
        if (viewModel.Session.WindowPreferencesApplied)
        {
            OnPerformanceSettingsApplied(viewModel, viewModel.PerformancePrefs.Settings);
        }
        else
        {
            viewModel.PerformancePrefs.ApplyPersistedPreferences(settings);
            viewModel.PerformancePrefs.ApplyPersistedPerformanceSettings(settings);
        }
        // These may have been switched while another document was in front.
        viewModel.RecoveryActions.KeepUnsavedWork = settings.KeepUnsavedWork;
        viewModel.PageDisplay.IsDarkPages = settings.DarkPages;
        viewModel.Navigation.CropsMargins = settings.CropMargins;

        AppearanceService.Apply(Application.Current, viewModel.Session.Appearance);
        PropertyChangedEventHandler appearanceChanged = (_, e) =>
        {
            if (e.PropertyName == nameof(SessionActions.Appearance))
                AppearanceService.Apply(Application.Current, viewModel.Session.Appearance);
        };
        PropertyChangedEventHandler placementChanged = (_, e) =>
        {
            if (e.PropertyName == nameof(PlacementActions.Placement))
                _signing.ShowPlacement(viewModel);
        };
        viewModel.Placing.PropertyChanged += placementChanged;
        _disconnect.Add(() => viewModel.Placing.PropertyChanged -= placementChanged);
        viewModel.Session.PropertyChanged += appearanceChanged;
        _disconnect.Add(() => viewModel.Session.PropertyChanged -= appearanceChanged);
        PropertyChangedEventHandler propertyChanged = (_, e) =>
        {
            if (e.PropertyName == nameof(MainWindowViewModel.IsDocumentLoaded))
            {
                Bars.IsVisible = true; // a new document starts with its bars on show
                _pagesBeside = false;
                ApplyTabletSettings();
                ArrangeForBars();
                if (viewModel.IsDocumentLoaded && _shownToast?.Severity == ToastService.ToastSeverity.Error)
                    CloseToast(); // it was about a document that did not open
                _pagesTab = 0;
            }
            else if (e.PropertyName == nameof(MainWindowViewModel.OperationStatus))
                _print.ShowPrintStatus(viewModel);
        };
        viewModel.PropertyChanged += propertyChanged;
        _disconnect.Add(() => viewModel.PropertyChanged -= propertyChanged);
        PropertyChangedEventHandler searchChanged = (_, e) =>
        {
            if (e.PropertyName == nameof(DocumentSearchViewModel.IsSearchVisible))
                _find.ShowFind(viewModel.Search.IsSearchVisible);
        };
        viewModel.Search.PropertyChanged += searchChanged;
        _disconnect.Add(() => viewModel.Search.PropertyChanged -= searchChanged);

        // #2664: what is being typed is unsaved work too.
        EventHandler<TextChangedEventArgs> typed = (_, _) => viewModel.RecoveryActions.NoteTyping();
        AddHandler(TextBox.TextChangedEvent, typed);
        _disconnect.Add(() => RemoveHandler(TextBox.TextChangedEvent, typed));

        var toasts = viewModel.ToastService;
        toasts.ToastRequested += OnToastRequested;
        toasts.ToastDismissed += OnToastDismissed;
        _disconnect.Add(() =>
        {
            toasts.ToastRequested -= OnToastRequested;
            toasts.ToastDismissed -= OnToastDismissed;
        });

        _print.ShowPrintStatus(viewModel);
        ConnectViewer(viewModel);
        _find.Connect(viewModel);
        _signing.ConnectPlacement(viewModel);
        ConnectMargins(viewModel);
        ApplyTabletSettings();
        _find.ShowFind(viewModel.Search.IsSearchVisible);
        ArrangeForBars();
    }

    private void OnSignClicked(object? sender, RoutedEventArgs e) => _signing.OnSignClicked(sender, e);
    private void OnPlacementDoneClicked(object? sender, RoutedEventArgs e) => _signing.OnPlacementDoneClicked(sender, e);
    private void OnPlacementCancelClicked(object? sender, RoutedEventArgs e) => _signing.OnPlacementCancelClicked(sender, e);
    private void OnFindCoverageChanged(object? sender, EventArgs e) => _find.OnFindCoverageChanged(sender, e);
    private void OnFindTypingFinished(object? sender, EventArgs e) => _find.OnFindTypingFinished(sender, e);
    private void OnFindOptionsRequested(object? sender, EventArgs e) => _find.OnFindOptionsRequested(sender, e);
    private void OnPreviousFieldClicked(object? sender, RoutedEventArgs e) => _formFill.OnPreviousFieldClicked(sender, e);
    private void OnNextFieldClicked(object? sender, RoutedEventArgs e) => _formFill.OnNextFieldClicked(sender, e);
    private void OnDoneFillingClicked(object? sender, RoutedEventArgs e) => _formFill.OnDoneFillingClicked(sender, e);

    internal MarginFinder? Margins { get; private set; }

    private void ConnectMargins(MainWindowViewModel viewModel)
    {
        PropertyChangedEventHandler navigationChanged = (_, e) =>
        {
            if (e.PropertyName == nameof(PageNavigationViewModel.HeldLeft))
                UpdateHeldLeft(viewModel);
        };
        viewModel.Navigation.PropertyChanged += navigationChanged;
        UpdateHeldLeft(viewModel);
        var finder = Margins = new MarginFinder(viewModel);
        _disconnect.Add(() =>
        {
            viewModel.Navigation.PropertyChanged -= navigationChanged;
            finder.Stop();
        });
    }

    /// <summary>While something is placed the margins can be scrolled to, for it may belong there.</summary>
    internal void UpdateHeldLeft(MainWindowViewModel viewModel) =>
        Viewer.HeldLeft = Placement == null ? viewModel.Navigation.HeldLeft : null;

    private void ConnectViewer(MainWindowViewModel viewModel)
    {
        _ = new ViewerConnection(Viewer, viewModel, () => viewModel.CommentsPane.SelectedArea, _disconnect.Add);

        EventHandler<Size> viewportChanged = (_, _) =>
        {
            if (FormBar.IsVisible) // the keyboard came up, or the phone was turned
                Dispatcher.UIThread.Post(() => Viewer.ShowFocusedFormField(), DispatcherPriority.Background);
        };
        Viewer.VisibleViewportChanged += viewportChanged;
        _disconnect.Add(() => Viewer.VisibleViewportChanged -= viewportChanged);

        EventHandler selectAll = (_, _) => Viewer.SelectAllText();
        viewModel.ClipboardEdit.SelectAllTextRequested += selectAll;
        _disconnect.Add(() => viewModel.ClipboardEdit.SelectAllTextRequested -= selectAll);
    }

    private void OnPerformanceSettingsApplied(object? sender, PerformanceSettings settings) =>
        ViewerConnection.ApplyPerformance(Viewer, settings);

    private void OnPageChanged(object? sender, PageChangedEventArgs e)
    {
        if (_connected != null)
            _connected.CurrentPageIndex = e.PageNumber - 1;
    }

    /// <summary>
    /// A tap on the page, but not on a field in it, hides or shows the bars. After the time a second tap
    /// has to come in, or a double tap would flash them.
    /// </summary>
    private void OnPageTapped(object? sender, TappedEventArgs e)
    {
        _tapTimer?.Stop();
        _tapped = e.Handled || IsOnControl(e.Source) ? null : (e.Source, e.Timestamp);
        // Quicker than dragging, where the item starts far from its place.
        if (Placement is { } placement)
        {
            if (Viewer.TryGetPagePoint(e.GetPosition(Viewer), out var page, out var x, out var y))
                placement.PutDownAt(page, x, y);
            return;
        }
        // A tap beside the field being filled in ends that and nothing else.
        if (e.Handled || FormBar.IsVisible || IsOnControl(e.Source))
            return;
        if (_connected is { } viewModel)
            viewModel.CommentsPane.Selected = null; // its mark has been seen
        if (Find.IsVisible || OpensBeside)
            return;
        if (_tapTimer == null)
        {
            _tapTimer = new DispatcherTimer
            {
                Interval = Application.Current?.PlatformSettings?.GetDoubleTapTime(e.Pointer.Type) ?? TimeSpan.FromMilliseconds(300),
            };
            _tapTimer.Tick += (_, _) =>
            {
                _tapTimer.Stop();
                Bars.IsVisible = !Bars.IsVisible;
            };
        }
        _tapTimer.Start();
    }

    private void OnPageDoubleTapped(object? sender, TappedEventArgs e) => DoubleTap(e.Source, e.GetPosition(Viewer));

    /// <summary>From page width a double tap goes closer to where it was, and from anywhere else to page width.</summary>
    private void DoubleTap(object? source, Point at)
    {
        _tapTimer?.Stop();
        if (Placement != null || IsOnControl(source) || _connected is not { } viewModel)
            return;
        if (viewModel.Navigation.FitMode == ZoomFitMode.FitWidth)
            Viewer.ZoomAt(viewModel.ZoomLevel * 2, at);
        else
            viewModel.Navigation.ZoomFitWidth();
    }

    /// <summary>
    /// What the last tap hit. Avalonia raises nothing for a second tap that hits another control than the first,
    /// which it does when the picture of the page arrives between the two.
    /// </summary>
    private (object? On, ulong Time)? _tapped;

    private void OnPagePressed(object? sender, PointerPressedEventArgs e)
    {
        var first = _tapped;
        _tapped = null;
        // The first of the two may have been on a panel that it closed.
        if (e.ClickCount == 2 && first is { } tap && e.Timestamp - tap.Time < 500 && !ReferenceEquals(e.Source, tap.On))
            DoubleTap(e.Source, e.GetPosition(Viewer));
    }

    private static bool IsOnControl(object? source) =>
        SingleMainViewFormFill.FieldOf(source) != null || (source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) != null;

    // ── selected text ───────────────────────────────────────────────────────

    /// <summary>Puts the menu under the selection and its handles; above it when there is no room, and else in the middle.</summary>
    private void OnFingerSelectionChanged(object? sender, FingerSelectionChangedEventArgs e)
    {
        const double gap = 8, handle = 24;
        var covered = _tablet ? Viewer.Margin
            : Find.IsVisible ? Find.Covered
            : Bars.IsVisible && !_sideways ? new Thickness(0, TopBar.Bounds.Height, 0, BottomBar.Bounds.Height)
            : default;
        var top = covered.Top;
        var bottom = Overlay.Bounds.Height - covered.Bottom;
        if (e.Bounds?.Translate((Vector)Viewer.Bounds.Position) is not { } selection || selection.Bottom < top || selection.Top > bottom)
        {
            SelectionMenu.IsVisible = false;
            return;
        }

        var size = ShowSelectionMenu();
        var y = selection.Bottom + handle + gap;
        if (y + size.Height > bottom)
            y = selection.Top - gap - size.Height;
        if (y < top)
            y = (top + bottom - size.Height) / 2;
        Canvas.SetTop(SelectionMenu, y);
        Canvas.SetLeft(SelectionMenu, Math.Clamp(
            selection.Center.X - (size.Width / 2),
            Viewer.Bounds.X + gap, Math.Max(Viewer.Bounds.X + gap, Viewer.Bounds.Right - size.Width - gap)));
    }

    private Size ShowSelectionMenu()
    {
        SelectionMenu.IsVisible = true;
        SelectionMenu.Measure(Size.Infinity);
        return SelectionMenu.DesiredSize;
    }

    internal void ShowSelectionMenuAt(Point at)
    {
        var size = ShowSelectionMenu();
        Canvas.SetLeft(SelectionMenu, Math.Clamp(at.X, 0, Math.Max(0, Overlay.Bounds.Width - size.Width)));
        Canvas.SetTop(SelectionMenu, Math.Clamp(at.Y, 0, Math.Max(0, Overlay.Bounds.Height - size.Height)));
    }

    private async void OnCopySelectionClicked(object? sender, RoutedEventArgs e)
    {
        if (_connected is not { } viewModel)
            return;
        await viewModel.ClipboardEdit.CopyTextCommand.Execute();
            Viewer.ClearTextSelection();
    }

    private void OnFindSelectionClicked(object? sender, RoutedEventArgs e) => _find.OnFindSelectionClicked(sender, e);

    internal void FinishFillingIn() => _formFill.FinishFillingIn();

    /// <summary>
    /// Back closes the open panel, drops what is being placed, closes the text selection, the form bar, Find or Pages, then
    /// the document, and only then leaves the app. Decided before anything is awaited: an unhandled Back leaves at
    /// once, with the question still on screen.
    /// </summary>
    private void OnBackRequested(object? sender, RoutedEventArgs e)
    {
        if (CloseOnTop())
        {
            e.Handled = true;
        }
        else if (_closing || _connected?.IsDocumentLoaded == true)
        {
            e.Handled = true;
            _ = CloseDocumentAsync();
        }
    }

    /// <summary>Closes what is over the page or was opened last. False when only the document is left.</summary>
    internal bool CloseOnTop()
    {
        if (Panels.CloseTop())
            return true;
        if (Placement != null)
            _connected?.Placing.Cancel();
        else if (SelectionMenu.IsVisible)
        {
            _keyboard.HideMenu();
            Viewer.ClearTextSelection();
        }
        else if (FormBar.IsVisible)
            FinishFillingIn();
        else if (Find.IsVisible)
            _connected?.Search.CloseSearchCommand?.Execute().Subscribe();
        else if (PagesPane.IsVisible && !_tablet) // there it is a part of the screen that stays
        {
            _pagesBeside = false;
            Arrange();
        }
        else
            return false;
        return true;
    }

    internal void CloseDocument() => _ = CloseDocumentAsync();

    private void OnCloseDocumentClicked(object? sender, RoutedEventArgs e)
    {
        if (Placement != null)
            _connected?.Placing.Cancel(); // as Android's Back does
        else
            _ = CloseDocumentAsync();
    }

    private async Task CloseDocumentAsync()
    {
        if (_closing || _connected is not { } viewModel)
            return;
        _closing = true;
        try
        {
            await viewModel.CloseDocumentCommand.Execute();
        }
        finally
        {
            _closing = false;
        }
    }

    private void OnDocumentsClicked(object? sender, RoutedEventArgs e)
    {
        if (_connected is not { } viewModel || Session is not { } session)
            return;

        _ = viewModel.PageTyping.Finish(); // so the list knows of it
        Action close = () => { };
        var sheet = Panels.CreateSheet(Strings.OpenDocuments, new OpenDocumentsSheet(session, next =>
        {
            close();
            _ = next();
        }));
        close = () => sheet.Close();
        _ = sheet.ShowAsync<object?>();
    }

    private void OnPagesClicked(object? sender, RoutedEventArgs e) => TogglePages(tab: null);

    /// <param name="tab">The tab to show, or null for the last one. The one on show closes the panel.</param>
    internal void TogglePages(int? tab)
    {
        if (_connected is not { } viewModel)
            return;
        if (OpensBeside)
        {
            if (PagesPane is { IsVisible: true, Child: PagesSheet shown } && tab is { } other && shown.SelectedTab != other)
            {
                shown.SelectedTab = other;
                return;
            }
            _pagesBeside = !PagesPane.IsVisible;
            _pagesTab = tab ?? _pagesTab;
            if (_pagesBeside && PagesPane.Child is PagesSheet behindFind)
                behindFind.SelectedTab = tab ?? behindFind.SelectedTab;
            if (_tablet)
                _settings.Update(settings => settings.TabletPaneOpen = _pagesBeside);
            if (Find.IsVisible)
                viewModel.Search.CloseSearchCommand?.Execute().Subscribe();
            Arrange();
            return;
        }

        Action close = () => { };
        var pages = new PagesSheet(viewModel, tab ?? _pagesTab, jump =>
        {
            close();
            jump();
            HideBars(); // or they would cover the top and bottom of the page gone to
        });
        var sheet = Panels.CreateSheet(Strings.Pages, pages, tall: true);
        _pagesSheet = (sheet, pages);
        close = () => sheet.Close();
        _ = ShowAsync();

        async Task ShowAsync()
        {
            await sheet.ShowAsync<object?>();
            _pagesSheet = null;
            _pagesTab = pages.SelectedTab; // the next look at the outline starts there
        }
    }

    private void OnSideFindClicked(object? sender, RoutedEventArgs e) => _find.OnSideFindClicked(sender, e);

    private void OnMoreClicked(object? sender, RoutedEventArgs e)
    {
        if (_connected is not { } viewModel)
            return;

        Action close = () => { };
        var sheet = Panels.CreateSheet(Strings.More, new MoreSheet(viewModel, choice =>
        {
            close();
            Choose(viewModel, choice);
        }, () => _settings.Update(settings =>
        {
            settings.CropMargins = viewModel.Navigation.CropsMargins;
            settings.DarkPages = viewModel.PageDisplay.IsDarkPages;
            if (HasRoomForTwoPages)
                settings.TwoPageView = _twoPages = viewModel.PageLayout.IsTwoPageView;
        }), HasRoomForTwoPages));
        close = () => sheet.Close();
        _ = sheet.ShowAsync<object?>();
    }

    private void Choose(MainWindowViewModel viewModel, MoreChoice choice)
    {
        switch (choice)
        {
            case MoreChoice.Share:
                _ = viewModel.ShareOut.ShareAsync();
                break;
            case MoreChoice.GoToPage:
                GoToPage();
                break;
            case MoreChoice.FormsData:
                ShowFormsData(viewModel);
                break;
            case MoreChoice.Settings:
                ShowSettings();
                break;
            case MoreChoice.Help:
                ShowHelp();
                break;
            default:
                ICommand command = choice switch
                {
                    MoreChoice.Save => viewModel.SaveFileCommand,
                    MoreChoice.SaveAs => viewModel.SaveAsCommand,
                    MoreChoice.Print => viewModel.Printing.PrintCommand,
                    MoreChoice.RotateView => viewModel.ViewTurn.RotateViewRightCommand,
                    MoreChoice.Bookmark => viewModel.BookmarksPane.ToggleCurrentPageCommand,
                    MoreChoice.Properties => viewModel.DocumentProperties.DocumentPropertiesCommand,
                    _ => throw new ArgumentOutOfRangeException(nameof(choice)),
                };
                command.Execute(null);
                break;
        }
    }

    private void ShowFormsData(MainWindowViewModel viewModel)
    {
        Action close = () => { };
        var sheet = Panels.CreateSheet(Strings.CommentsAndFormData, new FormsDataSheet(choice =>
        {
            close();
            ICommand command = choice switch
            {
                FormsDataChoice.Import => viewModel.FormsData.ImportFormsDataCommand,
                FormsDataChoice.ExportComments => viewModel.FormsData.ExportCommentsCommand,
                FormsDataChoice.ExportFormData => viewModel.FormsData.ExportFormDataCommand,
                _ => throw new ArgumentOutOfRangeException(nameof(choice)),
            };
            command.Execute(null);
        }));
        close = () => sheet.Close();
        _ = sheet.ShowAsync<object?>();
    }

    internal void ShowSettings()
    {
        if (_connected is { } viewModel)
            _ = Panels.CreateSheet(Strings.Settings, new SettingsSheet(viewModel)).ShowAsync<object?>();
    }

    internal void ShowHelp() =>
        _ = Panels.CreateSheet(Strings.Help, new HelpSheet(OpenHelpPage), tall: true).ShowAsync<object?>();

    internal void GoToPage()
    {
        if (_connected is { } viewModel)
            _ = GoToPageAsync(viewModel);
    }

    private void OpenHelpPage(string title, Control page) =>
        _ = Panels.CreateSheet(title, page, tall: true).ShowAsync<object?>();

    private async Task GoToPageAsync(MainWindowViewModel viewModel)
    {
        var panel = new GoToPagePanel(viewModel.Navigation, viewModel.TotalPages);
        var dialog = Panels.CreateDialog(Strings.GoToPage, panel);
        panel.Finished += (_, page) => dialog.Close(page);
        dialog.Opened += (_, _) => panel.FocusText();
        if (await dialog.ShowAsync<int?>() is not { } index)
            return;
        viewModel.Navigation.JumpTo(index);
        HideBars(); // or they would cover the top of the page gone to
    }

    private void OnToastRequested(object? sender, ToastService.ToastEventArgs e)
    {
        _shownToast = e;
        Toast.Severity = e.Severity switch
        {
            ToastService.ToastSeverity.Error => NoticeSeverity.Error,
            ToastService.ToastSeverity.Warning => NoticeSeverity.Warning,
            ToastService.ToastSeverity.Success => NoticeSeverity.Success,
            _ => NoticeSeverity.Informational,
        };
        Toast.Title = e.Message;
        Toast.Message = e.Details;
        Toast.ActionLabel = e.Action?.Label;
        Toast.IsOpen = true;

        _toastTimer?.Stop();
        // Nothing else on this screen says that a save failed, so that stays until it is closed.
        if (e.Severity is ToastService.ToastSeverity.Error or ToastService.ToastSeverity.Warning)
            return;
        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(e.Action == null ? 5 : 8) };
        _toastTimer.Tick += (_, _) => CloseToast();
        _toastTimer.Start();
    }

    private void OnToastDismissed(object? sender, ToastService.ToastEventArgs e)
    {
        if (ReferenceEquals(e, _shownToast))
            CloseToast();
    }

    private void OnStopXfaScripts(object? sender, EventArgs e) =>
        (DataContext as MainWindowViewModel)?.FormFields.XfaRuns.StopCommand.Execute().Subscribe();

    private void OnToastActionRequested(object? sender, EventArgs e)
    {
        var action = _shownToast?.Action;
        CloseToast();
        _ = action?.RunAsync();
    }

    private void CloseToast()
    {
        _toastTimer?.Stop();
        _toastTimer = null;
        _shownToast = null;
        Toast.IsOpen = false;
    }
}
