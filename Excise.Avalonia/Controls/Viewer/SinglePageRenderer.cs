using Avalonia.Automation.Peers;
using Avalonia.Automation;
using Avalonia.Collections;
using Avalonia.Controls.Shapes;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;
using Avalonia.Media;
using Avalonia.Reactive;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia;
using Excise.Avalonia.Imaging;
using Excise.Core.Document;
using Excise.Core.Editing;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Text;
using Excise.Rendering;
using SkiaSharp;
using System.Collections.Generic;
using System.Threading.Tasks;
using System;
using static Excise.Avalonia.Controls.PdfViewerControl;

namespace Excise.Avalonia.Controls;

/// <summary>The single-page render, its bitmap cache and the overlay layers drawn over the page (#1842).</summary>
internal sealed class SinglePageRenderer : IDisposable
{
    private readonly SinglePageView _view;

    internal SinglePageRenderer(SinglePageView view) => _view = view;

    public void Dispose() => _singlePageRenderLifetime.Dispose();

    private int _currentSinglePageRenderDpi = DefaultRenderDpi;

    // LRU bitmap cache so flipping back to a recently-viewed page is instant.
    // Bounded twice (#1614). The raster follows DEVICE pixels (96 x zoom x dpr,
    // #1487), so a count alone does not bound memory: a US Letter page is
    // 816x1056 BGRA = 3.3 MiB at dpr 1 / zoom 1, 1632x2112 = 13.1 MiB at dpr 2 /
    // zoom 1, 52.6 MiB at dpr 2 / zoom 2 and 210 MiB at dpr 2 / zoom 4. Six of
    // those is 20 / 79 / 316 / 1262 MiB. The count (6, Preferences' "cached
    // pages") keeps its meaning; the byte budget is set so the largest preset's
    // count (Fast, 12) of dpr-2 pages at zoom 1 still fits (158 MiB), i.e.
    // nothing changes at 1x, and above that the cache holds what fits: at zoom
    // 2 the page and both neighbours, at zoom 4 the page alone. A custom count
    // above 12 is capped by bytes on a dpr-2 display. Per window, like the
    // count: each window's on-screen page
    // is needed whatever the others hold, and the shared PdfViewerTileBudget
    // trades continuous tiles, which are all re-renderable, not the page shown.
    private const int PageCacheCapacity = 6;
    internal const long DefaultPageCacheByteBudget = 160L * 1024 * 1024;
    // Dip is the Image's LAYOUT size for the entry (logical page dips). It is
    // carried separately because the bitmap itself is stamped 96 DPI —
    // Avalonia's Image mispaints non-96-stamped bitmaps as a magnified
    // top-left pixel crop (#697; DpiStampedBitmapPaintProbeTests).
    private readonly SinglePageRenderLifetime<WriteableBitmap> _singlePageRenderLifetime =
        new(PageCacheCapacity, DefaultPageCacheByteBudget,
            static b => ContinuousTileByteSize(b.PixelSize.Width, b.PixelSize.Height));

    internal SinglePageRenderLifetime<WriteableBitmap> Lifetime => _singlePageRenderLifetime;
    internal int CurrentDpi { get => _currentSinglePageRenderDpi; set => _currentSinglePageRenderDpi = value; }
    internal double DisplayScale => SinglePageDisplayScale;
    internal void ApplyZoomTransform() => UpdateZoomTransform();

    internal void RedrawHiddenTextOverlays() => _view._hiddenText.RedrawHiddenTextOverlays();

    // DPI used for single-page viewer overlay scaling. Most pages use
    // DefaultRenderDpi, but huge page boxes lay out at a lower logical DPI.
    internal double ViewerUnitsPerPoint => _currentSinglePageRenderDpi / PdfPageRect.PdfPointsPerInch;

    internal PdfPageRect ToViewerDips(PdfPageRect rect)
    {
        rect = _view._state.FromDocumentPage(rect);
        if (rect.Space == PdfCoordinateSpace.ViewerDips &&
            Math.Abs(rect.UnitsPerPoint - ViewerUnitsPerPoint) < 0.000001)
        {
            return rect;
        }

        if (_view.Document == null || rect.PageNumber < 1 || rect.PageNumber > _view.Document.PageCount)
            return rect;

        return PdfCoordinateMapper.ToViewerDips(_view._state.ShownPage(_view.Document, rect.PageNumber), rect, _currentSinglePageRenderDpi);
    }

    /// <summary>
    /// A page rectangle in any space as <see cref="_view.OverlayCanvas"/> DIPs, before the zoom
    /// transform (#2477), unclamped: the automation tree reports it as it is.
    /// </summary>
    internal Rect PageRectToOverlay(PdfPage page, PdfPageRect rect)
    {
        var dips = PdfCoordinateMapper.ToViewerDips(page, _view._state.FromDocumentPage(rect), _currentSinglePageRenderDpi);
        return new Rect(dips.X, dips.Y, dips.Width, dips.Height);
    }

    internal PdfPageRect ViewerDipsRect(Rect rect, int pageNumber) =>
        PdfPageRect.ViewerDips(pageNumber, rect.X, rect.Y, rect.Width, rect.Height, _currentSinglePageRenderDpi);

    internal static PdfPageRect ContentRect(PdfRectangle rect, int pageNumber) =>
        SinglePageFormOverlay.ContentRect(rect, pageNumber);

    internal void RedrawFormFieldsLayer() => _view._formFields.RedrawFormFieldsLayer();

    /// <summary>
    /// The single-page layout is in logical-render-DPI dips (a 540pt page is
    /// 900 dips at the default 120), while the continuous view lays out at
    /// 96-dpi dips (PointsToDip: the same page is 720 dips). Without
    /// correction the same _view.ZoomLevel displays 25% larger in single-page —
    /// the mode-entry size jump of #693. This factor makes the DISPLAYED
    /// size pt × 96/72 × zoom in both modes, without touching the internal
    /// 120-dpi coordinate space the overlays and hit-testing use.
    /// </summary>
    private double SinglePageDisplayScale =>
        96.0 / Math.Max(1, _currentSinglePageRenderDpi);

    private void UpdateZoomTransform()
    {
        if (_view._zoomScaleTransform == null) return;
        var scale = _view.ZoomLevel * SinglePageDisplayScale;
        _view._zoomScaleTransform.ScaleX = scale;
        _view._zoomScaleTransform.ScaleY = scale;
    }

    internal void OnLoadingStateChanged()
    {
        // Show the thin top-of-viewer progress bar while a render is in
        // flight. (The full-screen overlay is kept hidden — it was always
        // visually overpowering for sub-second renders and is replaced by
        // the indeterminate ProgressBar.)
        //
        // IsIndeterminate must follow _view.IsLoading too, not just IsVisible (#1462).
        // The theme's indeterminate animation targets the indicator's
        // TranslateTransform, and Avalonia only pauses animations whose target
        // is a Visual (AnimationInstance.Subscribed), so a hidden indeterminate
        // bar kept animating forever: one composition commit per frame, the
        // render loop never slept, and the app idled at 5-12% CPU after the
        // first page load. Clearing :indeterminate removes the style animation.
        if (_view.LoadingProgressBar != null)
        {
            _view.LoadingProgressBar.IsVisible = _view.IsLoading;
            _view.LoadingProgressBar.IsIndeterminate = _view.IsLoading;
        }
        if (_view.LoadingOverlay != null)
            _view.LoadingOverlay.IsVisible = false;
    }

    private static readonly SolidColorBrush ErrorOverlayBrush =
        new(Color.FromArgb(0x80, 0x00, 0x00, 0x00));

    internal void OnErrorStateChanged()
    {
        if (_view.ErrorOverlay != null)
        {
            _view.ErrorOverlay.IsVisible = _view.HasError;
            _view.ErrorOverlay.IsHitTestVisible = _view.HasError;
            // Set Background only while an error is actively shown — the
            // dim wash captures clicks intentionally then. With no error
            // the overlay has no Background and is fully transparent to
            // hit-testing, so in-page link clicks reach the page area.
            _view.ErrorOverlay.Background = _view.HasError ? ErrorOverlayBrush : null;
        }
    }

    internal void OnErrorMessageChanged()
    {
        if (_view.ErrorMessageText != null)
        {
            _view.ErrorMessageText.Text = _view.ErrorMessage;
        }
    }

    private bool _fieldPageAwaitsDrawing;

    /// <summary>
    /// A field on <paramref name="pages"/> (null: any page) has a new value: draw the page again. Its
    /// inputs keep showing the value themselves until it is on screen (#2537).
    /// </summary>
    internal void RedrawFieldPages(IReadOnlySet<int>? pages)
    {
        _view.CancelRender();
        _view.InvalidateCache(pages);
        _fieldPageAwaitsDrawing = true;
        _ = RenderCurrentPageAsync();
    }

    private void OnFieldPageDrawn()
    {
        if (!_fieldPageAwaitsDrawing) return;
        _fieldPageAwaitsDrawing = false;
        if (_view.FormFieldsLayer != null)
            FormFieldInputFactory.PageDrawnAgain(_view.FormFieldsLayer.Children);
    }

    internal async Task RenderCurrentPageAsync()
    {
        if (_view.Document == null || _view.CurrentPage < 1 || _view.CurrentPage > _view.Document.PageCount)
            return;

        var doc = _view.Document;
        var pageNumber = _view.CurrentPage;
        long requestSequence = ++_view.LookAhead.RequestSequence;
        var page = _view._state.ShownPage(doc, pageNumber);
        var spec = PrepareSinglePageRender(page, pageNumber);
        if (!await _view.JoinOrCancelSinglePageLookAheadAsync(doc, pageNumber, spec.DeviceDpi, requestSequence))
            return;
        if (_view.ViewMode == PdfViewMode.Continuous)
            return;

        if (TryShowCachedSinglePage(page, pageNumber, spec.DeviceDpi))
            return;

        await RenderAndPublishSinglePageAsync(doc, page, pageNumber, spec);
    }

    private SinglePageRenderSpec PrepareSinglePageRender(PdfPage page, int pageNumber)
    {
        // Logical DPI drives layout and coordinate mapping (unchanged); the
        // raster is produced at the on-screen magnification (device-pixel-ratio ×
        // zoom) so text is crisp on HiDPI (#682) AND when zoomed in (#683),
        // bounded by the single-page memory budget. The plan is shared with
        // render-ahead (#1564), so both produce the same bitmap under one key.
        var spec = _view.ComputeSinglePageRenderSpec(page);
        if (spec.LogicalDpi != _currentSinglePageRenderDpi)
        {
            // The display-scale correction depends on the logical DPI, which
            // can differ per page (huge pages clamp down) — keep the
            // _view.ZoomHost transform in sync so the on-screen size stays
            // pt × 96/72 × zoom regardless.
            _currentSinglePageRenderDpi = spec.LogicalDpi;
            UpdateZoomTransform();
        }
        Trace($"SinglePageRender page={pageNumber} logicalDpi={spec.LogicalDpi} deviceDpi={spec.DeviceDpi} " +
              $"bitmapDpi={spec.BitmapDpi:F0} zoom={_view.ZoomLevel:F3} dpr={_view.EffectiveRenderScaling:F2} maxScale={spec.MaxScale:F2}");
        return spec;
    }

    private bool TryShowCachedSinglePage(PdfPage page, int pageNumber, int renderDpi)
    {
        // Cache hit short-circuits the renderer entirely — this is the
        // common case for backwards-paging, undoing redactions, and
        // toggling overlays. Set Image.Source immediately so the user
        // doesn't even see a loading flicker. The cache is keyed by the
        // DEVICE render DPI so a monitor change (dpr) re-renders.
        var rotation = page.Rotation;
        if (!_singlePageRenderLifetime.TryGet(pageNumber, renderDpi, out var cached, out var cachedDip, rotation))
            return false;

        // A cache hit is still a newer display request. Supersede an older
        // in-flight render so it cannot later overwrite this cached page.
        _singlePageRenderLifetime.CancelRender();
        _view.IsLoading = false;
        Trace($"SinglePageRender page={pageNumber} CACHE-HIT dpi={renderDpi}");
        if (_view.PdfImage != null)
        {
            var cachedBitmap = cached!;
            _view.PdfImage.Width = cachedDip.Width;
            _view.PdfImage.Height = cachedDip.Height;
            _view.PdfImage.Source = cachedBitmap;
            _view.InversionLayer.PhotoAreas = _view._viewer.Photos.On(page, renderDpi);
            OnFieldPageDrawn();
            _view._singlePagePublishCount++;
            _view.ReleaseSinglePagePlaceholder();
            _singlePageRenderLifetime.EnforceBounds(b => ReferenceEquals(b, cachedBitmap));
            Trace($"ImageSet(cache) page={pageNumber} imgWidth={_view.PdfImage.Width:F0} srcDip={cachedDip.Width:F0} srcPx={cachedBitmap.PixelSize.Width} zoom={_view.ZoomLevel:F3}");
            if (_view._pendingSingleFraction >= 0)
            {
                // Mode switch waiting to restore the reading position (#693).
                Dispatcher.UIThread.Post(_view.ApplyPendingSingleFraction, DispatcherPriority.Loaded);
            }
        }
        _view.HasError = false;
        _view.ErrorMessage = null;
        _view.ScheduleSinglePageLookAhead();
        return true;
    }

    private async Task RenderAndPublishSinglePageAsync(
        PdfDocument doc, PdfPage page, int pageNumber, SinglePageRenderSpec spec)
    {
        // Cancel any prior in-flight render. If the user is paging through
        // quickly we'd rather skip the now-stale page than make them wait.
        using var renderLease = _singlePageRenderLifetime.BeginRender();
        var token = renderLease.Token;
        // #2384: the render keeps the document reachable until this method returns.
        using var documentWork = _view._viewer.BeginDocumentWork(doc);

        try
        {
            _view.IsLoading = true;
            _view.HasError = false;
            _view.ErrorMessage = null;

            // Size the page and show the continuous composite for it while the
            // sharp render runs, if nothing real is on screen yet.
            _view.ShowSinglePagePlaceholder(pageNumber, spec.WidthPt, spec.HeightPt, spec.LogicalDpi);
            if (_view._singlePagePlaceholder != null)
                _view.InversionLayer.PhotoAreas = _view._viewer.Photos.On(page, spec.DeviceDpi);

            long renderStart = ViewerMetrics.SinglePageRenderStart();
            var options = _view.SinglePageRenderOptions(spec.DeviceDpi);
            var skBitmap = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                return _view._renderer.RenderPage(page, options, token);
            }, token);

            try
            {
                PublishRenderedSinglePage(page, pageNumber, spec, renderLease, renderStart, options, skBitmap);
            }
            finally
            {
                skBitmap?.Dispose();
            }
        }
        catch (OperationCanceledException)
        {
            // Expected when paging quickly — drop the stale render silently.
        }
#pragma warning disable CA1031 // UI boundary: the render failure is shown on the page, not thrown into the dispatcher
        catch (Exception ex)
        {
            // An obsolete generation must not replace the current page with a
            // stale error any more than it may replace it with a stale bitmap.
            if (renderLease.IsCurrent)
            {
                _view.HasError = true;
                _view.ErrorMessage = $"Failed to render page: {ex.Message}";
            }
        }
#pragma warning restore CA1031
        finally
        {
            // Only the most-recent render should clear _view.IsLoading; older
            // races would otherwise flicker the overlay back on.
            if (renderLease.IsCurrent)
            {
                _view.IsLoading = false;
                _view.ScheduleSinglePageLookAhead();
            }
            _view._singlePageRendersSettled++;
        }
    }

    private void PublishRenderedSinglePage(
        PdfPage page, int pageNumber, SinglePageRenderSpec spec,
        SinglePageRenderLifetime<WriteableBitmap>.RenderLease renderLease,
        long renderStart, Excise.Rendering.RenderOptions options, SKBitmap? skBitmap)
    {
        // The user may have paged again while we were rendering —
        // honour the cancellation rather than overwriting the
        // freshly-rendered new page with the stale one. Nor may it land
        // once the single-page view is hidden (#2266).
        if (!renderLease.IsCurrent || _view.ViewMode == PdfViewMode.Continuous) return;

        // Stamp 96 (dip Size == PixelSize) and carry the layout size
        // separately: Avalonia's Image paints a non-96-stamped bitmap
        // as a top-left pixel crop magnified by stamp/96 (#697;
        // DpiStampedBitmapPaintProbeTests). The layout size comes from
        // the page geometry, never from the raster (#1489): the renderer
        // ceils the pixel count and the device DPI is an integer, so
        // px × 96 / bitmapDpi missed pt × logicalDpi / 72 — the space
        // the overlay and every input rect map into — by up to ~0.4%.
        // Stretch="Fill" absorbs the sub-pixel raster difference.
#pragma warning disable CA2000 // #2363: owned by the page cache once _view.AddToCache takes it
        var bitmap = SkiaInterop.ToAvaloniaBitmap(skBitmap);
#pragma warning restore CA2000
        if (bitmap == null)
            return;

        var dip = spec.LayoutSize;
        Trace($"SinglePageRender page={pageNumber} RENDERED px={bitmap.PixelSize.Width}x{bitmap.PixelSize.Height} dip={dip.Width:F0}x{dip.Height:F0}");
        _view.AddToCache(pageNumber, spec.DeviceDpi, bitmap, dip, page.Rotation);
        _view._viewer.Photos.Record(page, spec.DeviceDpi, options.PhotoSink!, wholePage: true);
        ViewerMetrics.RecordSinglePageRender(renderStart, spec.DeviceDpi);
        Trace($"ContVis={_view._viewer.ContinuousPart.ContinuousScrollViewer?.IsVisible} SingleVis={_view.PdfScrollViewer?.IsVisible}");
        Trace($"ImageSet page={pageNumber} imgWidth={_view.PdfImage?.Width:F0} srcDip={dip.Width:F0}x{dip.Height:F0} srcPx={bitmap.PixelSize.Width} zoom={_view.ZoomLevel:F3}");
        if (_view.PdfImage != null)
        {
            _view.PdfImage.Width = dip.Width;
            _view.PdfImage.Height = dip.Height;
            _view.PdfImage.Source = bitmap;
            _view.InversionLayer.PhotoAreas = _view._viewer.Photos.On(page, spec.DeviceDpi);
            OnFieldPageDrawn();
            _view._singlePagePublishCount++;
            _view.ReleaseSinglePagePlaceholder();
            // The insert spared the page that was on screen until
            // now; it is not any more (#1614).
            _singlePageRenderLifetime.EnforceBounds(b => ReferenceEquals(b, bitmap));
        }
        // A mode switch may be waiting to restore the carried
        // reading position (#693); the ScrollViewer only gets a
        // real extent after THIS render lands, so re-arm the
        // bounded retry from here (Loaded runs post-layout).
        if (_view._pendingSingleFraction >= 0)
            Dispatcher.UIThread.Post(_view.ApplyPendingSingleFraction, DispatcherPriority.Loaded);
    }

    internal void ClearDisplay()
    {
        _currentSinglePageRenderDpi = DefaultRenderDpi;
        // The _view.ZoomHost scale depends on the logical DPI, and RenderCurrentPageAsync
        // refreshes it only when a page's logical DPI differs from this field.
        // Resetting the field without the transform would leave a clamped page's
        // scale in place for the next 120-DPI page (#1473).
        UpdateZoomTransform();
        if (_view.PdfImage != null)
        {
            _view.PdfImage.Source = null;
            _view.PdfImage.Width = double.NaN;
            _view.PdfImage.Height = double.NaN;
        }
        _view.ReleaseSinglePagePlaceholder();
        // Nothing is on screen now: a bitmap an invalidation spared while it was shown goes (#2289).
        _singlePageRenderLifetime.EnforceBounds(keep: null);
    }

    /// <summary>
    /// Add one search highlight. Use <see cref="SetSearchHighlights"/> for a page's matches:
    /// each call here republishes the layer.
    /// </summary>
    internal void AddSearchHighlight(PdfPageRect area, bool isCurrent = false) =>
        _view._searchHighlights.AddSearchHighlight(area, isCurrent);

    internal void SetSearchHighlights(IReadOnlyList<PdfPageRect> areas, IReadOnlyList<PdfPageRect> current) =>
        _view._searchHighlights.SetSearchHighlights(areas, current);

    internal void RevealArea(PdfPageRect area, double coveredTop = 0) =>
        _view._searchHighlights.RevealArea(area, coveredTop);

    internal void ClearSearchHighlights() => _view._searchHighlights.ClearSearchHighlights();

    internal void AddPendingRedaction(PdfPageRect area) => _view._redactionMarks.AddPendingRedaction(area);

    internal void ClearPendingRedactions() => _view._redactionMarks.ClearPendingRedactions();

    internal void AddAppliedRedaction(PdfPageRect area) => _view._redactionMarks.AddAppliedRedaction(area);

    internal void ClearAppliedRedactions() => _view._redactionMarks.ClearAppliedRedactions();

}
