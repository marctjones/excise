using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using global::Avalonia;
using global::Avalonia.Media.Imaging;
using global::Avalonia.Threading;
using Excise.Rendering;
using static Excise.Avalonia.Controls.PdfViewerControl;

namespace Excise.Avalonia.Controls;

/// <summary>Render-ahead for the single-page view (#1564).</summary>
internal sealed class SinglePageLookAheadPass
{
    private readonly SinglePageView _view;

    internal SinglePageLookAheadPass(SinglePageView view) => _view = view;

    // ---- Single-page view -------------------------------------------------

    internal SinglePageRenderSpec ComputeSinglePageRenderSpec(Excise.Core.Document.PdfPage page)
    {
        var logicalDpi = EffectiveSinglePageRenderDpi(page);
        var widthPt = page.VisualWidth;
        var heightPt = page.VisualHeight;
        double scale = _view.ZoomLevel * _view.EffectiveRenderScaling;
        double maxScale = MaxSinglePageRenderScale(widthPt, heightPt, logicalDpi);
        var (renderDpi, bitmapDpi) = SinglePageRenderPlan(logicalDpi, scale, maxScale);
        return new SinglePageRenderSpec(logicalDpi, renderDpi, bitmapDpi, maxScale, widthPt, heightPt,
            SinglePageLayoutSize(widthPt, heightPt, logicalDpi));
    }

    /// <summary>
    /// The render options for a single page. One place, so a look-ahead
    /// render cannot drift from the visible one. Reads styled properties, so
    /// UI thread only. MaxSinglePagePreviewPixels is a DEVICE-pixel (memory)
    /// ceiling, so it is NOT scaled by the device-pixel-ratio: a normal page at
    /// device resolution stays far under it (crisp), while a very large page is
    /// still capped at the same memory bound (it simply doesn't gain the HiDPI
    /// sharpening).
    /// </summary>
    internal Excise.Rendering.RenderOptions SinglePageRenderOptions(int deviceDpi) => new()
    {
        Dpi = deviceDpi,
        MaxPixelCount = MaxSinglePagePreviewPixels,
        RenderAnnotations = _view.ShowAnnotations,
        // #2505: note icons and NoZoom appearances keep their 100 % size on screen.
        AnnotationMagnification = _view.ZoomLevel,
        ShowCommentAnnotations = _view.ShowCommentAnnotations,
        ShowFieldAndLinkAnnotations = _view.ShowFieldAndLinkAnnotations,
        RevealHiddenAnnotations = _view.RevealHiddenAnnotations,
        HighlightFormFields = _view.HighlightFormFields,
        ShowExtendedOptionalContent = _view.ShowExtendedOptionalContent,
        PhotoSink = new List<Excise.Rendering.DrawnPicture>(), // #2615
    };

    /// <summary>The options the visible single-page render uses, for App tests (#2088).</summary>
    internal Excise.Rendering.RenderOptions SinglePageRenderOptionsForTests(int deviceDpi) =>
        SinglePageRenderOptions(deviceDpi);

    private sealed class SinglePageLookAhead
    {
        internal SinglePageLookAhead(Excise.Core.Document.PdfDocument document, int page, int dpi)
        {
            Document = document;
            Page = page;
            Dpi = dpi;
        }

        internal Excise.Core.Document.PdfDocument Document { get; }
        internal int Page { get; }
        internal int Dpi { get; }
        internal CancellationTokenSource Source { get; } = new();
        internal Task Task { get; set; } = Task.CompletedTask;
    }

    private readonly record struct SinglePageLookAheadAnchor(
        Excise.Core.Document.PdfDocument? Document, int Page, double Zoom, double RenderScaling, long Generation);

    private SinglePageLookAhead? _singlePageLookAhead;
    private bool _singlePageLookAheadScheduled;
    private SinglePageLookAheadAnchor _singlePageLookAheadAnchor;
    private bool _singlePageLookAheadDone;
    private readonly HashSet<(int Page, int Dpi)> _singlePageLookAheadAttempted = new();
    // Bumped by anything that makes an in-flight look-ahead result stale
    // (document, content or annotation-setting change).
    private long _singlePageLookAheadGeneration;
    // Bumped by every RenderCurrentPageAsync call, so a call that waited on a
    // look-ahead render can tell whether a newer request superseded it.
    private long _singlePageRequestSequence;
    internal long RequestSequence { get => _singlePageRequestSequence; set => _singlePageRequestSequence = value; }

    internal int SinglePageLookAheadStartCount { get; private set; }
    internal int SinglePageLookAheadCompletedCount { get; private set; }
    internal int SinglePageLookAheadCancellationCount { get; private set; }
    internal int SinglePageLookAheadJoinCount { get; private set; }

    /// <summary>
    /// Called on the render thread with the page number just before a
    /// single-page look-ahead render starts (tests only), so a test can hold
    /// it in flight.
    /// </summary>
    internal Action<int>? SinglePageLookAheadStartingForTests { get; set; }

    /// <summary>True while a single-page look-ahead render is running (tests).</summary>
    internal bool SinglePageLookAheadInFlight => _singlePageLookAhead != null;

    /// <summary>Whether (page, device DPI) is in the single-page cache, without touching LRU order (tests).</summary>
    internal bool SinglePageCacheContainsForTests(int page) =>
        _view.Document is { } doc && page >= 1 && page <= doc.PageCount
        && _view.Renderer.Lifetime.Contains(page, ComputeSinglePageRenderSpec(_view._state.ShownPage(doc, page)).DeviceDpi,
            _view._state.ShownPage(doc, page).Rotation);

    internal void ScheduleSinglePageLookAhead()
    {
        if (!_view._renderAheadEnabled || _singlePageLookAheadScheduled)
            return;
        _singlePageLookAheadScheduled = true;
        Dispatcher.UIThread.Post(() =>
        {
            _singlePageLookAheadScheduled = false;
#pragma warning disable CA1031 // UI boundary: a Dispatcher.Post callback must not throw, cancellation included
            try { RunSinglePageLookAheadStep(); } catch { /* look-ahead is an optimisation; a Dispatcher.Post callback must not throw */ }
#pragma warning restore CA1031
        }, DispatcherPriority.Background);
    }

    private void RunSinglePageLookAheadStep()
    {
        if (!_view._renderAheadEnabled || _view.ViewMode != PdfViewMode.SinglePage || !IsAttachedToVisualTree())
            return;
        var doc = _view.Document;
        if (doc == null || _view.IsLoading || _singlePageLookAhead != null)
            return;
        if (_view.CurrentPage < 1 || _view.CurrentPage > doc.PageCount)
            return;

        var anchor = new SinglePageLookAheadAnchor(doc, _view.CurrentPage, _view.ZoomLevel, _view.EffectiveRenderScaling,
            _singlePageLookAheadGeneration);
        if (!anchor.Equals(_singlePageLookAheadAnchor))
        {
            _singlePageLookAheadAnchor = anchor;
            _singlePageLookAheadAttempted.Clear();
            _singlePageLookAheadDone = false;
        }
        if (_singlePageLookAheadDone)
            return;

        foreach (int target in new[] { _view.CurrentPage + 1, _view.CurrentPage - 1 })
        {
            if (target < 1 || target > doc.PageCount)
                continue;
            var page = _view._state.ShownPage(doc, target);
            var spec = ComputeSinglePageRenderSpec(page);
            if (!_singlePageLookAheadAttempted.Add((target, spec.DeviceDpi)))
                continue;
            if (_view.Renderer.Lifetime.Contains(target, spec.DeviceDpi, page.Rotation))
                continue;
            // #1614: at high zoom one page can be most of the byte budget. The next
            // page may displace the previous one; the previous page may not displace
            // the next, and neither may displace the page on screen.
            if (!LookAheadFits(spec, target))
                continue;

            StartSinglePageLookAhead(doc, page, target, spec);
            return;
        }

        _singlePageLookAheadDone = true;
    }

    private bool LookAheadFits(SinglePageRenderSpec spec, int target)
    {
        long bytes = ContinuousTileByteSize(
            (int)Math.Ceiling(spec.WidthPt * spec.DeviceDpi / 72.0),
            (int)Math.Ceiling(spec.HeightPt * spec.DeviceDpi / 72.0));
        var shown = _view.PdfImage?.Source as WriteableBitmap;
        // Targets are tried next page first, so only the previous page protects
        // the next one.
        int next = _view.CurrentPage + 1;
        bool protectNext = target != next;
        return _view.Renderer.Lifetime.FitsAlongside(bytes, (pageNumber, dpi, bitmap) =>
            ReferenceEquals(bitmap, shown)
            || (protectNext && pageNumber == next && dpi == spec.DeviceDpi));
    }

    private void StartSinglePageLookAhead(
        Excise.Core.Document.PdfDocument doc, Excise.Core.Document.PdfPage page, int pageNumber, SinglePageRenderSpec spec)
    {
        var lookAhead = new SinglePageLookAhead(doc, pageNumber, spec.DeviceDpi);
        _singlePageLookAhead = lookAhead;
        var rotation = page.Rotation;
        long generation = _singlePageLookAheadGeneration;
        var options = SinglePageRenderOptions(spec.DeviceDpi);
        var token = lookAhead.Source.Token;
        var starting = SinglePageLookAheadStartingForTests;
        SinglePageLookAheadStartCount++;
        Trace($"SinglePageLookAhead start page={pageNumber} dpi={spec.DeviceDpi}");
        lookAhead.Task = RunAsync();

        async Task RunAsync()
        {
            // #2384: tracked while it keeps the document reachable.
            using var documentWork = _view._viewer.BeginDocumentWork(doc);
            bool landed = false;
            try
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                // Its own renderer: SkiaRenderer carries per-render state and
                // the visible render may start on _view._renderer while this runs.
                var skBitmap = await Task.Run(() =>
                {
                    starting?.Invoke(pageNumber);
                    return new SkiaRenderer().RenderPage(page, options, token);
                }, token);
                try
                {
                    if (token.IsCancellationRequested || generation != _singlePageLookAheadGeneration
                        || !ReferenceEquals(_view.Document, doc))
                        return;
                    var bitmap = Imaging.SkiaInterop.ToAvaloniaBitmap(skBitmap);
                    if (bitmap == null)
                        return;
                    _view.AddToCache(pageNumber, spec.DeviceDpi, bitmap, spec.LayoutSize, rotation);
                    _view._viewer.Photos.Record(page, spec.DeviceDpi, options.PhotoSink!, wholePage: true);
                    ViewerMetrics.RecordLookAheadRender(watch.Elapsed, spec.DeviceDpi, ViewerMetrics.LookAheadSinglePage);
                    SinglePageLookAheadCompletedCount++;
                    landed = true;
                    Trace($"SinglePageLookAhead cached page={pageNumber} dpi={spec.DeviceDpi} ms={watch.ElapsedMilliseconds}");
                }
                finally
                {
                    skBitmap?.Dispose();
                }
            }
            catch (OperationCanceledException)
            {
                SinglePageLookAheadCancellationCount++;
            }
#pragma warning disable CA1031 // UI boundary: a fire-and-forget look-ahead must not end the process
            catch
            {
                // A page that fails to render here fails visibly when navigated to.
            }
#pragma warning restore CA1031
            finally
            {
                if (ReferenceEquals(_singlePageLookAhead, lookAhead))
                    _singlePageLookAhead = null;
                lookAhead.Source.Dispose();
                if (landed || !token.IsCancellationRequested)
                    ScheduleSinglePageLookAhead();
            }
        }
    }

    /// <summary>
    /// A visible single-page request for (<paramref name="pageNumber"/>,
    /// <paramref name="deviceDpi"/>) is about to start. If look-ahead is
    /// rendering exactly that page, wait for it instead of rendering it twice;
    /// otherwise cancel it so the visible render gets the CPU. Returns false
    /// when a newer request superseded this one while it waited.
    /// </summary>
    internal async Task<bool> JoinOrCancelSinglePageLookAheadAsync(
        Excise.Core.Document.PdfDocument doc, int pageNumber, int deviceDpi, long requestSequence)
    {
        if (_singlePageLookAhead is not { } lookAhead)
            return true;
        if (lookAhead.Page != pageNumber || lookAhead.Dpi != deviceDpi || !ReferenceEquals(lookAhead.Document, doc))
        {
            CancelSinglePageLookAhead();
            return true;
        }

        SinglePageLookAheadJoinCount++;
        _view.IsLoading = true;
#pragma warning disable CA1031 // the look-ahead's own failure or cancel is not the caller's
        try { await lookAhead.Task; } catch { /* the look-ahead's own failure or cancel is not the caller's; it renders for itself next */ }
#pragma warning restore CA1031
        return requestSequence == _singlePageRequestSequence && ReferenceEquals(_view.Document, doc);
    }

    internal void CancelSinglePageLookAhead()
    {
        if (_singlePageLookAhead is { } lookAhead)
        {
            try { lookAhead.Source.Cancel(); } catch (ObjectDisposedException) { /* already disposed */ }
            Trace($"SinglePageLookAhead cancel page={lookAhead.Page}");
        }
    }

    /// <summary>
    /// Cached single-page results may be stale (document change, content or
    /// annotation-setting change): cancel and start over.
    /// </summary>
    /// <remarks>
    /// The plan is forgotten too, not only superseded by the generation bump:
    /// its anchor holds the document, and <see cref="TrimCaches"/> writes one
    /// in either view. Left in place across a close, it kept the closed
    /// document and everything it had decoded alive: Altona's footprint after
    /// Close _view.Document stayed at 705 MB instead of ~326 MB whenever an idle
    /// trim had run first (#1543 bench, develop beed1e8b).
    /// </remarks>
    internal void InvalidateSinglePageLookAhead()
    {
        _singlePageLookAheadGeneration++;
        CancelSinglePageLookAhead();
        _singlePageLookAheadAnchor = default;
        _singlePageLookAheadDone = false;
        _singlePageLookAheadAttempted.Clear();
    }

    internal void SuppressSinglePageLookAheadAfterTrim()
    {
        CancelSinglePageLookAhead();
        if (_view.Document is { } doc)
        {
            _singlePageLookAheadAnchor = new SinglePageLookAheadAnchor(doc, _view.CurrentPage, _view.ZoomLevel,
                _view.EffectiveRenderScaling, _singlePageLookAheadGeneration);
            _singlePageLookAheadDone = true;
        }
    }

    private bool IsAttachedToVisualTree() => global::Avalonia.Controls.TopLevel.GetTopLevel(_view) != null;
}
