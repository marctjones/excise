using System;
using System.Collections.Generic;
using System.Threading;
using global::Avalonia;
using global::Avalonia.Threading;
using static Excise.Avalonia.Controls.PdfViewerControl;
using Excise.Core.Document;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Render-ahead (#1564): once the visible page has finished drawing and the
/// viewer is idle, render the page a page turn would show next (then the one
/// before it) at the current zoom, so the turn is a cache hit and draws in one
/// step. Owns the look-ahead plan, its cancellation and its sample pages.
/// The tile store holds the look-ahead tiles; the schedule holds in-flight
/// claims; <see cref="ContinuousCellBatchRenderer"/> draws the batch.
/// </summary>
internal sealed class ContinuousLookAheadScheduler
{
    private readonly ContinuousPageView _view;
    private readonly ContinuousTileStore _tiles;
    private readonly ContinuousRenderSchedule _schedule;
    private ContinuousCellBatchRenderer _cells = null!;

    internal ContinuousLookAheadScheduler(
        ContinuousPageView view, ContinuousTileStore tiles, ContinuousRenderSchedule schedule)
    {
        _view = view;
        _tiles = tiles;
        _schedule = schedule;
    }

    internal void Bind(ContinuousCellBatchRenderer cells) => _cells = cells;

    // ---- Continuous view --------------------------------------------------

    /// <summary>One in-flight look-ahead band: its keys and its own cancellation.</summary>
    internal sealed class Batch : IDisposable
    {
        internal Batch(int page, HashSet<ContinuousTileKey> keys, CancellationToken documentToken)
        {
            Page = page;
            Keys = keys;
            Source = CancellationTokenSource.CreateLinkedTokenSource(documentToken);
        }

        internal int Page { get; }
        internal HashSet<ContinuousTileKey> Keys { get; }
        internal CancellationTokenSource Source { get; }
        internal CancellationToken Token => Source.Token;

        internal void Cancel()
        {
            try { Source.Cancel(); } catch (ObjectDisposedException) { /* already disposed */ }
        }

        public void Dispose() => Source.Dispose();
    }

    /// <summary>
    /// The scroll position, viewport, render DPI, page and slot list a
    /// look-ahead plan was made for. Any change starts a new plan.
    /// </summary>
    private readonly record struct Anchor(
        double OffsetX, double OffsetY, double ViewportWidth, double ViewportHeight,
        int Dpi, int CurrentPage, List<PdfPageSlot>? Slots, Excise.Core.Document.PdfDocument? Document);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213:Disposable fields should be disposed",
        Justification = "Borrowed: the look-ahead render that created the batch disposes it in its own finally.")]
    private Batch? _batch;
    private bool _scheduled;
    private Anchor _anchor;
    private bool _done;
    private readonly HashSet<ContinuousTileKey> _attempted = new();
    // Pages rendered ahead from the CURRENT position keep their decoded image
    // samples although they are not realized (#1492 releases an unrealized
    // page's samples). Without this, the page a turn lands on is shown from
    // pre-rendered tiles with its samples already gone, and the first scroll
    // past the rendered band decodes its images again — the cost #1492 kept
    // off the realized page. At most the two neighbours of one position; the
    // set is emptied when the reader moves and by every trim.
    private readonly HashSet<int> _samplePages = new();

    /// <summary>The pages whose decoded samples render-ahead keeps (tests).</summary>
    internal IReadOnlyCollection<int> SamplePagesForTests => _samplePages;

    internal int StartCount { get; set; }
    internal int CompletedCount { get; set; }
    internal int CancellationCount { get; set; }

    internal IReadOnlyCollection<int> SamplePages => _samplePages;

    /// <summary>True while a look-ahead band render is queued or running (tests).</summary>
    internal bool InFlight => _batch != null;

    /// <summary>True when the in-flight look-ahead render has been told to stop (tests).</summary>
    internal bool CancellationRequested =>
        _batch is { } batch && batch.Token.IsCancellationRequested;

    /// <summary>The cached tiles no visible pass has used yet (tests).</summary>
    internal IReadOnlyCollection<ContinuousTileKey> TilesForTests => _tiles.LookAheadTiles;

    /// <summary>
    /// Post one look-ahead step, once. Called when the visible band may have
    /// just completed; the step itself checks that it has.
    /// </summary>
    internal void MaybeSchedule()
    {
        if (!_view.RenderAheadEnabled || _scheduled || _view.Detached)
            return;
        _scheduled = true;
        // Background: below input, layout and render, so a key press that
        // arrives in the same turn is handled before any look-ahead starts.
        Dispatcher.UIThread.Post(() =>
        {
            _scheduled = false;
#pragma warning disable CA1031 // UI boundary: a Dispatcher.Post callback must not throw, cancellation included
            try { RunStep(); } catch { /* look-ahead is an optimisation; a Dispatcher.Post callback must not throw */ }
#pragma warning restore CA1031
        }, DispatcherPriority.Background);
    }

    private void RunStep()
    {
        if (!_view.RenderAheadEnabled || _view.Detached
            || _view.ContinuousItems == null || _view.ContinuousScrollViewer == null || _view.Slots == null)
            return;
        var doc = _view.Document;
        if (doc == null || _schedule.DocumentCancelled)
            return;
        // A programmatic jump or zoom anchor has not landed: the offset is not
        // the one the reader will see. The pass that lands reschedules.
        if (_view.Turn.Awaited != null || _view.PendingContinuousPage != null || _view.PendingZoomAnchorPage > 0)
            return;
        if (_batch != null || !ContinuousVisibleBandSettled())
            return;

        var viewport = _view.ContinuousScrollViewer.Viewport;
        var offset = _view.ContinuousScrollViewer.Offset;
        if (viewport.Width <= 0 || viewport.Height <= 0 || _view.ZoomLevel <= 0)
            return;
        int dpi = _view.ContinuousRenderDpi;

        var anchor = new Anchor(offset.X, offset.Y, viewport.Width, viewport.Height,
            dpi, _view.CurrentPage, _view.Slots, doc);
        if (!anchor.Equals(_anchor))
        {
            _anchor = anchor;
            _attempted.Clear();
            _done = false;
            if (_samplePages.Count > 0)
            {
                // The old neighbours' samples go unless they are realized now.
                _samplePages.Clear();
                _view.ReleaseImageSamplesOfUnrealizedPages();
            }
        }
        if (_done)
            return;

        // Next page first (reading forward is the common case), then the
        // previous one. Reading forward, the previous page is usually still
        // cached as scroll-back, so its step finds nothing to do.
        foreach (int target in new[] { _view.CurrentPage + 1, _view.CurrentPage - 1 })
        {
            if (target < 1 || target > _view.Slots.Count || target > doc.PageCount)
                continue;
            var plan = PlanContinuousLookAhead(_view.Slots, target, offset, viewport,
                _view.ContinuousScrollViewer.Extent.Height, dpi, doc.PageCount);
            if (plan is not { } batch)
                continue;

            foreach (var (_, key) in batch.Cells)
                _attempted.Add(key);
            var keys = new HashSet<ContinuousTileKey>();
            foreach (var (_, key) in batch.Cells)
                keys.Add(key);
            var lookAhead = new Batch(batch.Slot.PageNumber, keys, _schedule.DocumentToken);
            _samplePages.Add(batch.Slot.PageNumber);
            _batch = lookAhead;
            Trace($"LookAhead start target={target} page={batch.Slot.PageNumber} cells={keys.Count} dpi={dpi}");
            _ = _cells.RenderAsync(batch.Slot, batch.Cells, lookAhead);
            return;
        }

        _done = true;
        Trace($"LookAhead idle page={_view.CurrentPage} offsetY={offset.Y:F0}");
        _view.PreComposeNextPage(offset, viewport, dpi);
    }

    /// <summary>
    /// The first page's missing cells at the offset a turn to
    /// <paramref name="targetPage"/> would scroll to, or null when every cell
    /// there is cached, in flight or already tried at this position.
    /// </summary>
    private (PdfPageSlot Slot, List<(GridCell Cell, ContinuousTileKey Key)> Cells)? PlanContinuousLookAhead(
        IReadOnlyList<PdfPageSlot> slots, int targetPage, Vector offset, Size viewport,
        double extentHeight, int dpi, int pageCount)
    {
        var predicted = OffsetAfterTurn(slots, targetPage, offset, viewport, extentHeight);
        foreach (var slot in _view.ShownAlone != null ? [slots[targetPage - 1]] : SlotsIntersecting(slots, predicted.Y, viewport.Height))
        {
            if (slot.PageNumber < 1 || slot.PageNumber > pageCount) continue;
            var cells = RequiredTileCells(slot.DisplayWidth, slot.DisplayHeight, slot.TopDip,
                predicted, viewport, ContinuousTileQuantumDip, ContinuousTileOverscanDip, _view.SlotLeftInItems(slot));
            List<(GridCell, ContinuousTileKey)>? missing = null;
            foreach (var cell in cells)
            {
                var key = CellKey(slot.PageNumber, dpi, slot.DisplayWidth, slot.DisplayHeight, cell);
                // Peek, not TryGet: planning must not reorder the LRU.
                if (_tiles.Peek(key) != null || _schedule.InFlight.Contains(key)
                    || _attempted.Contains(key))
                    continue;
                (missing ??= new()).Add((cell, key));
            }
            if (missing != null)
                return (slot, missing);
        }
        return null;
    }

    /// <summary>Where the scroller stands after a turn to <paramref name="targetPage"/>, in either layout.</summary>
    internal Vector OffsetAfterTurn(
        IReadOnlyList<PdfPageSlot> slots, int targetPage, Vector offset, Size viewport, double extentHeight) =>
        _view.ShownAlone != null
            ? _view.Turn.OffsetOn(slots[targetPage - 1])
            : PredictedContinuousOffset(slots, targetPage, offset, viewport, extentHeight);

    /// <summary>
    /// The offset <see cref="ScrollToPageContinuous(int)"/> lands on for
    /// <paramref name="targetPage"/>: the slot's top, clamped the way the
    /// ScrollViewer clamps it. Pure; unit-tested.
    /// </summary>
    internal static Vector PredictedContinuousOffset(
        IReadOnlyList<PdfPageSlot> slots, int targetPage, Vector offset, Size viewport, double extentHeight)
    {
        var top = slots[targetPage - 1].TopDip;
        double max = Math.Max(0, extentHeight - viewport.Height);
        return new Vector(offset.X, Math.Clamp(top, 0, max));
    }

    /// <summary>The slots whose box intersects [<paramref name="offsetY"/>, +<paramref name="height"/>).</summary>
    private static IEnumerable<PdfPageSlot> SlotsIntersecting(IReadOnlyList<PdfPageSlot> slots, double offsetY, double height)
    {
        if (slots.Count == 0) yield break;
        int first = Math.Max(0, FindTopVisibleContinuousPage(slots, offsetY) - 2);
        for (int i = first; i < slots.Count; i++)
        {
            var slot = slots[i];
            if (slot.TopDip >= offsetY + height) yield break;
            yield return slot;
        }
    }

    /// <summary>
    /// Every tile the last render pass required is cached and no band render
    /// is in flight: the page on screen has finished drawing.
    /// </summary>
    private bool ContinuousVisibleBandSettled()
    {
        if (_schedule.InFlight.Count > 0 || _schedule.RequiredKeys.Count == 0)
            return false;
        foreach (var key in _schedule.RequiredKeys)
        {
            if (_tiles.Peek(key) == null)
                return false;
        }
        return true;
    }

    /// <summary>
    /// A render pass computed its bands. If the reader has moved since the
    /// look-ahead plan was made (scroll, page turn, zoom, resize), cancel the
    /// look-ahead render unless the new bands need some of its cells — paging
    /// onto the page being pre-rendered must not throw that render away (the
    /// pass coalesces on it through <see cref="_schedule.InFlight"/>). A pass
    /// at the same position (layout, container churn) leaves it alone.
    /// </summary>
    internal void OnRequiredKeysChanged(IReadOnlySet<ContinuousTileKey> required,
        Vector offset, Size viewport, int dpi)
    {
        if (_batch is not { } batch)
            return;
        var anchor = new Anchor(offset.X, offset.Y, viewport.Width, viewport.Height,
            dpi, _view.CurrentPage, _view.Slots, _view.Document);
        if (anchor.Equals(_anchor) || batch.Keys.Overlaps(required)
            || PositionNeedsAny(batch.Keys, offset, viewport, dpi))
            return;
        batch.Cancel();
        Trace($"LookAhead cancel page={batch.Page} (reader moved)");
    }

    /// <summary>
    /// Whether the bands at <paramref name="offset"/> include any of
    /// <paramref name="keys"/>, computed from the slot geometry rather than
    /// from the realized containers. The render pass right after a page turn
    /// can run before the items panel has realized the turned-to page; its
    /// <c>required</c> set is then empty, and judging by it cancelled exactly
    /// the render the turn was waiting for (caught by
    /// <c>RenderAheadTests.Continuous_TurningOntoThePageBeingRenderedAhead_KeepsThatRender</c>).
    /// </summary>
    private bool PositionNeedsAny(HashSet<ContinuousTileKey> keys, Vector offset, Size viewport, int dpi)
    {
        if (_view.Slots == null || viewport.Width <= 0 || viewport.Height <= 0)
            return false;
        IEnumerable<PdfPageSlot> shown = _view.ShownAlone is not { } alone
            ? SlotsIntersecting(_view.Slots, offset.Y, viewport.Height)
            : _view.Turn.Awaited is { } awaited ? [alone, awaited] : [alone];
        foreach (var slot in shown)
        {
            foreach (var cell in RequiredTileCells(slot.DisplayWidth, slot.DisplayHeight, slot.TopDip,
                offset, viewport, ContinuousTileQuantumDip, ContinuousTileOverscanDip, _view.SlotLeftInItems(slot)))
            {
                if (keys.Contains(CellKey(slot.PageNumber, dpi, slot.DisplayWidth, slot.DisplayHeight, cell)))
                    return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Cancel the look-ahead render whatever it holds (document change,
    /// detach, disable). Its in-flight claims end in its own finally.
    /// </summary>
    internal void CancelContinuousLookAhead()
    {
        _batch?.Cancel();
        _view.DropPreComposedBand();
        _done = false;
        _anchor = default;
        _attempted.Clear();
        _samplePages.Clear();
    }

    /// <summary>
    /// A trim released the look-ahead tiles: cancel a look-ahead render that
    /// the current bands do not need, and do not plan again at this position.
    /// </summary>
    internal void SuppressContinuousLookAheadAfterTrim()
    {
        _view.DropPreComposedBand();
        if (_view.ContinuousScrollViewer != null && _view.Slots != null)
        {
            var viewport = _view.ContinuousScrollViewer.Viewport;
            var offset = _view.ContinuousScrollViewer.Offset;
            if (_batch is { } batch && !batch.Keys.Overlaps(_schedule.RequiredKeys)
                && !PositionNeedsAny(batch.Keys, offset, viewport, _view.ContinuousRenderDpi))
                batch.Cancel();
            _anchor = new Anchor(offset.X, offset.Y,
                viewport.Width, viewport.Height, _view.ContinuousRenderDpi, _view.CurrentPage, _view.Slots, _view.Document);
            _done = true;
        }
        // Trims release the samples of every page outside the bands.
        _samplePages.Clear();
    }

    /// <summary>
    /// Called in a band render's finally, after its in-flight claims end.
    /// </summary>
    internal void OnBandRenderFinished(Batch? lookAhead, bool current,
        IReadOnlyList<(GridCell Cell, ContinuousTileKey Key)> claimed)
    {
        if (lookAhead != null)
        {
            if (ReferenceEquals(_batch, lookAhead))
                _batch = null;
            lookAhead.Dispose();
            if (!current)
                return;
            // A visible pass that coalesced onto this render while it was being
            // cancelled is still waiting for these cells: hand them back to it.
            foreach (var (_, key) in claimed)
            {
                if (_schedule.RequiredKeys.Contains(key) && _tiles.Peek(key) == null)
                {
                    _view.RenderVisibleContinuousTiles();
                    break;
                }
            }
        }
        if (current)
            MaybeSchedule();
    }
}
