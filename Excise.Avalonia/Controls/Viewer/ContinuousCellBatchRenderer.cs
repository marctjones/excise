using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Excise.Rendering;
using SkiaSharp;
using static Excise.Avalonia.Controls.PdfViewerControl;
using Excise.Core.Document;

namespace Excise.Avalonia.Controls;

/// <summary>
/// One continuous render batch (#855, #2855): claim cells, wait on the
/// schedule's gate, drop stale cells, render the band, slice it into the
/// tile store, and tell look-ahead the batch finished. Schedule, cancel,
/// look-ahead, claim, paint, slice and the tile store each keep their own
/// job; this type only runs the batch against them.
/// </summary>
internal sealed class ContinuousCellBatchRenderer
{
    private readonly ContinuousPageView _view;
    private readonly ContinuousRenderSchedule _schedule;
    private readonly ContinuousLookAheadScheduler _lookAhead;
    private readonly ContinuousBandClaim _claim;
    private readonly ContinuousBandSlicer _slicer;

    internal ContinuousCellBatchRenderer(
        ContinuousPageView view, ContinuousTileStore tiles,
        ContinuousRenderSchedule schedule, ContinuousLookAheadScheduler lookAhead)
    {
        _view = view;
        _schedule = schedule;
        _lookAhead = lookAhead;
        _claim = new ContinuousBandClaim(view, tiles, schedule);
        _slicer = new ContinuousBandSlicer(tiles);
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
        var claimed = new List<(GridCell Cell, ContinuousTileKey Key)>(batch.Count);
        if (!TryClaimBand(slot, batch, lookAhead, claimed, out var band))
            return;

        var documentToken = _schedule.DocumentToken;
        var ownSource = lookAhead == null ? _schedule.BeginRender(pageNumber) : null;
        var token = lookAhead?.Token ?? ownSource!.Token;
        var imageSamples = new List<Excise.Objects.Primitives.PdfStream>();
        var photos = new List<DrawnPicture>();
        var renderGate = _schedule.Gate;
        var documentWork = _view.Viewer.BeginDocumentWork(doc);
        Exception? failure = null;
        try
        {
            await renderGate.WaitAsync(token);
            try
            {
                if (token.IsCancellationRequested)
                {
                    if (lookAhead != null) _lookAhead.CancellationCount++;
                    else _schedule.CancellationCount += claimed.Count;
                    return;
                }
                if (!DropStaleIfNeeded(claimed, lookAhead))
                    return;
                await PaintAndStoreBandAsync(slot, claimed, band, lookAhead, imageSamples, photos, token);
            }
            finally
            {
                renderGate.Release();
            }
        }
        catch (OperationCanceledException)
        {
            if (lookAhead != null) _lookAhead.CancellationCount++;
            else _schedule.CancellationCount += claimed.Count;
        }
#pragma warning disable CA1031 // UI boundary: a fire-and-forget band render must not end the process
        catch (Exception ex)
        {
            failure = ex;
        }
#pragma warning restore CA1031
        finally
        {
            FinishBand(doc, pageNumber, lookAhead, claimed, imageSamples, token, documentToken, renderRestAfter, documentWork, failure);
            if (ownSource != null)
                _schedule.EndRender(ownSource);
        }
    }

    private bool TryClaimBand(
        PdfPageSlot slot,
        List<(GridCell Cell, ContinuousTileKey Key)> batch,
        ContinuousLookAheadScheduler.Batch? lookAhead,
        List<(GridCell Cell, ContinuousTileKey Key)> claimed,
        out ContinuousBandClaim.Result band)
    {
        band = default;
        try
        {
            if (_claim.TryClaim(slot, batch, lookAhead != null, claimed, out band))
                return true;
            if (lookAhead == null)
                _view.RecomposeSlot(slot);
            _lookAhead.OnBandRenderFinished(lookAhead, current: lookAhead != null && !_view.Detached, claimed);
            return false;
        }
#pragma warning disable CA1031 // UI boundary: the claimed cells must be released whatever the failure
        catch
        {
            _schedule.ReleaseClaims(claimed);
            _lookAhead.OnBandRenderFinished(lookAhead, current: false, claimed);
            return false;
        }
#pragma warning restore CA1031
    }

    private bool DropStaleIfNeeded(
        List<(GridCell Cell, ContinuousTileKey Key)> claimed,
        ContinuousLookAheadScheduler.Batch? lookAhead)
    {
        if (lookAhead == null)
        {
            _schedule.DropStale(claimed);
            if (claimed.Count == 0) return false;
            _schedule.StartCount++;
        }
        else
        {
            _lookAhead.StartCount++;
        }
        return true;
    }

    private async Task PaintAndStoreBandAsync(
        PdfPageSlot slot,
        List<(GridCell Cell, ContinuousTileKey Key)> claimed,
        ContinuousBandClaim.Result band,
        ContinuousLookAheadScheduler.Batch? lookAhead,
        List<Excise.Objects.Primitives.PdfStream> imageSamples,
        List<DrawnPicture> photos,
        System.Threading.CancellationToken token)
    {
        var renderWatch = System.Diagnostics.Stopwatch.StartNew();
        var skBitmap = await ContinuousBandPaint.RenderAsync(
            _view, band.Page, band.PageNumber, band.Dpi, band.ExactDpi, band.Clip,
            imageSamples, photos, token);
        renderWatch.Stop();
        RecordPaint(lookAhead, band.Dpi, renderWatch);

        try
        {
            if (token.IsCancellationRequested) return;
            _view.Viewer.Photos.Record(band.Page, band.Dpi, photos);
            int cached = _slicer.SliceBandIntoCells(skBitmap, claimed, band.BandXDip, band.BandYDip, band.PxPerDip,
                lookAhead != null);
            if (cached > 0)
            {
                Trace($"BandRendered page={band.PageNumber} cells={cached} " +
                      $"band={band.BandXDip:F0},{band.BandYDip:F0} bmpPx={skBitmap?.Width}x{skBitmap?.Height} " +
                      $"dpi={band.Dpi} zoom={band.Zoom:F3} ms={renderWatch.ElapsedMilliseconds}" +
                      (lookAhead != null ? " lookAhead=1" : ""));
                if (lookAhead == null || _view.IsSlotRealized(slot) || ReferenceEquals(slot, _view.Turn.Awaited))
                    _view.RecomposeSlot(slot);
            }
        }
        finally
        {
            skBitmap?.Dispose();
        }
    }

    private void RecordPaint(ContinuousLookAheadScheduler.Batch? lookAhead, int dpi, System.Diagnostics.Stopwatch renderWatch)
    {
        if (lookAhead != null)
        {
            ViewerMetrics.RecordLookAheadRender(renderWatch.Elapsed, dpi);
            _lookAhead.CompletedCount++;
        }
        else
        {
            ViewerMetrics.RecordBandRender(renderWatch.Elapsed, dpi);
            _schedule.CompletedCount++;
            _schedule.WallMs += renderWatch.ElapsedMilliseconds;
        }
    }

    private void FinishBand(
        Excise.Core.Document.PdfDocument doc,
        int pageNumber,
        ContinuousLookAheadScheduler.Batch? lookAhead,
        List<(GridCell Cell, ContinuousTileKey Key)> claimed,
        List<Excise.Objects.Primitives.PdfStream> imageSamples,
        System.Threading.CancellationToken token,
        System.Threading.CancellationToken documentToken,
        bool renderRestAfter,
        IDisposable? documentWork,
        Exception? failure)
    {
        bool current = !token.IsCancellationRequested && !_view.Detached;
        // A render that was told to stop may have read the page's content; its images are recorded by the next one.
        if (!_view.Detached)
            _view.RecordContinuousImageSamples(doc, pageNumber, current ? imageSamples : []);
        _schedule.EndClaims(documentToken, claimed);
        if (current)
        {
#pragma warning disable CA1031 // UI boundary: memory trim only, inside the render's finally
            try { _view.ReleaseImageSamplesOfUnrealizedPages(); } catch { /* memory trim only; the next pass retries */ }
#pragma warning restore CA1031
        }
        bool passed = lookAhead == null && !current;
        bool live = !documentToken.IsCancellationRequested && !_view.Detached;
#pragma warning disable CA1031 // UI boundary: inside the render's finally; teardown may have disposed the document
        try { _lookAhead.OnBandRenderFinished(lookAhead, live, claimed); } catch { /* render-ahead is an optimisation; teardown may have disposed the document */ }
#pragma warning restore CA1031
#pragma warning disable CA1031 // UI boundary: as above
        try { if (live && !passed) _view.Turn.OnDrawingEnded(pageNumber, claimed, failure); } catch { /* the next pass draws what is missing */ }
#pragma warning restore CA1031
        // Turned back to a page while its drawing was stopping: that turn waits for these cells.
        bool wantedAgain = passed && claimed.Exists(c => _schedule.RequiredKeys.Contains(c.Key));
        if (live && (wantedAgain || (renderRestAfter && !passed)))
            _view.RenderVisibleContinuousTiles();
        documentWork?.Dispose();
    }
}
