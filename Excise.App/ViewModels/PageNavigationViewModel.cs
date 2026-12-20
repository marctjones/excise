using System;
using System.Reactive;
using System.Threading.Tasks;
using Excise.App.Services.Host;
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
    }

    public ReactiveCommand<Unit, Unit> ZoomInCommand { get; }
    public ReactiveCommand<Unit, Unit> ZoomOutCommand { get; }
    public ReactiveCommand<Unit, Unit> ZoomActualSizeCommand { get; }
    public ReactiveCommand<Unit, Unit> ZoomFitWidthCommand { get; }
    public ReactiveCommand<Unit, Unit> ZoomFitPageCommand { get; }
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
    internal void FollowInternalLink(int pageNumber)
    {
        var idx = pageNumber - 1;
        if (idx < 0 || idx >= TotalPages) return;
        CurrentPageIndex = idx;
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
        if (TryGetMaxPageDimensionsInViewerDips(out var pageW, out _) &&
            ViewportWidth > 0)
        {
            // Tiny gutter so the page edge does not touch the scrollbar or
            // central-pane border.
            const double margin = 8;
            var target = Math.Max(1.0, ViewportWidth - margin);
            zoom = Math.Clamp(
                target / pageW,
                DocumentViewportSession.MinimumZoom,
                DocumentViewportSession.MaximumZoom);
            _logger.LogDebug("Fit width: viewport={Viewport}, page={Page}, zoom={Zoom:P0}",
                ViewportWidth, pageW, zoom);
        }
        else
        {
            zoom = 1.0;
        }

        ApplyZoomTransition(_session.SetAutomaticFitZoom(ZoomFitMode.FitWidth, zoom));
    }

    internal void ZoomFitPage()
    {
        _logger.LogInformation("Setting zoom to fit page");
        double zoom;
        if (TryGetMaxPageDimensionsInViewerDips(out var pageW, out var pageH) &&
            ViewportWidth > 0 && ViewportHeight > 0)
        {
            const double marginH = 8;
            const double marginV = 8;
            var targetW = Math.Max(1.0, ViewportWidth - marginH);
            var targetH = Math.Max(1.0, ViewportHeight - marginV);
            // Whichever dimension is the binding constraint wins.
            zoom = Math.Clamp(
                Math.Min(targetW / pageW, targetH / pageH),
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
    /// both view modes show a page at pt × 96/72 × zoom on screen — the
    /// continuous slots lay out at 96-dpi dips, and the single-page
    /// ZoomHost applies a 96/renderDpi correction to its 120-dpi layout.
    /// Fit-width/fit-page therefore compute zoom against 96-dpi dips;
    /// using the 120-dpi internal size here made continuous fit-width
    /// silently underfill the viewport by 20%. Reads page size from the
    /// parsed PdfCoreDocument so fit calculations share the live document's
    /// rotation-aware page geometry rather than a stale rendered bitmap.
    /// </summary>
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
            var page = doc.GetPage(pageNumber);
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
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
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
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            _logger.LogWarning(ex, "Error saving zoom preference");
        }
    }
}
