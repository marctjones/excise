using System;
using System.Collections.Generic;
using System.Reactive;
using System.Threading.Tasks;
using Excise.App.Models;
using Excise.App.Services.Host;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Microsoft.Extensions.Logging;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// Page navigation and zoom: the current page, next/previous/go-to, the zoom level, the fit
/// modes and the viewport they fit against, and the persisted zoom preference. Split out of
/// <c>MainWindowViewModel</c> (#2381). The main view-model forwards the members its bindings and
/// its other features use; what this needs from the open document comes through
/// <see cref="IPageNavigationHost"/>.
/// </summary>
internal sealed class PageNavigationViewModel : ViewModelBase
{
    private const double ZoomStep = 1.25;

    private readonly DocumentViewportSession _session;
    private readonly ISettingsStore _settingsStore;
    private readonly ILogger _logger;
    private readonly IPageNavigationHost _host;

    public PageNavigationViewModel(
        DocumentViewportSession session,
        ISettingsStore settingsStore,
        ILogger logger,
        IPageNavigationHost host)
    {
        _session = session;
        _settingsStore = settingsStore;
        _logger = logger;
        _host = host;

        ZoomInCommand = ReactiveCommand.Create(ZoomIn);
        ZoomOutCommand = ReactiveCommand.Create(ZoomOut);
        ZoomActualSizeCommand = ReactiveCommand.Create(ZoomActualSize);
        ZoomFitWidthCommand = ReactiveCommand.Create(ZoomFitWidth);
        ZoomFitPageCommand = ReactiveCommand.Create(ZoomFitPage);
        NextPageCommand = ReactiveCommand.Create(NextPage);
        PreviousPageCommand = ReactiveCommand.Create(PreviousPage);
        GoToPageCommand = ReactiveCommand.Create<int>(GoToPage);
        ZoomToCommand = ReactiveCommand.Create<double>(SetManualZoom);
        // Always executable (an empty history does nothing); menus bind IsEnabled to
        // CanGoBack/CanGoForward. A canExecute observable would need WhenAnyValue, which is not
        // trim-safe, or a subject this type would have to dispose.
        GoBackCommand = ReactiveCommand.Create(GoBack);
        GoForwardCommand = ReactiveCommand.Create(GoForward);
        CommitPageBoxCommand = ReactiveCommand.Create(CommitPageBox);
        RevertPageBoxCommand = ReactiveCommand.Create(RefreshPageBox);
        LinkClickedCommand = ViewerEventCommand.Create<LinkClickedEventArgs>(e => FollowInternalLink(e.PageNumber, e.Left, e.Top));
    }

    /// <summary>The viewer's internal-link click, bound in MainWindow.axaml (#2431).</summary>
    public ReactiveCommand<LinkClickedEventArgs, Unit> LinkClickedCommand { get; }

    public ReactiveCommand<Unit, Unit> ZoomInCommand { get; }
    public ReactiveCommand<Unit, Unit> ZoomOutCommand { get; }
    public ReactiveCommand<Unit, Unit> ZoomActualSizeCommand { get; }
    public ReactiveCommand<Unit, Unit> ZoomFitWidthCommand { get; }
    public ReactiveCommand<Unit, Unit> ZoomFitPageCommand { get; }

    /// <summary>Zoom to a level (1.0 is 100 %), clamped to the supported range: the toolbar's zoom presets (#2322).</summary>
    public ReactiveCommand<double, Unit> ZoomToCommand { get; }
    public ReactiveCommand<Unit, Unit> NextPageCommand { get; }
    public ReactiveCommand<Unit, Unit> PreviousPageCommand { get; }

    /// <summary>Go to a 0-based page index; an index outside the document is ignored.</summary>
    public ReactiveCommand<int, Unit> GoToPageCommand { get; }

    private int TotalPages => _host.TotalPages;

    // ── Current page ──────────────────────────────────────────────────────

    public int CurrentPageIndex
    {
        get => _session.CurrentPageIndex;
        set
        {
            if (_session.CurrentPageIndex == value)
                return;

            _host.OnCurrentPageIndexChanging();
            this.RaisePropertyChanging(nameof(CurrentPageIndex));
            _session.SetCurrentPageIndex(value);
            this.RaisePropertyChanged(nameof(CurrentPageIndex));
            this.RaisePropertyChanged(nameof(CurrentPage));
            this.RaisePropertyChanged(nameof(DisplayPageNumber));
            RefreshPageBox();
            _host.OnCurrentPageIndexChanged();
        }
    }

    /// <summary>1-based, for <c>PdfViewerControl.CurrentPage</c>.</summary>
    public int CurrentPage => CurrentPageIndex + 1;

    public int DisplayPageNumber => CurrentPageIndex + 1;

    internal void NextPage()
    {
        if (CurrentPageIndex < TotalPages - 1)
            CurrentPageIndex++;
    }

    internal void PreviousPage()
    {
        if (CurrentPageIndex > 0)
            CurrentPageIndex--;
    }

    internal void GoToPage(int pageIndex)
    {
        _logger.LogInformation("Navigating to page {PageIndex}", pageIndex);
        if (pageIndex >= 0 && pageIndex < TotalPages && pageIndex != CurrentPageIndex)
            CurrentPageIndex = pageIndex;
    }

    internal void GoToFirstPage() => GoToPage(0);

    internal void GoToLastPage()
    {
        if (TotalPages > 0)
            GoToPage(TotalPages - 1);
    }

    /// <summary>
    /// An internal link was clicked. <paramref name="pageNumber"/> is 1-based; a destination
    /// outside the document is ignored.
    /// </summary>
    internal void FollowInternalLink(int pageNumber, double? left = null, double? top = null) =>
        JumpTo(pageNumber - 1, left, top);

    // ── Back and forward (#2314) ──────────────────────────────────────────

    private const int MaxHistory = 100;
    private readonly LinkedList<int> _back = new();
    private readonly Stack<int> _forward = new();
    private bool _canGoBack;
    private bool _canGoForward;

    /// <summary>Return to the page before the last jump (Alt+Left; Cmd+[ on macOS).</summary>
    public ReactiveCommand<Unit, Unit> GoBackCommand { get; }

    /// <summary>Undo a Go Back (Alt+Right; Cmd+] on macOS).</summary>
    public ReactiveCommand<Unit, Unit> GoForwardCommand { get; }

    public bool CanGoBack
    {
        get => _canGoBack;
        private set => this.RaiseAndSetIfChanged(ref _canGoBack, value);
    }

    public bool CanGoForward
    {
        get => _canGoForward;
        private set => this.RaiseAndSetIfChanged(ref _canGoForward, value);
    }

    /// <summary>
    /// A jump the reader may want to return from: a link, an outline entry, the page box. The
    /// page it leaves goes on the back list and the forward list is cleared, as in a browser.
    /// Paging and scrolling are not jumps. An index outside the document is ignored.
    /// </summary>
    /// <param name="left">With <paramref name="top"/>, a place on the page in its own units (#2781), or null.</param>
    internal void JumpTo(int pageIndex, double? left = null, double? top = null)
    {
        if (pageIndex < 0 || pageIndex >= TotalPages)
            return;
        if (pageIndex != CurrentPageIndex)
            LeaveFor(pageIndex);
        if (left != null || top != null)
            PlaceRequested?.Invoke(this, new PagePlace(pageIndex + 1, left, top));
    }

    /// <summary>The viewer should go to this place on the current page.</summary>
    internal event EventHandler<PagePlace>? PlaceRequested;

    private void LeaveFor(int pageIndex)
    {
        _back.AddLast(CurrentPageIndex);
        if (_back.Count > MaxHistory)
            _back.RemoveFirst();
        _forward.Clear();
        CurrentPageIndex = pageIndex;
        RefreshHistoryState();
    }

    private void GoBack()
    {
        if (TakeValidPage(() => _back.Count > 0, TakeLastBack) is not { } target)
            return;
        _forward.Push(CurrentPageIndex);
        CurrentPageIndex = target;
        RefreshHistoryState();
    }

    private void GoForward()
    {
        if (TakeValidPage(() => _forward.Count > 0, _forward.Pop) is not { } target)
            return;
        _back.AddLast(CurrentPageIndex);
        CurrentPageIndex = target;
        RefreshHistoryState();
    }

    private int TakeLastBack()
    {
        var page = _back.Last!.Value;
        _back.RemoveLast();
        return page;
    }

    /// <summary>The next entry that is still a page of the document; entries past its end are dropped.</summary>
    private int? TakeValidPage(Func<bool> any, Func<int> take)
    {
        while (any())
        {
            var page = take();
            if (page >= 0 && page < TotalPages && page != CurrentPageIndex)
                return page;
        }
        RefreshHistoryState();
        return null;
    }

    /// <summary>
    /// Renumber the history after pages moved (#2388): each entry follows its page. An entry the
    /// map sends outside the document is dropped.
    /// </summary>
    internal void RemapHistory(Func<int, int> map)
    {
        ArgumentNullException.ThrowIfNull(map);
        var back = new List<int>(_back);
        _back.Clear();
        foreach (var page in back)
            _back.AddLast(map(page));

        var forward = _forward.ToArray();   // top first
        _forward.Clear();
        for (var i = forward.Length - 1; i >= 0; i--)
            _forward.Push(map(forward[i]));
        RefreshHistoryState();
    }

    /// <summary>Forget the history: another document, or its pages changed in a way no map follows.</summary>
    internal void ClearHistory()
    {
        _back.Clear();
        _forward.Clear();
        RefreshHistoryState();
    }

    private void RefreshHistoryState()
    {
        CanGoBack = _back.Count > 0;
        CanGoForward = _forward.Count > 0;
    }

    // ── Page box (#2315) ──────────────────────────────────────────────────

    private string _pageBoxText = string.Empty;
    private string _pageCountText = string.Empty;

    /// <summary>Go to the page typed in the page box (Enter).</summary>
    public ReactiveCommand<Unit, Unit> CommitPageBoxCommand { get; }

    /// <summary>Put the current page back in the page box (Escape, or the box lost focus).</summary>
    public ReactiveCommand<Unit, Unit> RevertPageBoxCommand { get; }

    /// <summary>
    /// The status bar's page box: the current page's label (ISO 32000-2 §12.4.2, e.g. "iv" in a
    /// book's front matter) or its number when the document has no labels. Typing a label or a
    /// number and pressing Enter goes there.
    /// </summary>
    public string PageBoxText
    {
        get => _pageBoxText;
        set => this.RaiseAndSetIfChanged(ref _pageBoxText, value ?? string.Empty);
    }

    /// <summary>"of 12", or "(5 of 12)" when the page box shows a label that is not the page number.</summary>
    public string PageCountText
    {
        get => _pageCountText;
        private set => this.RaiseAndSetIfChanged(ref _pageCountText, value);
    }

    /// <summary>The current page's label, or its 1-based number when it has none.</summary>
    internal string CurrentPageLabel => LabelOf(CurrentPage);

    /// <summary>A 1-based page's label, or its number when it has none.</summary>
    internal string LabelOf(int pageNumber)
    {
        string? label = null;
        try
        {
            label = _host.PdfCoreDocument?.GetPageLabel(pageNumber);
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            // A malformed /PageLabels tree must not break navigation; show the number.
            _logger.LogDebug(ex, "Could not read the label of page {Page}", pageNumber);
        }
        return string.IsNullOrEmpty(label)
            ? pageNumber.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : label;
    }

    /// <summary>Show the current page in the page box. Called on every page change and when the document changes.</summary>
    internal void RefreshPageBox()
    {
        if (TotalPages < 1)
        {
            PageBoxText = string.Empty;
            PageCountText = string.Empty;
            return;
        }

        var label = CurrentPageLabel;
        PageBoxText = label;
        var number = CurrentPage.ToString(System.Globalization.CultureInfo.InvariantCulture);
        PageCountText = label == number
            ? UiText.Format(Strings.Of2, TotalPages)
            : UiText.Format(Strings.Of3, number, TotalPages);
    }

    private void CommitPageBox()
    {
        if (ResolvePageBoxText(PageBoxText) is { } pageIndex)
            JumpTo(pageIndex);
        // Also when the page did not change or the text named no page: show what is current.
        RefreshPageBox();
    }

    /// <summary>
    /// The 0-based page the text names, or null. A page label wins over a page number, as in
    /// other readers: in a book whose body starts at physical page 15, "1" is the body's first
    /// page. Labels compare without case ("IV" finds "iv"). A number no label matches is a
    /// physical page number.
    /// </summary>
    internal int? ResolvePageBoxText(string? text)
    {
        var typed = text?.Trim();
        if (string.IsNullOrEmpty(typed) || TotalPages < 1)
            return null;

        if (_host.PdfCoreDocument != null)
        {
            for (var pageNumber = 1; pageNumber <= TotalPages; pageNumber++)
            {
                string? label;
                try
                {
                    label = _host.PdfCoreDocument.GetPageLabel(pageNumber);
                }
                catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
                {
                    _logger.LogDebug(ex, "Could not read the page labels");
                    break;
                }

                if (label == null)
                    continue;
                if (string.Equals(label, typed, StringComparison.OrdinalIgnoreCase))
                    return pageNumber - 1;
            }
        }

        return int.TryParse(typed, System.Globalization.NumberStyles.Integer,
                   System.Globalization.CultureInfo.InvariantCulture, out var number) &&
               number >= 1 && number <= TotalPages
            ? number - 1
            : null;
    }

    // ── Zoom ──────────────────────────────────────────────────────────────

    public double ZoomLevel
    {
        get => _session.ZoomLevel;
        set => ApplyZoomTransition(_session.SetManualZoom(value));
    }

    internal ZoomFitMode FitMode => _session.FitMode;

    internal void ApplyZoomTransition(ZoomTransition transition)
    {
        if (FitMode != ZoomFitMode.FitWidth)
            HeldLeft = null;
        if (!transition.ZoomChanged)
            return;

        this.RaisePropertyChanged(nameof(ZoomLevel));
        _host.OnZoomLevelChanged();
        if (transition.ShouldPersist)
            SaveZoomPreference();
    }

    private void ZoomIn() =>
        ZoomLevel = Math.Min(ZoomLevel * ZoomStep, DocumentViewportSession.MaximumZoom);

    private void ZoomOut() =>
        ZoomLevel = Math.Max(ZoomLevel / ZoomStep, DocumentViewportSession.MinimumZoom);

    private void ZoomActualSize()
    {
        _logger.LogInformation("Setting zoom to actual size (100%)");
        ZoomLevel = 1.0;
    }

    /// <summary>
    /// Clamp a viewer-originated zoom to the supported range. Both this method
    /// and direct <see cref="ZoomLevel"/> assignments explicitly end fit mode.
    /// </summary>
    internal void SetManualZoom(double zoom)
    {
        ZoomLevel = Math.Clamp(
            zoom,
            DocumentViewportSession.MinimumZoom,
            DocumentViewportSession.MaximumZoom);
    }

    /// <summary>Back to 100 % without touching the persisted preference (document closed).</summary>
    internal void ResetZoomWithoutPersisting() =>
        ApplyZoomTransition(_session.ResetZoomWithoutPersisting());

    /// <summary>A zoom restored from a document's saved state: manual, and not persisted again.</summary>
    internal void RestoreManualZoom(double zoom) =>
        ApplyZoomTransition(_session.RestoreManualZoom(zoom));

    /// <summary>
    /// Resize zoom to fit the page width and latch that fit mode so subsequent
    /// viewport-size changes re-apply it until the user manually zooms.
    /// </summary>
    internal void ZoomFitWidth()
    {
        _logger.LogInformation("Setting zoom to fit width");
        double zoom;
        double? heldLeft = null;
        if (TryGetMaxPageDimensionsInViewerDips(out var pageW, out _) &&
            ViewportWidth > 0)
        {
            // Tiny gutter so the page edge does not touch the scrollbar or
            // central-pane border.
            const double margin = 8;
            var across = PagesAcrossForFit;
            var target = Math.Max(1.0, ViewportWidth - margin - SpreadGapsDip(across));
            zoom = Math.Clamp(
                target / (pageW * across),
                DocumentViewportSession.MinimumZoom,
                DocumentViewportSession.MaximumZoom);
            _logger.LogDebug("Fit width: viewport={Viewport}, page={Page}, zoom={Zoom:P0}",
                ViewportWidth, pageW, zoom);
            if (PrintedColumnToFit() is { } column)
            {
                const double beside = 8;
                var closer = Math.Min(
                    Math.Max(1.0, ViewportWidth - (2 * beside)) / column.Width, DocumentViewportSession.MaximumZoom);
                if (closer > zoom)
                {
                    zoom = closer;
                    heldLeft = ((column.Left + column.Right) / 2) - (ViewportWidth / 2 / zoom);
                }
            }
        }
        else
        {
            zoom = 1.0;
        }

        ApplyZoomTransition(_session.SetAutomaticFitZoom(ZoomFitMode.FitWidth, zoom));
        HeldLeft = heldLeft;
    }

    // ── Without the blank margins (#2695) ─────────────────────────────────

    /// <summary>Fit Width fits what is printed on the pages and leaves their blank margins off the screen.</summary>
    internal bool CropsMargins
    {
        get => _cropsMargins;
        set
        {
            if (_cropsMargins == value)
                return;
            _cropsMargins = value;
            this.RaisePropertyChanged();
            ReapplyFitModeIfNeeded();
        }
    }

    private bool _cropsMargins;

    /// <summary>For <see cref="PdfViewerControl.HeldLeft"/>.</summary>
    internal double? HeldLeft
    {
        get => _heldLeft;
        private set => this.RaiseAndSetIfChanged(ref _heldLeft, value);
    }

    private double? _heldLeft;
    private PrintedColumn? _printedColumn;
    private int _printedColumnRotation;

    /// <summary>
    /// Pages near the reader's have print in <paramref name="column"/>. It only ever gets wider, so that turning
    /// back and forth between two pages does not change the zoom each time.
    /// </summary>
    internal void IncludePrinted(PrintedColumn column, int viewRotation)
    {
        var all = _printedColumn is { } known && _printedColumnRotation == viewRotation ? known.Union(column) : column;
        if (all == _printedColumn && _printedColumnRotation == viewRotation)
            return;
        _printedColumn = all;
        _printedColumnRotation = viewRotation;
        ReapplyFitModeIfNeeded();
    }

    private PrintedColumn? PrintedColumnToFit() =>
        CropsMargins && _session.ViewMode == PdfViewMode.Continuous && PagesAcrossForFit == 1 &&
        _printedColumnRotation == _host.ShownViewRotation
            ? _printedColumn
            : null;

    internal void ZoomFitPage()
    {
        _logger.LogInformation("Setting zoom to fit page");
        double zoom;
        if (TryGetMaxPageDimensionsInViewerDips(out var pageW, out var pageH) &&
            ViewportWidth > 0 && ViewportHeight > 0)
        {
            const double marginH = 8;
            const double marginV = 8;
            var across = PagesAcrossForFit;
            var targetW = Math.Max(1.0, ViewportWidth - marginH - SpreadGapsDip(across));
            var targetH = Math.Max(1.0, ViewportHeight - marginV);
            // Whichever dimension is the binding constraint wins.
            zoom = Math.Clamp(
                Math.Min(targetW / (pageW * across), targetH / pageH),
                DocumentViewportSession.MinimumZoom,
                DocumentViewportSession.MaximumZoom);
            _logger.LogDebug("Fit page: vp=({Vw}x{Vh}), pg=({Pw}x{Ph}), zoom={Zoom:P0}",
                ViewportWidth, ViewportHeight, pageW, pageH, zoom);
        }
        else
        {
            zoom = 1.0;
        }

        ApplyZoomTransition(_session.SetAutomaticFitZoom(ZoomFitMode.FitPage, zoom));
    }

    /// <summary>
    /// Page dimensions in DISPLAYED dips at zoom 1.0. Since the #693 fix,
    /// every view mode shows a page at pt × 96/72 × zoom on screen.
    /// Fit-width/fit-page therefore compute zoom against 96-dpi dips;
    /// using the 120-dpi internal size here made continuous fit-width
    /// silently underfill the viewport by 20%. Reads page size from the
    /// parsed PdfCoreDocument so fit calculations share the live document's
    /// rotation-aware page geometry rather than a stale rendered bitmap.
    /// </summary>
    // #2313: the two-page view fits both pages and the gap between them, which does not scale
    // with zoom (the viewer's PageGapDip).
    private int PagesAcrossForFit => Math.Max(1, _host.PagesAcross);

    private static double SpreadGapsDip(int across) => (across - 1) * Excise.Avalonia.Controls.PdfViewerControl.PageGapDip;

    private bool TryGetMaxPageDimensionsInViewerDips(out double widthDip, out double heightDip)
    {
        // Largest page width/height across the WHOLE document (rotation-aware via
        // VisualWidth/VisualHeight). Fit-Width / Fit-Page use the MAX, not the
        // current page: the continuous view shares one zoom across all pages and
        // centres each page horizontally, so fitting only the current page left
        // any wider page (e.g. a landscape/rotated page in an otherwise portrait
        // document) overflowing the viewport and shifted off-centre. Fitting the
        // widest page makes every page fit and centre consistently (#847).
        widthDip = 0; heightDip = 0;
        var doc = _host.PdfCoreDocument;
        if (doc == null || doc.PageCount < 1) return false;
        for (int pageNumber = 1; pageNumber <= doc.PageCount; pageNumber++)
        {
            var page = doc.GetPage(pageNumber).TurnedForView(_host.ShownViewRotation);
            var viewerRect = PdfCoordinateMapper.ToViewerDips(
                page,
                PdfPageRect.VisualPoints(pageNumber, 0, 0, page.VisualWidth, page.VisualHeight),
                96);
            if (viewerRect.Width > widthDip) widthDip = viewerRect.Width;
            if (viewerRect.Height > heightDip) heightDip = viewerRect.Height;
        }
        return widthDip > 0 && heightDip > 0;
    }

    // ── Viewport ──────────────────────────────────────────────────────────

    // Viewport dimensions (set by the view for accurate zoom calculations).
    // Re-applies the active fit mode when they change so window resizes
    // keep the page snapped to the viewport.
    public double ViewportWidth
    {
        get => _session.ViewportWidth;
        set
        {
            var transition = _session.UpdateViewport(value, ViewportHeight);
            if (!transition.WidthChanged)
                return;
            this.RaisePropertyChanged(nameof(ViewportWidth));
            ReapplyFitModeIfNeeded();
        }
    }

    public double ViewportHeight
    {
        get => _session.ViewportHeight;
        set
        {
            var transition = _session.UpdateViewport(ViewportWidth, value);
            if (!transition.HeightChanged)
                return;
            this.RaisePropertyChanged(nameof(ViewportHeight));
            ReapplyFitModeIfNeeded();
        }
    }

    internal void ReapplyFitModeIfNeeded()
    {
        if (_host.PdfCoreDocument == null) return;
        switch (_session.FitMode)
        {
            case ZoomFitMode.FitWidth:
                ZoomFitWidth();
                break;
            case ZoomFitMode.FitPage:
                ZoomFitPage();
                break;
        }
    }

    // ── Zoom preference (#32) ─────────────────────────────────────────────

    internal void LoadZoomPreference()
    {
        try
        {
            if (_settingsStore.LoadZoom() is { } savedZoom)
            {
                // Validate range (25% to 500%). The store hands back whatever
                // was persisted; the viewport owns what is acceptable.
                if (savedZoom >= DocumentViewportSession.MinimumZoom &&
                    savedZoom <= DocumentViewportSession.MaximumZoom)
                {
                    _session.LoadZoomPreference(savedZoom);
                    _logger.LogInformation("Loaded zoom preference: {Zoom:P0}", savedZoom);
                }
            }
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            _logger.LogWarning(ex, "Error loading zoom preference");
        }
    }

    private void SaveZoomPreference()
    {
        try
        {
            _settingsStore.SaveZoom(ZoomLevel);
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            _logger.LogWarning(ex, "Error saving zoom preference");
        }
    }
}
