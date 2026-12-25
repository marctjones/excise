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
using Excise.Avalonia.Controls;
using Excise.Core.Document;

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
    private ToastService.ToastEventArgs? _shownToast;
    private DispatcherTimer? _toastTimer;
    private bool _closing;
    private DispatcherTimer? _tapTimer;
    private PdfField? _fieldBeingFilledIn;
    private bool _backToPageWidth;
    private double? _heldZoom; // the zoom while a form is filled in sideways, where page width would change with the bars
    private bool _formBarUpdatePosted;
    private int _pagesTab;
    private (IShownDialog Sheet, PagesSheet Pages)? _pagesSheet;
    private bool _sideways; // a phone
    private bool _tablet;
    private bool _pagesBeside; // the Pages panel stays open beside the page, on a tablet or a phone held sideways
    private bool _wentToMatch; // since Find was opened

    /// <summary>The zoom a field is filled in at when the page was smaller: its real size.</summary>
    private const double FillInZoom = 1.0;

    /// <summary>The least width that has room for a panel, the page and the buttons side by side.</summary>
    private const double LeastSideways = 560;

    /// <summary>
    /// From this size on it is a tablet: what Android calls a medium window. By the window and not the device, so
    /// a narrow half of a tablet's screen gets the phone's layout.
    /// </summary>
    private const double TabletWidth = 600, TabletHeight = 480;

    /// <summary>Panels open beside the page and not over it.</summary>
    private bool OpensBeside => _sideways || _tablet;

    public SingleMainView() : this(new FileSettingsStore())
    {
    }

    internal SingleMainView(ISettingsStore settings)
    {
        _settings = settings;
        InitializeComponent();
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
                ShowPageNumber();
        };
        Viewer.AddHandler(GotFocusEvent, (_, _) => UpdateFormBarSoon(), RoutingStrategies.Bubble, handledEventsToo: true);
        Viewer.AddHandler(LostFocusEvent, (_, _) => UpdateFormBarSoon(), RoutingStrategies.Bubble, handledEventsToo: true);
        Viewer.AddHandler(PointerPressedEvent, OnPagePressed, RoutingStrategies.Tunnel);
        Viewer.AddHandler(KeyDownEvent, OnViewerKeyDown, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    /// <summary>The open documents, this view's among them.</summary>
    internal SingleViewSession? Session { get; init; }

    internal void ShowDocumentCount()
    {
        var count = Session?.Documents.Count ?? 1;
        DocumentCount.Text = SideDocumentCount.Text = TabletDocumentCount.Text = count.ToString(CultureInfo.CurrentCulture);
        var name = count == 1 ? "1 open document" : $"{count} open documents";
        AutomationProperties.SetName(DocumentsButton, name);
        AutomationProperties.SetName(SideDocumentsButton, name);
        AutomationProperties.SetName(TabletDocumentsButton, name);

        // The start screen has no bars, and documents can be open behind it.
        var others = Session?.Documents.Count(document => document != Session.Current && document.Path != null) ?? 0;
        StartDocumentsButton.IsVisible = others > 0;
        StartDocumentsButton.Content = others == 1 ? "1 open document" : $"{others} open documents";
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
        // The narrowest that has room for three thumbnails, and on a larger phone some more.
        var beside = Math.Clamp(e.NewSize.Width * 0.4, 312, 360);
        PagesPane.Width = beside;
        Find.WidthBeside = OpensBeside ? beside : null;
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
        if (turned && _placement is { IsPlaced: true })
            Dispatcher.UIThread.Post(BringPlacedIntoView, DispatcherPriority.Background);
    }

    /// <summary>
    /// Shows what goes with the way the phone is held and with what the reader is doing, and gives the page the
    /// room that is left. Upright, the bars lie over the page; what is there while something is done does not.
    /// </summary>
    private void Arrange()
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
            : default;
        if (_tablet)
        {
            var left = PagesPane.IsVisible ? PagesPane.Width : Find.IsVisible ? Find.Covered.Left : 0;
            var bottom = PlacementBar.IsVisible ? PlacementBar.Bounds.Height : FormBar.IsVisible ? FormBar.Bounds.Height : 0;
            beside = new Thickness(left, loaded ? TabletBar.Height : 0, 0, bottom);
        }
        PagesPane.Margin = Find.Margin = _tablet ? new Thickness(0, beside.Top, 0, beside.Bottom) : default;
        Viewer.Margin = SideBar.IsVisible ? beside + new Thickness(0, 0, SideBar.Width, 0) : beside;
        // Over the page and not over what is beside it.
        PageNumber.Margin = new Thickness(16 + Viewer.Margin.Left, 16, 16 + Viewer.Margin.Right, 16);
        Toast.Margin = PageNumber.Margin + new Thickness(0, _tablet ? beside.Top : 0, 0, 0);
        ShowPageNumber();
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

    private void HideBars()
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
            topLevel.AddHandler(KeyDownEvent, IgnoreBackAsEscape, RoutingStrategies.Tunnel);
            _disconnect.Add(() =>
            {
                topLevel.BackRequested -= OnBackRequested;
                topLevel.RemoveHandler(KeyDownEvent, IgnoreBackAsEscape);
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

        viewModel.PerformanceSettingsApplied += OnPerformanceSettingsApplied;
        _disconnect.Add(() => viewModel.PerformanceSettingsApplied -= OnPerformanceSettingsApplied);
        var settings = _settings.Load();
        if (viewModel.WindowPreferencesApplied)
        {
            OnPerformanceSettingsApplied(viewModel, viewModel.PerformanceSettings);
        }
        else
        {
            viewModel.ApplyPersistedPreferences(settings);
            viewModel.ApplyPersistedPerformanceSettings(settings);
        }
        // These may have been switched while another document was in front.
        viewModel.KeepUnsavedWork = settings.KeepUnsavedWork;
        viewModel.IsDarkPages = settings.DarkPages;
        viewModel.Navigation.CropsMargins = settings.CropMargins;

        AppearanceService.Apply(Application.Current, viewModel.Appearance);
        PropertyChangedEventHandler propertyChanged = (_, e) =>
        {
            if (e.PropertyName == nameof(MainWindowViewModel.Appearance))
                AppearanceService.Apply(Application.Current, viewModel.Appearance);
            else if (e.PropertyName == nameof(MainWindowViewModel.IsDocumentLoaded))
            {
                Bars.IsVisible = true; // a new document starts with its bars on show
                _pagesBeside = false;
                Arrange();
                _pagesTab = 0;
            }
            else if (e.PropertyName == nameof(MainWindowViewModel.Placement))
                ShowPlacement(viewModel);
            else if (e.PropertyName == nameof(MainWindowViewModel.IsSearchVisible))
                ShowFind(viewModel.IsSearchVisible);
            else if (e.PropertyName == nameof(MainWindowViewModel.DisplayPageNumber))
                UpdateSinglePageMarks(viewModel);
            else if (e.PropertyName == nameof(MainWindowViewModel.OperationStatus))
                ShowPrintStatus(viewModel);
        };
        viewModel.PropertyChanged += propertyChanged;
        _disconnect.Add(() => viewModel.PropertyChanged -= propertyChanged);

        // #2664: what is being typed is unsaved work too.
        Func<IReadOnlyList<(PdfField Field, string Text)>> typing = Viewer.UncommittedFormFieldText;
        viewModel.ReadUncommittedFormFieldText = typing;
        _disconnect.Add(() =>
        {
            // A new activity's view may have come first.
            if (viewModel.ReadUncommittedFormFieldText == typing)
                viewModel.ReadUncommittedFormFieldText = null;
        });
        EventHandler<TextChangedEventArgs> typed = (_, _) => viewModel.NoteTyping();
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

        ShowPrintStatus(viewModel);
        ConnectViewer(viewModel);
        ConnectMarks(viewModel);
        ConnectPlacement(viewModel);
        ConnectMargins(viewModel);
        ShowFind(viewModel.IsSearchVisible);
        Arrange();
    }

    private void ShowPrintStatus(MainWindowViewModel viewModel) =>
        PrintStatus.IsVisible = viewModel.Printing.IsPrinting && !string.IsNullOrEmpty(viewModel.OperationStatus);

    /// <summary>The matches, and the comment chosen in the Pages panel: marked on the page and brought into view (#2692).</summary>
    private void ConnectMarks(MainWindowViewModel viewModel)
    {
        var search = viewModel.Search;
        var comments = viewModel.CommentsPane;
        EventHandler matchesChanged = (_, _) => UpdateMarks(viewModel);
        PropertyChangedEventHandler commentsChanged = (_, e) =>
        {
            if (e.PropertyName == nameof(CommentsPaneViewModel.SelectedArea))
                UpdateMarks(viewModel);
        };
        // Once the page change that comes with it has been laid out, as in the main window (#2523).
        EventHandler<PdfPageRect> reveal = (_, area) =>
            Dispatcher.UIThread.Post(() => Viewer.RevealPageArea(area), DispatcherPriority.Background);
        EventHandler<PdfPageRect> matchReached = (_, _) => _wentToMatch = true;
        EventHandler focusField = (_, _) => Find.FocusField();

        search.SearchHighlightsChanged += matchesChanged;
        search.SearchMatchRevealRequested += reveal;
        search.SearchMatchRevealRequested += matchReached;
        search.SearchFocusRequested += focusField;
        comments.PropertyChanged += commentsChanged;
        comments.RevealRequested += reveal;
        _disconnect.Add(() =>
        {
            search.SearchHighlightsChanged -= matchesChanged;
            search.SearchMatchRevealRequested -= reveal;
            search.SearchMatchRevealRequested -= matchReached;
            search.SearchFocusRequested -= focusField;
            comments.PropertyChanged -= commentsChanged;
            comments.RevealRequested -= reveal;
        });
        UpdateMarks(viewModel);
    }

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
    private void UpdateHeldLeft(MainWindowViewModel viewModel) =>
        Viewer.HeldLeft = _placement == null ? viewModel.Navigation.HeldLeft : null;

    private void UpdateMarks(MainWindowViewModel viewModel)
    {
        var (marksOn, current) = Marks(viewModel);
        Viewer.SetSearchHighlights(marksOn, current);
        UpdateSinglePageMarks(viewModel);
    }

    /// <summary>For a document that asks to be shown one page at a time.</summary>
    private void UpdateSinglePageMarks(MainWindowViewModel viewModel)
    {
        var (marksOn, current) = Marks(viewModel);
        Viewer.SetCurrentPageSearchHighlights(marksOn?.Invoke(viewModel.DisplayPageNumber) ?? [], current);
    }

    private static (Func<int, IReadOnlyList<PdfPageRect>>? On, IReadOnlyList<PdfPageRect> Current) Marks(MainWindowViewModel viewModel)
    {
        var search = viewModel.Search;
        if (search.SearchMatches.Count > 0)
            return (search.GetPageSearchHighlights, search.CurrentSearchMatchArea);
        if (viewModel.CommentsPane.SelectedArea is { } comment)
            return (page => page == comment.PageNumber ? [comment] : [], [comment]);
        return (null, []);
    }

    private void ConnectViewer(MainWindowViewModel viewModel)
    {
        Viewer.DocumentWorkTracker = viewModel.DocumentWork;
        Viewer.FormFieldRefusal = viewModel.RefusalToFill;

        Func<int?> mostVisiblePage = () => Viewer.MostVisiblePage;
        viewModel.ViewerMostVisiblePageProvider = mostVisiblePage;
        _disconnect.Add(() =>
        {
            // The next activity's view may already have taken over.
            if (viewModel.ViewerMostVisiblePageProvider == mostVisiblePage)
                viewModel.ViewerMostVisiblePageProvider = null;
        });

        void SetViewport(Size size)
        {
            viewModel.ViewportWidth = size.Width;
            viewModel.ViewportHeight = size.Height;
        }
        EventHandler<Size> viewportChanged = (_, size) =>
        {
            SetViewport(size);
            if (FormBar.IsVisible) // the keyboard came up, or the phone was turned
                Dispatcher.UIThread.Post(() => Viewer.ShowFocusedFormField(), DispatcherPriority.Background);
        };
        SetViewport(Viewer.GetVisibleViewportSize());
        Viewer.VisibleViewportChanged += viewportChanged;
        _disconnect.Add(() => Viewer.VisibleViewportChanged -= viewportChanged);

        EventHandler preservePosition = (_, _) => Viewer.PreserveContinuousReadingPositionOnNextRebuild();
        viewModel.PreserveReadingPositionRequested += preservePosition;
        _disconnect.Add(() => viewModel.PreserveReadingPositionRequested -= preservePosition);

        EventHandler<PdfDocument> keepPages = (_, reopened) => Viewer.KeepPagesOnScreenUntilRendered(reopened);
        viewModel.KeepPagesOnScreenRequested += keepPages;
        _disconnect.Add(() => viewModel.KeepPagesOnScreenRequested -= keepPages);

        // Text typed in a field and not yet committed counts before a save or a close.
        EventHandler commitTyping = (_, _) => Viewer.CommitFormFieldTyping();
        viewModel.CommitFormFieldTypingRequested += commitTyping;
        _disconnect.Add(() => viewModel.CommitFormFieldTypingRequested -= commitTyping);

        EventHandler selectAll = (_, _) => Viewer.SelectAllText();
        viewModel.SelectAllTextRequested += selectAll;
        _disconnect.Add(() => viewModel.SelectAllTextRequested -= selectAll);

        EventHandler structureChanged = (_, _) => Viewer.RefreshAfterStructureChange();
        viewModel.DocumentStructureChanged += structureChanged;
        _disconnect.Add(() => viewModel.DocumentStructureChanged -= structureChanged);
    }

    private void OnPerformanceSettingsApplied(object? sender, PerformanceSettings settings)
    {
        Viewer.ContinuousTileCacheByteBudget = settings.TileCacheBudgetBytes;
        Viewer.SinglePageCacheCapacity = settings.SinglePageCachedPages;
        Viewer.ContinuousRenderConcurrency = settings.RenderThreads;
    }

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
        if (_placement is { } placement)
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
        if (_placement != null || IsOnControl(source) || _connected is not { } viewModel)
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
        FieldOf(source) != null || (source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) != null;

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

        SelectionMenu.IsVisible = true;
        SelectionMenu.Measure(Size.Infinity);
        var size = SelectionMenu.DesiredSize;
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

    private async void OnCopySelectionClicked(object? sender, RoutedEventArgs e)
    {
        if (_connected is not { } viewModel)
            return;
        await viewModel.CopyTextCommand.Execute();
        Viewer.ClearTextSelection();
    }

    private void OnFindSelectionClicked(object? sender, RoutedEventArgs e)
    {
        if (_connected is not { } viewModel)
            return;
        viewModel.UseSelectionForFindCommand.Execute().Subscribe();
        Viewer.ClearTextSelection();
    }

    // ── find ────────────────────────────────────────────────────────────────

    private void ShowFind(bool show)
    {
        if (Find.IsVisible == show)
            return;
        if (show && FormBar.IsVisible)
            FinishFillingIn();
        Find.IsVisible = show;
        if (show)
            _pagesBeside = false; // Find takes its place
        else
        {
            Viewer.Focus(); // the keyboard goes with the field
            if (_wentToMatch)
                HideBars(); // the page moves up to the top of the screen, and the title would cover the match
        }
        _wentToMatch = false;
        UpdateLayout();
        Arrange();
    }

    private void OnFindCoverageChanged(object? sender, EventArgs e) => Arrange();

    /// <summary>Puts the keyboard away, which leaves room for the page above the matches.</summary>
    private void OnFindTypingFinished(object? sender, EventArgs e) => Viewer.Focus();

    private void OnFindOptionsRequested(object? sender, EventArgs e)
    {
        _ = Panels.CreateSheet("Find options", new FindOptions()).ShowAsync<object?>();
    }

    // ── filling in a form ───────────────────────────────────────────────────

    /// <summary>The form field that <paramref name="source"/> is the input of, or a part of it.</summary>
    private static Control? FieldOf(object? source)
    {
        for (var current = source as StyledElement; current != null; current = current.Parent)
        {
            if (current is Control { Tag: PdfField } input)
                return input;
        }
        return null;
    }

    /// <summary>Later, because a zoom builds the inputs again and the focus is nowhere for a moment.</summary>
    private void UpdateFormBarSoon()
    {
        if (_formBarUpdatePosted)
            return;
        _formBarUpdatePosted = true;
        Dispatcher.UIThread.Post(() =>
        {
            _formBarUpdatePosted = false;
            UpdateFormBar();
        }, DispatcherPriority.Background);
    }

    private void UpdateFormBar()
    {
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        // A check box needs no keyboard, so a tap on one opens nothing; Next can still stop at it.
        if (_connected is not { } viewModel || FieldOf(focused) is not { Tag: PdfField field } input
            || (!FormBar.IsVisible && focused is not TextBox))
        {
            FormBar.IsVisible = false;
            Arrange();
            if (FocusHolder.IsFocused)
                Viewer.Focus(); // the field is gone, and the keyboard goes with it
            // What comes back beside the page would cut it off. Unless the reader has zoomed since.
            if (_heldZoom != null && _connected?.ZoomLevel == _heldZoom)
                _connected.Navigation.ZoomFitWidth();
            _heldZoom = null;
            _fieldBeingFilledIn = null;
            return;
        }

        if (!FormBar.IsVisible)
        {
            // The form's bar and the list of matches need the same place, and the field was tapped last.
            if (Find.IsVisible)
            {
                viewModel.CloseSearchCommand?.Execute().Subscribe();
                input.Focus();
            }
            _backToPageWidth = viewModel.Navigation.FitMode == ZoomFitMode.FitWidth;
            // Sideways the page gets the width of what is beside it. Fitted to that, it would be laid out again
            // under the field, which would lose the keyboard.
            _heldZoom = OpensBeside && _backToPageWidth ? viewModel.ZoomLevel : null;
            if (_heldZoom is { } pageWidth)
                viewModel.Navigation.SetManualZoom(pageWidth);
            Bars.IsVisible = true;
            FormBar.IsVisible = true;
            // The first field of a form is at the top of its page, where the bar would hide it.
            UpdateLayout();
            Arrange();
            UpdateLayout();
        }
        FormFieldName.Text = AutomationProperties.GetName(input);
        if (field.FullName == _fieldBeingFilledIn?.FullName)
            return;
        _fieldBeingFilledIn = field;
        var held = _heldZoom == viewModel.ZoomLevel;
        Viewer.ShowFocusedFormField(focused is TextBox ? FillInZoom : 0);
        if (held)
            _heldZoom = viewModel.ZoomLevel;
    }

    private void OnPreviousFieldClicked(object? sender, RoutedEventArgs e) => Viewer.MoveToFormField(backward: true);

    private void OnNextFieldClicked(object? sender, RoutedEventArgs e) => Viewer.MoveToFormField(backward: false);

    private void OnDoneFillingClicked(object? sender, RoutedEventArgs e) => FinishFillingIn();

    /// <summary>
    /// The keyboard's arrow key, which arrives as Enter. It is asked for as Go: for Next, Avalonia on Android
    /// moves the focus itself and sends Enter too, which is two moves.
    /// </summary>
    private void OnViewerKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || !FormBar.IsVisible || e.Source is not TextBox { AcceptsReturn: false })
            return;
        e.Handled = true;
        if (!Viewer.MoveToFormField(backward: false))
            FinishFillingIn();
    }

    private void FinishFillingIn()
    {
        Viewer.CommitFormFieldTyping();
        Viewer.Focus();
        if (_backToPageWidth)
            _connected?.Navigation.ZoomFitWidth();
    }

    /// <summary>
    /// Back closes the open panel, drops what is being placed, closes the text selection, the form bar, Find or Pages, then
    /// the document, and only then leaves the app. Decided before anything is awaited: an unhandled Back leaves at
    /// once, with the question still on screen.
    /// </summary>
    private void OnBackRequested(object? sender, RoutedEventArgs e)
    {
        if (Panels.CloseTop())
        {
            e.Handled = true;
        }
        else if (_placement != null)
        {
            e.Handled = true;
            _connected?.Placing.Cancel();
        }
        else if (SelectionMenu.IsVisible)
        {
            e.Handled = true;
            Viewer.ClearTextSelection();
        }
        else if (FormBar.IsVisible)
        {
            e.Handled = true;
            FinishFillingIn();
        }
        else if (Find.IsVisible)
        {
            e.Handled = true;
            _connected?.CloseSearchCommand?.Execute().Subscribe();
        }
        else if (PagesPane.IsVisible)
        {
            e.Handled = true;
            _pagesBeside = false;
            Arrange();
        }
        else if (_closing || _connected?.IsDocumentLoaded == true)
        {
            e.Handled = true;
            _ = CloseDocumentAsync();
        }
    }

    /// <summary>
    /// Android's Back button arrives twice: as Escape, and then as <see cref="OnBackRequested"/>.
    /// Escape would press a panel's Cancel button, and Back would then close the document as well.
    /// Escape on a real keyboard still counts.
    /// </summary>
    private static void IgnoreBackAsEscape(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && e.PhysicalKey != PhysicalKey.Escape)
            e.Handled = true;
    }

    private void OnCloseDocumentClicked(object? sender, RoutedEventArgs e)
    {
        if (_placement != null)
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

        viewModel.FinishTypingOnPage(); // so the list knows of it
        Action close = () => { };
        var sheet = Panels.CreateSheet("Open Documents", new OpenDocumentsSheet(session, next =>
        {
            close();
            _ = next();
        }));
        close = () => sheet.Close();
        _ = sheet.ShowAsync<object?>();
    }

    private void OnPagesClicked(object? sender, RoutedEventArgs e)
    {
        if (_connected is not { } viewModel)
            return;
        if (OpensBeside)
        {
            _pagesBeside = !PagesPane.IsVisible;
            if (Find.IsVisible)
                viewModel.CloseSearchCommand?.Execute().Subscribe();
            Arrange();
            return;
        }

        Action close = () => { };
        var pages = new PagesSheet(viewModel, _pagesTab, jump =>
        {
            close();
            jump();
            HideBars(); // or they would cover the top and bottom of the page gone to
        });
        var sheet = Panels.CreateSheet("Pages", pages, tall: true);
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

    private void OnSideFindClicked(object? sender, RoutedEventArgs e)
    {
        var command = Find.IsVisible ? _connected?.CloseSearchCommand : _connected?.ShowSearchCommand;
        command?.Execute().Subscribe();
    }

    private void OnMoreClicked(object? sender, RoutedEventArgs e)
    {
        if (_connected is not { } viewModel)
            return;

        Action close = () => { };
        var sheet = Panels.CreateSheet("More", new MoreSheet(viewModel, choice =>
        {
            close();
            Choose(viewModel, choice);
        }, () => _settings.Update(settings =>
        {
            settings.CropMargins = viewModel.Navigation.CropsMargins;
            settings.DarkPages = viewModel.IsDarkPages;
        })));
        close = () => sheet.Close();
        _ = sheet.ShowAsync<object?>();
    }

    private void Choose(MainWindowViewModel viewModel, MoreChoice choice)
    {
        switch (choice)
        {
            case MoreChoice.Share:
                _ = viewModel.ShareAsync();
                break;
            case MoreChoice.GoToPage:
                _ = GoToPageAsync(viewModel);
                break;
            case MoreChoice.Settings:
                _ = Panels.CreateSheet("Settings", new SettingsSheet(viewModel)).ShowAsync<object?>();
                break;
            case MoreChoice.Help:
                _ = Panels.CreateSheet("Help", new HelpSheet(OpenHelpPage), tall: true).ShowAsync<object?>();
                break;
            default:
                ICommand command = choice switch
                {
                    MoreChoice.Save => viewModel.SaveFileCommand,
                    MoreChoice.SaveAs => viewModel.SaveAsCommand,
                    MoreChoice.Print => viewModel.PrintCommand,
                    MoreChoice.RotateView => viewModel.RotateViewRightCommand,
                    MoreChoice.Bookmark => viewModel.BookmarksPane.ToggleCurrentPageCommand,
                    MoreChoice.Properties => viewModel.DocumentPropertiesCommand,
                    _ => throw new ArgumentOutOfRangeException(nameof(choice)),
                };
                command.Execute(null);
                break;
        }
    }

    private void OpenHelpPage(string title, Control page) =>
        _ = Panels.CreateSheet(title, page, tall: true).ShowAsync<object?>();

    private async Task GoToPageAsync(MainWindowViewModel viewModel)
    {
        var panel = new GoToPagePanel(viewModel.Navigation, viewModel.TotalPages);
        var dialog = Panels.CreateDialog("Go to Page", panel);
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
