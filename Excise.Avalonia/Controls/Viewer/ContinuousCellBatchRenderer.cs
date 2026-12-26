using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Excise.Rendering;
using SkiaSharp;
using static Excise.Avalonia.Controls.PdfViewerControl;

namespace Excise.Avalonia.Controls;

/// <summary>
/// One continuous render batch (#855, #2855): claim cells, wait on the
/// schedule's gate, drop stale cells, render the band, slice it into the
/// tile store, and tell look-ahead the batch finished. Schedule, cancel,
/// look-ahead and the tile store each keep their own state; this type only
/// runs the batch against them.
/// </summary>
internal sealed class ContinuousCellBatchRenderer
{
    private readonly ContinuousPageView _view;
    private readonly ContinuousTileStore _tiles;
    private readonly ContinuousRenderSchedule _schedule;
    private readonly ContinuousLookAheadScheduler _lookAhead;

    internal ContinuousCellBatchRenderer(
        ContinuousPageView view, ContinuousTileStore tiles,
        ContinuousRenderSchedule schedule, ContinuousLookAheadScheduler lookAhead)
    {
        _view = view;
        _tiles = tiles;
        _schedule = schedule;
        _lookAhead = lookAhead;
    }

    /// <summary>
    /// Renders every missing grid cell of one page in a SINGLE render pass and
    /// slices the result into the per-cell cache (#855).
    ///
    /// WHY THIS IS NOT A LOOP OVER CELLS
    /// ---------------------------------
    /// <see cref="RenderOptions.ClipRect"/> makes a render's OUTPUT smaller; it
    /// does not make the render cheaper. <c>RenderPage</c> maps the clip to device
    /// bounds, allocates that bitmap and then executes the entire content stream
    /// against it. So a cell costs what the whole page costs. Under the #848 grid
    /// the first paint of a page needs its whole visible band — 20 cells for a
    /// 1280x900 window at 100% — which meant twenty full renders of the same page
    /// to produce one page.
    ///
    /// Batching does not weaken the #848 guarantee: cells are still keyed, cached
    /// and composited exactly as before, so a cached cell is still always correct
    /// for its grid position. The slice offsets are the SAME cumulative-extent
    /// arithmetic <see cref="ComputeMosaic"/> uses to lay the cells back out, so
    /// the composite is a contiguous crop of one render rather than a mosaic of
    /// independently-clipped ones — if anything less seam-prone.
    /// </summary>
    /// <param name="lookAhead">
    /// Non-null for a render-ahead batch (#1564): its cells are not in the
    /// current bands by design, so they are not dropped as stale; it is
    /// cancelled through its own token instead, which the render observes
    /// between operators. It keeps its own counters and histogram, and its
    /// tiles are marked so trims and budget cuts drop them first.
    /// </param>
    /// <param name="renderRestAfter">
    /// True for a viewport-first batch (#2359): when it lands, a new pass
    /// schedules the page's overscan cells it left out.
    /// </param>
    internal async Task RenderAsync(
        PdfPageSlot slot, List<(GridCell Cell, ContinuousTileKey Key)> batch,
        ContinuousLookAheadScheduler.Batch? lookAhead = null, bool renderRestAfter = false)
    {
        if (_view.Detached || batch.Count == 0)
        {
            _lookAhead.OnBandRenderFinished(lookAhead, current: false, batch);
            return;
        }
        // Fire-and-forget (`_ = RenderAsync(...)`). An unobserved
        // exception here — e.g. the document being disposed mid-render during
        // teardown — must never surface: it would destabilise the whole
        // dispatcher (observed as cross-test dispatcher-pump timeouts / null
        // ItemsSource). Everything below the in-flight bookkeeping is guarded.
        var doc = _view.Document;
        double zoom = _view.ZoomLevel;
        if (doc == null || slot.PageNumber < 1 || slot.PageNumber > doc.PageCount || zoom <= 0)
        {
            _lookAhead.OnBandRenderFinished(lookAhead, current: false, batch);
            return;
        }

        int pageNumber = slot.PageNumber;
        int dpi = batch[0].Key.Dpi;
        double exactDpi = _view.ContinuousExactDpi;
        double pxPerDip = exactDpi / (96.0 * zoom);

        var claimed = new List<(GridCell Cell, ContinuousTileKey Key)>(batch.Count);
        Excise.Core.Document.PdfPage page;
        SKRect clip;
        double bandXDip, bandYDip;
        try
        {
            _schedule.Claim(batch, lookAhead != null, _tiles, claimed);
            if (claimed.Count == 0)
            {
                if (lookAhead == null)
                    _view.RecomposeSlot(slot);
                // Nothing left to claim: a render-ahead step moves on to its
                // next target.
                _lookAhead.OnBandRenderFinished(lookAhead, current: lookAhead != null && !_view.Detached, claimed);
                return;
            }

            // Bounding box of the claimed cells, in page-local DIPs. The cells of
            // one pass form a rectangular block, so this is normally exactly their
            // union; when earlier cells are already cached it can cover a little
            // more, which costs nothing — it is one render either way.
            bandXDip = double.MaxValue; bandYDip = double.MaxValue;
            double bandRight = 0, bandBottom = 0;
            foreach (var (cell, _) in claimed)
            {
                bandXDip = Math.Min(bandXDip, cell.XDip);
                bandYDip = Math.Min(bandYDip, cell.YDip);
                bandRight = Math.Max(bandRight, cell.XDip + cell.WidthDip);
                bandBottom = Math.Max(bandBottom, cell.YDip + cell.HeightDip);
            }

            bandXDip = PagePixelAt(bandXDip, pxPerDip) / pxPerDip;
            bandYDip = PagePixelAt(bandYDip, pxPerDip) / pxPerDip;

            page = _view.ShownPage(doc, pageNumber);
            // The band is mapped to a content-space clip by the same
            // (rotation-aware) helper a single cell uses — a batch of one is
            // byte-for-byte the render the per-cell path used to issue.
            var bandCell = new GridCell(
                claimed[0].Cell.Col, claimed[0].Cell.Row,
                bandXDip, bandYDip, bandRight - bandXDip, bandBottom - bandYDip);
            clip = CellToRequest(bandCell, zoom, page).ClipRect;
        }
#pragma warning disable CA1031 // UI boundary: the claimed cells must be released whatever the failure
        catch
        {
            _schedule.ReleaseClaims(claimed);
            _lookAhead.OnBandRenderFinished(lookAhead, current: false, claimed);
            return;
        }
#pragma warning restore CA1031

        var documentToken = _schedule.DocumentToken;
        var token = lookAhead?.Token ?? documentToken;
        // #1492: every image and mask stream this band's render reads. Filled
        // by the renderer when RenderPage returns (or throws), on the render
        // thread, before the awaited task completes; read only after that.
        var imageSamples = new List<Excise.Core.Primitives.PdfStream>();
        var photos = new List<DrawnPicture>(); // #2615, filled the same way

        // Capture the gate: ContinuousRenderConcurrency may replace the field
        // while this render waits or runs, and the slot must be released on the
        // semaphore it was taken from.
        var renderGate = _schedule.Gate;
        // #2384: until this method returns, its pending continuation keeps the document
        // reachable; a host reclaiming a replaced document's memory waits for it.
        var documentWork = _view.Viewer.BeginDocumentWork(doc);
        try
        {
            await renderGate.WaitAsync(token);
            try
            {
                // Scrolled past while this batch waited for the gate — drop the
                // cells that are no longer required. A batch whose cells are ALL
                // stale is dropped without rendering (the cheap skip that keeps
                // rapid scrolling from rendering every intermediate viewport).
                if (token.IsCancellationRequested)
                {
                    if (lookAhead != null) _lookAhead.CancellationCount++;
                    else _schedule.CancellationCount += claimed.Count;
                    return;
                }
                if (lookAhead == null)
                {
                    // A visible batch's cells are stale once no band needs them.
                    // (A render-ahead batch is exempt: its cells are never in
                    // the bands; OnRequiredKeysChanged cancels it.)
                    // A dropped cell's claim ends here: the finally below ends only
                    // the claims still in the list, and a claim left behind makes
                    // every later pass coalesce onto a render that never comes.
                    _schedule.DropStale(claimed);
                    if (claimed.Count == 0) return;
                    _schedule.StartCount++;
                }
                else
                {
                    _lookAhead.StartCount++;
                }
                var renderWatch = System.Diagnostics.Stopwatch.StartNew();
                // Read the styled property HERE, on the UI thread. Avalonia
                // properties are not thread-affine-safe to read from the render
                // task, and capturing it also pins the value for this pass.
                var showAnnotations = _view.ShowAnnotations;
                var magnification = _view.ZoomLevel;
                var showComments = _view.ShowCommentAnnotations;
                var showFields = _view.ShowFieldAndLinkAnnotations;
                var revealHidden = _view.RevealHiddenAnnotations;
                var highlightFields = _view.HighlightFormFields;
                var extendedOptionalContent = _view.ShowExtendedOptionalContent;
                var renderStarting = _view.ContinuousBandRenderStartingForTests;
                var skBitmap = await Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    renderStarting?.Invoke(pageNumber);
                    // A fresh renderer per pass: SkiaRenderer carries per-render
                    // instance state and is not reentrant, and several pages'
                    // bands may render concurrently.
                    var renderer = new SkiaRenderer();
                    // Render-ahead passes its own token: a page turn elsewhere
                    // abandons it mid-page. A visible band passes the document
                    // token (#2384): a document change or cache invalidation
                    // abandons it mid-page instead of finishing a page whose
                    // cells are thrown away, while it keeps the old document.
                    return renderer.RenderPage(page, new RenderOptions
                    {
                        Dpi = dpi,
                        Scale = exactDpi / 72.0,
                        ClipRect = clip,
                        RenderAnnotations = showAnnotations,
                        // #2505: note icons and NoZoom appearances keep their 100 % size on screen.
                        AnnotationMagnification = magnification,
                        ShowCommentAnnotations = showComments,
                        ShowFieldAndLinkAnnotations = showFields,
                        RevealHiddenAnnotations = revealHidden,
                        HighlightFormFields = highlightFields,
                        ShowExtendedOptionalContent = extendedOptionalContent,
                        // #1468: the ONE caller that opts OUT, and deliberately.
                        // The viewer draws a page as several band renders, so
                        // releasing after each would re-inflate a large image once
                        // per band. It pins the samples here and releases them
                        // later off the UI thread through the sink below (#1492),
                        // which is why it must not also release eagerly.
                        ReleaseDecodedImageSamples = false,
                        ImageSampleStreamSink = imageSamples,
                        PhotoSink = photos,
                    }, token);
                }, token);
                renderWatch.Stop();
                if (lookAhead != null)
                {
                    ViewerMetrics.RecordLookAheadRender(renderWatch.Elapsed, dpi, ViewerMetrics.LookAheadContinuous);
                    _lookAhead.CompletedCount++;
                }
                else
                {
                    ViewerMetrics.RecordBandRender(renderWatch.Elapsed, dpi);
                    _schedule.CompletedCount++;
                    _schedule.WallMs += renderWatch.ElapsedMilliseconds;
                }

                try
                {
                    if (token.IsCancellationRequested) return;
                    _view.Viewer.Photos.Record(page, dpi, photos, wholePage: false);
                    int cached = SliceBandIntoCells(skBitmap, claimed, bandXDip, bandYDip, pxPerDip,
                        lookAhead != null);
                    if (cached > 0)
                    {
                        Trace($"BandRendered page={pageNumber} cells={cached} " +
                              $"band={bandXDip:F0},{bandYDip:F0} bmpPx={skBitmap?.Width}x{skBitmap?.Height} " +
                              $"dpi={dpi} zoom={zoom:F3} ms={renderWatch.ElapsedMilliseconds}" +
                              (lookAhead != null ? " lookAhead=1" : ""));
                        // A render-ahead page is normally not realized; only a
                        // realized one (zoomed out, or paged onto mid-render)
                        // has a composite to rebuild.
                        if (lookAhead == null || _view.IsSlotRealized(slot))
                            _view.RecomposeSlot(slot);
                    }
                }
                finally
                {
                    skBitmap?.Dispose();
                }
            }
            finally
            {
                renderGate.Release();
            }
        }
        catch (OperationCanceledException)
        {
            // Scrolled away / document changed before the render finished. Since #2384 a
            // visible band gets the document token, so it is abandoned mid-page here too.
            if (lookAhead != null) _lookAhead.CancellationCount++;
            else _schedule.CancellationCount += claimed.Count;
        }
#pragma warning disable CA1031 // UI boundary: a fire-and-forget band render must not end the process
        catch
        {
            // A single bad band must not break the reading scroll.
        }
#pragma warning restore CA1031
        finally
        {
            // #1492, in this order. Record what the render read (a cancelled
            // render may belong to a document the viewer no longer shows), THEN
            // end the in-flight claim, THEN re-check: a page unrealized while
            // this render was running was kept by the claim, and nothing else
            // would release the samples the render just pinned.
            bool current = !token.IsCancellationRequested && !_view.Detached;
            if (current)
                _view.RecordContinuousImageSamples(doc, pageNumber, imageSamples);
            // A cancelled document token means BeginNewGeneration already
            // cleared the set for a new generation, which may have claimed these
            // same keys since: ending them here would end ITS claims (#2305).
            _schedule.EndClaims(documentToken, claimed);
            if (current)
            {
#pragma warning disable CA1031 // UI boundary: memory trim only, inside the render's finally
                try { _view.ReleaseImageSamplesOfUnrealizedPages(); } catch { /* memory trim only; the next pass retries */ }
#pragma warning restore CA1031
            }
            // #1564: continue render-ahead (or start it, once the last visible
            // band has landed). A cancelled look-ahead still reports in, so a
            // visible pass that coalesced onto it gets its cells back.
            bool live = !documentToken.IsCancellationRequested && !_view.Detached;
#pragma warning disable CA1031 // UI boundary: inside the render's finally; teardown may have disposed the document
            try { _lookAhead.OnBandRenderFinished(lookAhead, live, claimed); } catch { /* render-ahead is an optimisation; teardown may have disposed the document */ }
#pragma warning restore CA1031
            if (renderRestAfter && live)
                _view.RenderVisibleContinuousTiles();
            documentWork?.Dispose();
        }
    }

    /// <summary>
    /// Cuts the band bitmap into its constituent grid cells and caches each under
    /// its own key. Offsets are cumulative sums of the per-cell pixel
    /// extents — identical to <see cref="ComputeMosaic"/>'s layout — so slicing and
    /// re-compositing round-trips the band exactly. Returns how many cells were
    /// cached; 0 means the band did not match the expected geometry and the caller
    /// should leave the cells to be rendered individually next pass.
    /// </summary>
    private int SliceBandIntoCells(
        SKBitmap? band,
        List<(GridCell Cell, ContinuousTileKey Key)> cells,
        double bandXDip, double bandYDip, double pxPerDip, bool lookAhead = false)
    {
        if (band == null || band.Width <= 0 || band.Height <= 0) return 0;

        // Column/row pixel offsets within the band, from the same widths
        // the compositor lays cells out with.
        var colX = new SortedDictionary<int, int>();
        var rowY = new SortedDictionary<int, int>();
        var colW = new SortedDictionary<int, int>();
        var rowH = new SortedDictionary<int, int>();
        foreach (var (cell, _) in cells)
        {
            colW[cell.Col] = ContinuousCellPixelExtent(cell.XDip, cell.WidthDip, pxPerDip);
            rowH[cell.Row] = ContinuousCellPixelExtent(cell.YDip, cell.HeightDip, pxPerDip);
        }
        int ax = 0;
        foreach (var kv in colW) { colX[kv.Key] = ax; ax += kv.Value; }
        int ay = 0;
        foreach (var kv in rowH) { rowY[kv.Key] = ay; ay += kv.Value; }

        // The band render is ceil(bandDip * pxPerDip) px, and the extents add up to
        // that or a pixel less, or a pixel more by a rounding error. Anything further apart
        // means the geometry assumption does not hold (an unexpected clamp inside
        // the renderer) — refuse to slice rather than cache misaligned tiles.
        if (Math.Abs(band.Width - ax) > 2 || Math.Abs(band.Height - ay) > 2)
            return 0;

        int cachedCount = 0;
        foreach (var (cell, key) in cells)
        {
            int x = colX[cell.Col], y = rowY[cell.Row];
            int w = colW[cell.Col], h = rowH[cell.Row];
            if (x + w > band.Width) w = band.Width - x;
            if (y + h > band.Height) h = band.Height - y;
            if (w <= 0 || h <= 0) continue;

#pragma warning disable CA2000 // #2363: declared with using; the analyzer misreads the loop
            using var sub = new SKBitmap();
#pragma warning restore CA2000
            if (!band.ExtractSubset(sub, new SKRectI(x, y, x + w, y + h))) continue;
            var bitmap = Imaging.SkiaInterop.ToAvaloniaBitmap(sub);
            if (bitmap == null) continue;
            if (_tiles.Add(key, bitmap, lookAhead))
                cachedCount++;
        }

        return cachedCount;
    }
}
