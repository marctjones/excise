using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using global::Avalonia;
using global::Avalonia.Controls;
using global::Avalonia.Layout;
using global::Avalonia.Media.Imaging;
using global::Avalonia.Platform;
using global::Avalonia.Reactive;
using global::Avalonia.Threading;
using Excise.Rendering;
using SkiaSharp;
using static Excise.Avalonia.Controls.PdfViewerControl;

namespace Excise.Avalonia.Controls;

/// <summary>
/// The continuous view's pipeline (#371 part 2): a render-virtualized vertical
/// scroll of every page. Only the pages near the viewport are rendered, bitmaps
/// are bounded, and off-screen renders are cancelled. Editing other than form
/// fills (#1807) happens in single-page mode (the viewer switches back when an
/// editing interaction starts), so none of the security-critical redaction
/// overlays run here. Link click/hover hit-testing maps pointer positions
/// through the slot geometry (#667) via <see cref="TryMapPointToPage"/>.
/// This pipeline is one render state machine for the continuous view (#2814);
/// it is not split only because the file is long.
/// </summary>
internal sealed partial class ContinuousPageView
{
    private List<PdfPageSlot>? _continuousSlots;
    // #2313: the two-page rows the page list shows, or null in the one-page layout.
    private List<PdfSpreadRow>? _continuousRows;

    // Grid-cell TILES, bounded by an LRU list and owned by it. A tile is disposed
    // the moment it leaves the list (eviction, or replacement under the same key)
    // and on document change (#1467).
    //
    // That is safe because, since #848, a tile is never an Image.Source: tiles are
    // only read by BlitCell while RecomposeSlotCore builds a composite, and the
    // only bitmap bound to an Image is the per-page COMPOSITE
    // (PdfPageSlot.Bitmap, PdfViewerControl.axaml). Eviction and compositing both
    // run on the UI thread, so a tile cannot be disposed mid-blit: the band render
    // awaits Task.Run without ConfigureAwait(false), and every dispatcher job runs
    // under AvaloniaSynchronizationContext, so SliceBandIntoCells ->
    // AddToContinuousCache and RecomposeSlot -> PeekContinuousCached -> BlitCell
    // all resume on the dispatcher. Keep it that way: an off-thread eviction would
    // race a blit.
    //
    // COMPOSITES are the opposite case and must NOT be disposed while bound:
    // Avalonia 12's Bitmap.Dispose releases its IRef<IBitmapImpl>, and an Image
    // that still points at it throws ObjectDisposedException on its next measure
    // or render. PdfPageSlot therefore releases a replaced or cleared composite
    // only after the binding has moved off it (ReleaseAfterBindingMoves, #1466);
    // composites are bounded separately, by ContinuousCompositeByteBound.
    private readonly LinkedList<(ContinuousTileKey Key, WriteableBitmap Bitmap)> _continuousCache = new();

    // #848 grid render state. One document-wide CTS cancels every in-flight cell
    // render on a document/cache invalidation. In-flight keys coalesce duplicate
    // requests for the same cell; the required-key set (rebuilt each pass) lets a
    // queued render notice it has been scrolled past and bail before rendering.
    private CancellationTokenSource _continuousDocCts = new();
    private readonly HashSet<ContinuousTileKey> _continuousInFlight = new();
    private IReadOnlySet<ContinuousTileKey> _continuousRequiredKeys = new HashSet<ContinuousTileKey>();
    // #1492: the image and mask streams each page's band renders read, and the
    // document they belong to. A page's decoded samples stay pinned while it is
    // realized or has a render in flight, and are released once it is neither.
    private readonly DecodedImageSampleRetention _continuousImageSamples = new();
    private Excise.Core.Document.PdfDocument? _continuousImageSamplesDocument;
    // Cap concurrent cell renders: a grid multiplies the old per-page fan-out by
    // the visible cell count, and SkiaRenderer serializes typeface acquisition
    // process-wide (_typefaceLoadLock) — unbounded Task.Run just thrashes.
    //
    // Not readonly: ContinuousRenderConcurrency replaces the gate for renders
    // that start after the change. A render captures the gate it waited on and
    // releases that same instance, so in-flight renders finish on the old gate.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213:Disposable fields should be disposed",
        Justification = "Renders still waiting on the gate release it themselves; SemaphoreSlim owns no handle until AvailableWaitHandle is read, which nothing does.")]
    private SemaphoreSlim _continuousRenderGate = new(DefaultContinuousRenderConcurrency);
    private int _continuousRenderConcurrency = DefaultContinuousRenderConcurrency;


    /// <summary>
    /// Test hook: replace <see cref="ContinuousCacheByteBudget"/> so a test can
    /// force tile eviction with real (Skia-backed) bitmaps without allocating
    /// hundreds of MB. Null in production.
    /// </summary>
    internal long? ContinuousCacheByteBudgetOverride { get; set; }

    /// <summary>
    /// The host-configured tile budget (<see cref="ContinuousTileCacheByteBudget"/>);
    /// starts at <see cref="ContinuousCacheByteBudget"/>.
    /// </summary>
    private long _continuousCacheByteBudget = ContinuousCacheByteBudget;

    private long EffectiveContinuousCacheByteBudget =>
        ContinuousCacheByteBudgetOverride ?? _continuousCacheByteBudget;


    /// <summary>
    /// Test hook: replace <see cref="ContinuousCompositeByteBound"/> so a test can
    /// drive the over-bound warning with ordinary composites. Null in production.
    /// </summary>
    internal long? ContinuousCompositeByteBoundOverride { get; set; }

    private long EffectiveContinuousCompositeByteBound =>
        ContinuousCompositeByteBoundOverride ?? ContinuousCompositeByteBound;

    /// <summary>
    /// How many published composites have left the slots' composites above
    /// <see cref="EffectiveContinuousCompositeByteBound"/> (#1466). Reported in
    /// the over-bound warning itself.
    /// </summary>
    internal int ContinuousCompositeOverBoundCount { get; private set; }

    // Always keep at least this many entries, even if a single tile alone
    // exceeds the byte budget -- a single huge page must not defeat the LRU
    // entirely and force a full re-render on every scroll frame.
    private const int ContinuousCacheMinEntries = 2;


    internal int ContinuousRenderDpi =>
        EffectiveContinuousDpi(ContinuousBaseDpi, ZoomLevel, MaxContinuousDpi, EffectiveRenderScaling);

    private double ContinuousExactDpi =>
        ExactContinuousDpi(ContinuousBaseDpi, ZoomLevel, MaxContinuousDpi, EffectiveRenderScaling);

    /// <summary>Pixels drawn for each DIP of a page: the display's own number, up to the resolution cap.</summary>
    private double ContinuousPxPerDip => ContinuousExactDpi / (96.0 * ZoomLevel);


    /// <summary>
    /// Page a programmatic navigation is trying to reach but has not reached yet
    /// (the ScrollViewer clamps Offset to a not-yet-computed extent). While this
    /// is set, scroll events must not derive CurrentPage from the stale offset.
    /// </summary>
    private int? _pendingContinuousPage;

    /// <summary>
    /// The page last gone to and the offset that landed at. Until the reader scrolls, it is the reader's page when
    /// it is as wholly in view as any other: where two short pages show together at the end of a document, going to
    /// the last one used to name the one above it, and Bookmark This Page took that one (#2692).
    /// </summary>
    private (int Page, double OffsetY)? _landed;

    private void Land(int page)
    {
        _pendingContinuousPage = null;
        _landed = (page, ContinuousScrollViewer!.Offset.Y);
    }

    /// <summary>The reader's page now; the caller has checked that there are slots and a scroller.</summary>
    private int ReadingPage(IReadOnlyList<PdfPageSlot> slots)
    {
        var offsetY = ContinuousScrollViewer!.Offset.Y;
        var viewportHeight = ContinuousScrollViewer.Viewport.Height;
        var reading = FindReadingContinuousPage(slots, offsetY, viewportHeight);
        if (_landed is not { } landed || landed.Page > slots.Count || Math.Abs(landed.OffsetY - offsetY) >= 1)
            return reading;
        return ShareInView(landed.Page) >= ShareInView(reading) ? landed.Page : reading;

        double ShareInView(int page)
        {
            var slot = slots[page - 1];
            var visible = Math.Min(slot.TopDip + slot.RowHeightDip, offsetY + viewportHeight) - Math.Max(slot.TopDip, offsetY);
            // To within a dip, as FindReadingContinuousPage compares them.
            return visible >= slot.RowHeightDip - 1 ? 1 : visible / slot.RowHeightDip;
        }
    }
    private int _pendingContinuousAttempts;
    private bool _continuousRenderPassScheduled;
    // True once the control has left the visual tree — hard-stops all continuous
    // rendering so a closed viewer can't touch a disposed document (#848).
    private bool _continuousDetached;
    // True while the scroller subscriptions and page-list hooks are live (#1929).
    private bool _continuousSubscribed;

    // Intra-page position carried across a view-mode switch (#693): the
    // fraction of the current page sitting at the viewport top. Continuous
    // uses it inside the pending-scroll retry; single-page has its own
    // bounded retry because a ScrollViewer clamps Offset to a zero extent
    // before layout.
    private double _pendingContinuousFraction;

    internal int ContinuousRenderStartCount { get; private set; }
    internal int ContinuousRenderCancellationCount { get; private set; }
    internal int ContinuousRenderCacheHitCount { get; private set; }
    internal int ContinuousRenderCoalescedRequestCount { get; private set; }

    // #855 diagnostics. A continuous-render wait that fails on CI reports only
    // "did not render within Ns", which cannot distinguish "genuinely slow" from
    // "waiting on something that will never arrive" — the two have completely
    // different fixes, and the first read of #855 guessed wrong. These make the
    // NEXT failure legible from the CI log alone (no Windows machine required).
    internal int ContinuousRenderCompletedCount { get; private set; }
    internal long ContinuousRenderWallMs { get; private set; }
    internal int ContinuousRequiredCellCount => _continuousRequiredKeys.Count;
    internal int ContinuousInFlightCount => _continuousInFlight.Count;
    internal int ContinuousEffectiveRenderDpi => ContinuousRenderDpi;

    /// <summary>
    /// One-line snapshot of the continuous render pipeline, for embedding in a
    /// test's timeout message (#855). Names the two things a wall-clock timeout
    /// cannot tell apart: how much work the pass demanded (cells/inflight) and
    /// how much of it actually ran (starts/completed/wall).
    /// </summary>
    internal string ContinuousDiagnostics()
    {
        var vp = ContinuousScrollViewer?.Viewport ?? default;
        var off = ContinuousScrollViewer?.Offset ?? default;
        int slots = _continuousSlots?.Count ?? -1;
        long perCell = ContinuousRenderCompletedCount > 0
            ? ContinuousRenderWallMs / ContinuousRenderCompletedCount
            : -1;
        return $"cellsRequired={ContinuousRequiredCellCount} inFlight={ContinuousInFlightCount} " +
               $"starts={ContinuousRenderStartCount} completed={ContinuousRenderCompletedCount} " +
               $"cacheHits={ContinuousRenderCacheHitCount} coalesced={ContinuousRenderCoalescedRequestCount} " +
               $"cancelled={ContinuousRenderCancellationCount} renderWallMs={ContinuousRenderWallMs} " +
               $"perCellMs={perCell} gate={_continuousRenderGate.CurrentCount} " +
               $"passScheduled={_continuousRenderPassScheduled} detached={_continuousDetached} " +
               $"viewMode={ViewMode} zoom={ZoomLevel:F2} dpi={ContinuousEffectiveRenderDpi} " +
               $"viewport={vp.Width:F0}x{vp.Height:F0} offsetY={off.Y:F0} slots={slots}";
    }

    /// <summary>
    /// Subscribe to the scroller and hook the page list. Runs at construction and on every
    /// attach (#1929); <see cref="UnsubscribeContinuous"/> is its mirror, run on detach. The
    /// guard keeps the first attach, which follows construction, from subscribing twice.
    /// </summary>
    private void SubscribeContinuous()
    {
        if (_continuousSubscribed) return;
        _continuousSubscribed = true;

        if (ContinuousItems != null)
        {
            ContinuousItems.ContainerPrepared += OnContinuousContainerPrepared;
            ContinuousItems.ContainerClearing += OnContinuousContainerClearing;
            ContinuousItems.GotFocus += KeepPageOfFocusedField;
            ContinuousItems.LostFocus += KeepPageOfFocusedField;
            ContinuousItems.LayoutUpdated += OnContinuousItemsLayoutUpdated;
        }
        if (ContinuousScrollViewer != null)
        {
            _continuousOffsetSubscription = ContinuousScrollViewer
                .GetObservable(ScrollViewer.OffsetProperty)
                .Subscribe(new AnonymousObserver<Vector>(_ => OnContinuousScrolled()));
            _continuousViewportSubscription = ContinuousScrollViewer
                .GetObservable(ScrollViewer.ViewportProperty)
                .Subscribe(new AnonymousObserver<Size>(OnContinuousViewportChanged));
            // Permanent: re-apply a pending zoom anchor once layout gives the
            // ScrollViewer its post-re-layout extent. POSTED, not applied
            // synchronously — an Offset write inside the extent-change
            // notification is re-clamped by the ScrollViewer's own layout
            // coercion and silently lost (#700).
            _continuousExtentSubscription = ContinuousScrollViewer
                .GetObservable(ScrollViewer.ExtentProperty)
                .Subscribe(new AnonymousObserver<Size>(_ =>
                {
                    if (_pendingZoomAnchorPage > 0)
                        Dispatcher.UIThread.Post(ApplyPendingZoomAnchor, DispatcherPriority.Loaded);
                    // #2393: a navigation waiting for the layout at a new zoom.
                    if (_pendingContinuousPage is not null)
                        Dispatcher.UIThread.Post(RetryPendingContinuousScroll, DispatcherPriority.Loaded);
                    if (_viewer.HeldLeft is not null)
                        Dispatcher.UIThread.Post(() => KeepHeldLeft(), DispatcherPriority.Loaded);
                }));
        }
    }

    private void UnsubscribeContinuous()
    {
        _continuousSubscribed = false;
        _continuousOffsetSubscription?.Dispose();
        _continuousOffsetSubscription = null;
        _continuousViewportSubscription?.Dispose();
        _continuousViewportSubscription = null;
        _continuousExtentSubscription?.Dispose();
        _continuousExtentSubscription = null;

        if (ContinuousItems != null)
        {
            ContinuousItems.ContainerPrepared -= OnContinuousContainerPrepared;
            ContinuousItems.ContainerClearing -= OnContinuousContainerClearing;
            ContinuousItems.GotFocus -= KeepPageOfFocusedField;
            ContinuousItems.LostFocus -= KeepPageOfFocusedField;
            ContinuousItems.LayoutUpdated -= OnContinuousItemsLayoutUpdated;
        }
    }

    private void OnContinuousViewportChanged(Size viewport)
    {
        OnScrollViewerViewportChanged(viewport);
        RenderVisibleContinuousTiles();
    }


    /// <summary>
    /// Fraction of the current page above the viewport top in continuous view. Negative when
    /// the page's top is below the viewport's top (the reader's page is the most visible one,
    /// so the page above can still show a strip); <paramref name="allowNegative"/> false clamps
    /// that to the page's top, for a view that can only start at a page.
    /// </summary>
    internal double ContinuousIntraPageFraction(bool allowNegative = false)
    {
        if (ContinuousScrollViewer == null || _continuousSlots == null) return 0;
        int idx = CurrentPage - 1;
        if (idx < 0 || idx >= _continuousSlots.Count) return 0;
        var slot = _continuousSlots[idx];
        if (slot.DisplayHeight <= 0) return 0;
        return Math.Clamp(
            (ContinuousScrollViewer.Offset.Y - slot.TopDip) / slot.DisplayHeight, allowNegative ? -1 : 0, 0.99);
    }


    /// <summary>(Re)build the per-page slots from the current document.</summary>
    internal void RebuildContinuous()
    {
        if (ContinuousItems == null) return;
        var doc = Document;
        if (doc == null) { ClearContinuous(); return; }

        var slots = new List<PdfPageSlot>(doc.PageCount);
        for (int i = 1; i <= doc.PageCount; i++)
        {
            var page = _state.ShownPage(doc, i);
            slots.Add(new PdfPageSlot(i, page.VisualWidth, page.VisualHeight, ZoomLevel) { Rotation = page.Rotation });
        }
        var rows = PageSpread == PdfPageSpread.Single
            ? null
            : PdfSpreadRow.Build(slots, PageSpread == PdfPageSpread.TwoPagesWithCover);
        ApplyContinuousSlotLayout(slots, rows);
        // #1466: a return to this view replaces the slots without going through
        // InvalidateContinuousCache, so the outgoing slots can still hold their
        // band-sized composites. Release them rather than leave them to the
        // finalizer; each slot defers the dispose until its binding has moved.
        // (A structural refresh DOES invalidate now — #1651.)
        ReleaseSlotComposites(_continuousSlots);
        _continuousSlots = slots;
        _continuousRows = rows;
        RefreshContinuousByteMirrors();
        ContinuousItems.ItemsSource = rows is null ? slots : rows;
        _pageListRebuilt = true;

        // Re-assert CurrentPage now that the slots exist.
        //
        // A navigation can arrive BEFORE the document reaches the viewer — the
        // ViewModel sets the page and the Document binding propagates a frame
        // later. At that moment there are no slots to scroll to, so the request
        // could only be latched... and OnDocumentChanged calls
        // InvalidateContinuousCache(), which clears the latch. The navigation
        // was lost in exactly the window it needed to survive.
        //
        // So don't depend on the latch surviving a document change. The viewer's
        // CurrentPage IS the request; once slots exist, honour it. If it is
        // already page 1 this is a no-op.
        if (_preserveReadingOnNextRebuild)
        {
            // #846: a structural mutation (rotate) asked to keep the reader in
            // place. Restore CurrentPage + the snapshotted fraction through the
            // ROBUST extent-settle anchor loop (the mechanism the zoom path uses),
            // not the one-shot below — the one-shot lands once against a
            // not-yet-settled extent and is then displaced as tiles render, which
            // is the #846 "former top off-screen / bounce".
            _preserveReadingOnNextRebuild = false;
            // Anchor to CurrentPage (VM identity-tracked across rotate/remove/move)
            // at the fraction snapshotted pre-mutation. Because the fraction is
            // page-relative and the VM keeps CurrentPage on the reader's content,
            // it transfers to the page's new number for free.
            _pendingZoomAnchorPage = CurrentPage;
            _pendingZoomAnchorFraction = _preservedReadingFraction;
            _pendingZoomFocusY = 0;
            _pendingZoomFocus = null;
            _anchorKeepsReadingPosition = true;
            ApplyPendingZoomAnchor();
        }
        else if (_anchorKeepsReadingPosition && _pendingZoomAnchorPage > 0)
        {
            // #2635: rebuilt again before that position was reached. A form entry does this: the pages changed,
            // then they are drawn again. Scrolling to the page here put the view at its top.
            ApplyPendingZoomAnchor();
        }
        else
        {
            _fieldToKeepInView = null;
            Dispatcher.UIThread.Post(() => ScrollToPageContinuous(CurrentPage), DispatcherPriority.Loaded);
        }
    }

    internal void ClearContinuous()
    {
        ReleaseSlotComposites(_continuousSlots);
        if (ContinuousItems != null) ContinuousItems.ItemsSource = null;
        _continuousSlots = null;
        _continuousRows = null;
        // The next document must not start from this one's scroll position: the page it is on is read
        // back from the offset, before the scroll to its own page has run (#2678).
        if (ContinuousScrollViewer != null) ContinuousScrollViewer.Offset = default;
        RefreshContinuousByteMirrors();
    }

    // Clear every slot's composite; each slot disposes it once its binding has
    // moved (PdfPageSlot.ReleaseAfterBindingMoves, #1466).
    private static void ReleaseSlotComposites(IEnumerable<PdfPageSlot>? slots)
    {
        if (slots == null) return;
        foreach (var slot in slots) slot.ClearComposite();
    }

    // Cancel every in-flight grid-cell render and start a fresh generation. Safe
    // to call repeatedly (detach, document change, cache invalidation) — a queued
    // render observes the cancelled token and bails.
    private void CancelContinuousCellRenders()
    {
        try { _continuousDocCts.Cancel(); } catch (ObjectDisposedException) { /* already torn down */ }
        try { _continuousDocCts.Dispose(); } catch (ObjectDisposedException) { /* already torn down */ }
        _continuousDocCts = new CancellationTokenSource();
        _continuousInFlight.Clear();
        _continuousRequiredKeys = new HashSet<ContinuousTileKey>();
        // The look-ahead batch is linked to the old document token, so it is
        // already cancelled; drop its plan with it (#1564).
        CancelContinuousLookAhead();
    }

    internal void InvalidateContinuousCache(bool keepComposites = false)
    {
        CancelContinuousCellRenders();
        _continuousRenderPassScheduled = false;
        _pendingContinuousPage = null;
        _landed = null;
        // Clear each slot's composite (released once its binding has moved,
        // #1466) and dispose every cached tile (#1467). The slots themselves are
        // rebuilt by RebuildContinuous. A reload that keeps its slots (#1876)
        // leaves each composite on screen until the new cells replace it, and
        // drops what a rebuilt slot would have started without.
        if (keepComposites && _continuousSlots != null)
        {
            foreach (var slot in _continuousSlots)
            {
                slot.MarkCompositeStale();
                slot.SelectionRects.Clear();
                ClearContinuousFormFields(slot);
            }
        }
        else
        {
            ReleaseSlotComposites(_continuousSlots);
        }
        foreach (var entry in _continuousCache) entry.Bitmap.Dispose();
        _continuousCache.Clear();
        _continuousLookAheadTiles.Clear();
        DropPreComposedBand();
        RefreshContinuousByteMirrors();
        // Links (#667) and annotations (#1074) share the tile cache's lifetime:
        // an annotation cache that outlived the document would hover notes
        // from the previous file.
        CachesInvalidated?.Invoke();
        // Selection state is per-document/page; drop the letter cache and any
        // in-flight selection so a document or render change can't reuse stale
        // glyphs (#815). Highlight rects live on the slots and are discarded when
        // the slots are rebuilt.
        _continuousPageLetterCache.Clear();
        _continuousSelectionAnchor = null;
        _continuousSelectionFocus = null;
        _continuousSelectionPage = 0;

        // #1492: records of another document are dropped, never released —
        // those streams are not this viewer's to touch any more. On the same
        // document (an annotation toggle, a redaction's render-version bump) the
        // records stay: a page's streams only over-approximate what it now
        // reads, which costs at most a re-decode, and dropping them would pin
        // every visited page's samples until that page rendered again.
        if (!ReferenceEquals(_continuousImageSamplesDocument, Document))
        {
            _continuousImageSamples.Clear();
            _continuousImageSamplesDocument = Document;
        }
    }

    /// <summary>
    /// Merge the image and mask streams one band render of <paramref name="pageNumber"/>
    /// read into its record (#1492). Dropped when the render belonged to a
    /// document the viewer no longer shows.
    /// </summary>
    private void RecordContinuousImageSamples(
        Excise.Core.Document.PdfDocument renderedDocument,
        int pageNumber,
        IReadOnlyCollection<Excise.Core.Primitives.PdfStream> streams)
    {
        if (streams.Count == 0 || !ReferenceEquals(renderedDocument, Document))
            return;
        if (!ReferenceEquals(_continuousImageSamplesDocument, renderedDocument))
        {
            _continuousImageSamples.Clear();
            _continuousImageSamplesDocument = renderedDocument;
        }
        _continuousImageSamples.Record(pageNumber, streams);
    }

    /// <summary>
    /// Release the decoded image samples of pages that are no longer realized
    /// (#1492), keeping every stream a realized page or a page with a render in
    /// flight has read. Recomputed from the current state on every call, so
    /// calling it again is harmless.
    /// </summary>
    private void ReleaseImageSamplesOfUnrealizedPages(IReadOnlySet<int>? realizedPages = null)
    {
        if (_continuousImageSamples.IsEmpty || _continuousDetached)
            return;

        if (realizedPages == null)
        {
            var pages = new HashSet<int>();
            if (ContinuousItems != null)
            {
                foreach (var slot in RealizedSlots())
                    pages.Add(slot.PageNumber);
            }
            realizedPages = pages;
        }

        if (_continuousLookAheadSamplePages.Count > 0)
        {
            // #1564: the neighbours rendered ahead from here keep theirs too.
            var keep = new HashSet<int>(realizedPages);
            keep.UnionWith(_continuousLookAheadSamplePages);
            realizedPages = keep;
        }
        ReleaseContinuousImageSamples(realizedPages, ViewerMetrics.DecodedSampleReleaseUnrealized);
    }

    /// <summary>
    /// Release every recorded stream not read by <paramref name="keepPages"/>
    /// or by a page with a render in flight (#1492). UI thread only; never
    /// waits on a decode in progress.
    /// </summary>
    internal (int Streams, long Bytes) ReleaseContinuousImageSamples(IReadOnlySet<int> keepPages, string reason)
    {
        if (_continuousImageSamples.IsEmpty)
            return default;

        var keep = ContinuousImageSampleKeepPages(keepPages, _continuousInFlight);
        var document = Document;
        var (streams, bytes) = _continuousImageSamples.ReleaseAllExcept(
            keep,
            document == null ? null : stream => document.TryEvictFromCache(stream));
        ViewerMetrics.RecordDecodedSampleRelease(reason, streams, bytes);
        if (streams > 0 && TraceEnabled)
            Trace($"ImageSamplesReleased reason={reason} streams={streams} bytes={bytes} kept=[{string.Join(",", keep.Order())}]");
        return (streams, bytes);
    }


    /// <summary>The #1492 per-page stream records (tests only).</summary>
    internal DecodedImageSampleRetention ContinuousImageSamplesForTests => _continuousImageSamples;

    /// <summary>
    /// Called on the render thread with the page number just before a band
    /// render starts (tests only), so a test can hold a render in flight.
    /// </summary>
    internal Action<int>? ContinuousBandRenderStartingForTests { get; set; }

    /// <summary>
    /// Resize every slot to the new zoom (bindings re-layout the borders) and
    /// re-render the currently-realized pages at the new zoom-aware DPI so they
    /// stay sharp. Off-screen pages re-render lazily when realized.
    /// </summary>
    internal void ApplyContinuousZoom()
    {
        if (_continuousSlots == null) return;

        // The point to hold still: a pointer gesture (#2390) names one, every other
        // zoom keeps the viewport top. Consumed here so a later zoom does not reuse it.
        var focus = _nextZoomFocus?.From;
        var landsAt = _nextZoomFocus?.To;
        _nextZoomFocus = null;
        double focusY = focus?.Y ?? 0;

        // Anchor the viewport across the re-layout (#700). Re-laying the
        // slots at a new zoom while keeping the NUMERIC scroll offset slides
        // the viewport pages away from what the user was reading — and since
        // Offset never changes, no scroll event fires and the scroll→
        // CurrentPage sync silently freezes (live trace: four zoom-outs left
        // the label on page 17 while the screen showed page ~22). Capture
        // page + intra-page fraction at the focus line (the viewport top
        // unless a gesture named a point) against the OLD layout, re-layout,
        // then restore that reading position — the offset assignment also
        // fires the sync. A pending programmatic navigation wins over anchoring.
        ReadingAnchor anchor = ReadingAnchor.None;
        double oldAnchorHeight = 0;
        double focusFromCentreX = 0;
        if (ContinuousScrollViewer != null && _pendingContinuousPage == null)
        {
            var oldBoxes = SlotBoxes(_continuousSlots);
            var offset = ViewportOffsetOnceAnchored(oldBoxes);
            anchor = ContinuousReadingAnchor.Capture(oldBoxes, offset.Y + focusY, PageGapDip);
            if (anchor.IsValid)
                oldAnchorHeight = oldBoxes[anchor.Page - 1].Height;
            if (focus is { } f)
                focusFromCentreX = offset.X + f.X - (ContinuousContentWidth() / 2);
        }

        ApplyContinuousSlotLayout(_continuousSlots, _continuousRows);
        if (SelectionEnds() != null)
            DrawContinuousSelectionSpan(); // its rectangles were for the old zoom

        if (anchor.IsValid && ContinuousScrollViewer != null)
        {
            // The ScrollViewer clamps Offset against the PRE-layout extent
            // until the next layout pass, so a zoom-IN target (which grows)
            // would silently clamp short — and dispatcher-post retries drain
            // before layout ever runs (the #693 lesson). Apply via the
            // Extent observable instead.
            _pendingZoomAnchorPage = anchor.Page;
            _pendingZoomAnchorFraction = anchor.Fraction;
            _pendingZoomFocusY = landsAt?.Y ?? focusY;
            _pendingZoomFocus = null;
            if (landsAt is { } to && oldAnchorHeight > 0)
            {
                // Horizontally the pages are centred in the scrolled content, so a point's
                // distance from the centre scales with the zoom (#2390).
                double ratio = _continuousSlots[anchor.Page - 1].RowHeightDip / oldAnchorHeight;
                _pendingZoomFocus = (to.X, focusFromCentreX * ratio);
            }
            ApplyPendingZoomAnchor();
        }

        RenderVisibleContinuousTiles();
    }

    /// <summary>
    /// The scroll offset the viewport has once any pending zoom anchor has landed, in the
    /// current slot layout. A pinch or a trackpad's Ctrl+wheel delivers several zooms
    /// between layout passes, and the live offset still shows the zoom before the last
    /// one: anchoring the next zoom on it would drift (#2390).
    /// </summary>
    private Vector ViewportOffsetOnceAnchored(IReadOnlyList<SlotBox> boxes)
    {
        var scroller = ContinuousScrollViewer;
        if (_pendingZoomAnchorPage <= 0 || _pendingZoomAnchorPage > boxes.Count)
            return scroller.Offset;

        var viewport = scroller.Viewport;
        var y = ContinuousReadingAnchor.ResolveTarget(
                    boxes, new ReadingAnchor(_pendingZoomAnchorPage, _pendingZoomAnchorFraction))
                - _pendingZoomFocusY;
        y = ContinuousReadingAnchor.ClampToExtent(y, ContinuousContentHeight(), viewport.Height);
        var x = scroller.Offset.X;
        if (_pendingZoomFocus is { } focus)
            x = PendingFocusOffsetX(focus, ContinuousContentWidth(), viewport.Width);
        return new Vector(x, y);
    }

    private static double PendingFocusOffsetX((double ViewportX, double FromCentre) focus, double contentWidth, double viewportWidth) =>
        Math.Clamp((contentWidth / 2) + focus.FromCentre - focus.ViewportX, 0, Math.Max(0, contentWidth - viewportWidth));

    /// <summary>
    /// The scrolled content's width for the current slot layout: the widest row, or the
    /// viewport when every row is narrower (the rows are centred in it).
    /// </summary>
    private double ContinuousContentWidth()
    {
        double widest = 0;
        if (_continuousSlots != null)
        {
            foreach (var slot in _continuousSlots)
                widest = Math.Max(widest, slot.RowWidthDip);
        }
        return Math.Max(widest, ContinuousScrollViewer?.Viewport.Width ?? 0);
    }

    /// <summary>The scrolled content's height for the current slot layout.</summary>
    private double ContinuousContentHeight()
    {
        if (_continuousSlots == null || _continuousSlots.Count == 0)
            return 0;
        var last = _continuousSlots[^1];
        return last.TopDip + last.RowHeightDip + PageGapDip;
    }

    private int _pendingZoomAnchorPage;
    private double _pendingZoomAnchorFraction;

    /// <summary>The viewport line the pending anchor lands on: 0 (the top) unless a pointer gesture zoomed (#2390).</summary>
    private double _pendingZoomFocusY;

    /// <summary>
    /// A pointer gesture's horizontal anchor (#2390): the pointer's viewport X and the focus
    /// point's distance from the content centre at the new zoom. Null keeps the horizontal offset.
    /// </summary>
    private (double ViewportX, double FromCentre)? _pendingZoomFocus;

    /// <summary>
    /// The viewport point the next <see cref="ApplyContinuousZoom"/> zooms around (#2390), and where it
    /// puts it: the same place, except in a pinch whose fingers also moved (#2680).
    /// </summary>
    private (Point From, Point To)? _nextZoomFocus;

    /// <summary>
    /// Make the next zoom change put the document point under <paramref name="from"/> (in the
    /// scroller's coordinates) at <paramref name="to"/>, instead of keeping the viewport top (#2390).
    /// </summary>
    internal void SetNextZoomFocus(Point from, Point to) => _nextZoomFocus = (from, to);

    /// <summary>
    /// Scroll sideways back to <see cref="PdfViewerControl.HeldLeft"/> (#2695), whatever scrolled: a finger, a
    /// search match, or a page of another width that was laid out. False when it is there already.
    /// </summary>
    internal bool KeepHeldLeft()
    {
        if (_viewer.HeldLeft is not { } left || ViewMode != PdfViewMode.Continuous ||
            _continuousSlots == null || ContinuousScrollViewer is not { } scroller)
            return false;
        var offset = scroller.Offset;
        var width = Math.Max(scroller.Extent.Width, scroller.Viewport.Width);
        var x = Math.Clamp((width / 2) + (left * ZoomLevel), 0, width - scroller.Viewport.Width);
        if (Math.Abs(x - offset.X) < 0.5)
            return false;
        scroller.Offset = new Vector(x, offset.Y);
        return scroller.Offset != offset;
    }

    /// <summary>Scroll by a finger's movement, also between a zoom and the layout pass that applies it (#2680).</summary>
    internal void ScrollWithFinger(Vector moved)
    {
        if (_pendingZoomAnchorPage > 0)
        {
            _pendingZoomFocusY += moved.Y;
            if (_pendingZoomFocus is { } focus)
                _pendingZoomFocus = (focus.ViewportX + moved.X, focus.FromCentre);
            ApplyPendingZoomAnchor();
        }
        else if (ContinuousScrollViewer is { } scroller)
        {
            scroller.Offset -= moved;
        }
    }

    /// <summary>
    /// While a pinch runs (#2390), no tiles are rendered: each page's composite stretches
    /// with its slot, and clearing this renders the final zoom once.
    /// </summary>
    internal bool DeferTileRenders
    {
        get => _deferTileRenders;
        set
        {
            if (_deferTileRenders == value) return;
            _deferTileRenders = value;
            if (!value)
                RenderVisibleContinuousTiles();
        }
    }

    private bool _deferTileRenders;

    private bool _preserveReadingOnNextRebuild;
    private double _preservedReadingFraction;

    /// <summary>The pending anchor is a rebuild's preserved reading position, not a zoom's.</summary>
    private bool _anchorKeepsReadingPosition;

    internal void RefreshContinuousLayout()
    {
        if (ViewMode != PdfViewMode.Continuous || Document == null)
            return;

        InvalidateContinuousCache();
        RebuildContinuous();
        RenderVisibleContinuousTiles();
    }

    private Excise.Core.Document.PdfDocument? _keepPagesOnScreenFor;

    /// <summary>
    /// #1876: <paramref name="reloaded"/> is about to become the Document and is
    /// the document on screen, reopened from the bytes a save just wrote. Keep the
    /// continuous view's pages on screen until it has rendered them.
    /// </summary>
    internal void KeepPagesOnScreenUntilRendered(Excise.Core.Document.PdfDocument reloaded) =>
        _keepPagesOnScreenFor = reloaded;

    /// <summary>
    /// Whether this Document change may keep the slots and their composites
    /// (#1876). Consumes the request, so it never outlives one change.
    /// </summary>
    /// <remarks>
    /// ⚠️ A stale frame shown for different content is a worse bug than a
    /// blank one. So every other change clears at once: opening another
    /// document, reopening a file changed on disk, and any page whose count,
    /// size or rotation differs from its slot. Pages of one size swapped in
    /// order look the same here; only a save of the document on screen asks.
    /// </remarks>
    internal bool TakeKeepPagesOnScreenRequest()
    {
        var requested = _keepPagesOnScreenFor;
        _keepPagesOnScreenFor = null;
        var doc = Document;
        var slots = _continuousSlots;
        if (doc == null || !ReferenceEquals(requested, doc) || ViewMode != PdfViewMode.Continuous
            || slots == null || slots.Count != doc.PageCount)
            return false;
        for (int i = 0; i < slots.Count; i++)
        {
            var page = _state.ShownPage(doc, i + 1);
            if (slots[i].WidthPt != page.VisualWidth || slots[i].HeightPt != page.VisualHeight
                || slots[i].Rotation != page.Rotation)
                return false;
        }
        return true;
    }

    internal void PreserveContinuousReadingPositionOnNextRebuild()
    {
        if (ViewMode != PdfViewMode.Continuous || ContinuousScrollViewer == null || _continuousSlots == null)
            return;
        // Snapshot the fraction of the reader's page (CurrentPage) NOW, while slots
        // and CurrentPage still describe the pre-mutation world. RebuildContinuous
        // re-applies it against the post-mutation CurrentPage, so page identity is
        // handled by the VM's CurrentPage tracking rather than inferred here.
        _preservedReadingFraction = ContinuousIntraPageFraction(allowNegative: true);
        _preserveReadingOnNextRebuild = true;
    }

    /// <summary>Project the live slots onto the pure vertical geometry the reading-anchor math uses.</summary>
    private static IReadOnlyList<SlotBox> SlotBoxes(IReadOnlyList<PdfPageSlot> slots)
    {
        var boxes = new SlotBox[slots.Count];
        for (int i = 0; i < slots.Count; i++)
            boxes[i] = new SlotBox(slots[i].TopDip, slots[i].RowHeightDip);
        return boxes;
    }


    private void ApplyPendingZoomAnchor()
    {
        if (_pendingZoomAnchorPage <= 0 || ContinuousScrollViewer == null || _continuousSlots == null ||
            _pendingZoomAnchorPage > _continuousSlots.Count)
        {
            return;
        }

        var boxes = SlotBoxes(_continuousSlots);
        var anchor = new ReadingAnchor(_pendingZoomAnchorPage, _pendingZoomAnchorFraction);
        var target = ContinuousReadingAnchor.ResolveTarget(boxes, anchor) - _pendingZoomFocusY;
        // Clamp to the reachable range. If the target lies beyond it (deep
        // zoom-out near the end of the document), pinning to the max IS the anchor
        // — the viewport now covers proportionally more document. A pointer
        // anchor near the top can ask for less than 0, which pins to 0.
        var reachable = ContinuousReadingAnchor.ClampToExtent(
            target, ContinuousScrollViewer.Extent.Height, ContinuousScrollViewer.Viewport.Height);
        var x = ContinuousScrollViewer.Offset.X;
        if (_pendingZoomFocus is { } focus)
            x = PendingFocusOffsetX(focus, ContinuousContentWidth(), ContinuousScrollViewer.Viewport.Width);
        ContinuousScrollViewer.Offset = new Vector(x, reachable);

        // A pointer anchor (#2390) has also landed horizontally: on its target, or, once the
        // panel has measured the new layout, as near as the real extent allows.
        bool xLanded = _pendingZoomFocus is null ||
                       Math.Abs(ContinuousScrollViewer.Offset.X - x) <= 1.0 ||
                       (!_slotLayoutAwaitingMeasure && Math.Abs(ContinuousScrollViewer.Offset.X - Math.Clamp(x, 0,
                           Math.Max(0, ContinuousScrollViewer.Extent.Width - ContinuousScrollViewer.Viewport.Width))) <= 1.0);

        // Never before the panel has measured the new slot sizes: its own scroll anchoring
        // then shifts the offset by however much the pages above grew or shrank, so an
        // anchor that "landed" against the old layout ends up that far off (#2390).
        if (!_slotLayoutAwaitingMeasure && xLanded && (Math.Abs(ContinuousScrollViewer.Offset.Y - target) <= 1.0 ||
            (reachable < 0.5 && target < 0 && Math.Abs(ContinuousScrollViewer.Offset.Y) <= 1.0) ||
            (reachable < target && Math.Abs(ContinuousScrollViewer.Offset.Y - reachable) <= 1.0 && ExtentReflectsSlots())))
        {
            // Anchored (or correctly pinned at the true max). Done — the
            // permanent extent subscription stops re-posting once this is 0.
            _pendingZoomAnchorPage = 0;
            _anchorKeepsReadingPosition = false;
            ShowKeptField();
        }
        // else: the extent still reflects the pre-re-layout world; the extent
        // subscription in InitializeContinuous posts us again when it updates.
    }

    /// <summary>
    /// The slots were re-laid out (a new zoom, a rebuild) and no layout pass has measured
    /// them yet, so the scroller's extent is still the old layout's (#2393). Cleared by the
    /// page list's next LayoutUpdated. A navigation waits only while this is set: comparing
    /// the extent with the slots instead (the first #2393 fix) also deferred every page turn
    /// in a document of mixed page sizes, where the panel's extent is an estimate (#2416).
    /// </summary>
    private bool _slotLayoutAwaitingMeasure;

    /// <summary>The display's scale the slots were laid out for; a window can move to another display.</summary>
    private double _slotLayoutScale = 1;

    /// <summary>The ScrollViewer's extent matches the freshly-laid-out slots.</summary>
    private bool ExtentReflectsSlots()
    {
        if (ContinuousScrollViewer == null || _continuousSlots == null || _continuousSlots.Count == 0)
            return true;
        var last = _continuousSlots[^1];
        return Math.Abs(ContinuousScrollViewer.Extent.Height - (last.TopDip + last.RowHeightDip + PageGapDip)) < 2.0;
    }

    private void ApplyContinuousSlotLayout(IReadOnlyList<PdfPageSlot> slots, IReadOnlyList<PdfSpreadRow>? rows)
    {
        _slotLayoutAwaitingMeasure = true;
        _slotLayoutScale = LayoutHelper.GetLayoutScale(this);
        if (rows is not null)
        {
            ApplySpreadLayout(rows, ZoomLevel, _slotLayoutScale);
            return;
        }

        double top = 0;
        foreach (var slot in slots)
        {
            slot.ApplyLayout(top, ZoomLevel);
            top += LaidOutHeight(slot.DisplayHeight, _slotLayoutScale);
        }
    }

    /// <summary>
    /// The height a row takes in the page list, with the gap below it. Layout rounds both to whole screen pixels,
    /// and over hundreds of pages that adds up to more than a tile's overscan: the far pages stood lower than their
    /// slots said, and what was in view there was not drawn.
    /// </summary>
    private static double LaidOutHeight(double height, double scale) =>
        LayoutHelper.RoundLayoutValueUp(height, scale) + LayoutHelper.RoundLayoutValue(PageGapDip, scale);

    /// <summary>
    /// Lay out two-page rows (#2313): both columns as wide as the row's wider page, each page
    /// centred in its column and aligned to the row's top, the columns <see cref="PageGapDip"/>
    /// apart. Mirrors the row template in ContinuousPageView.axaml, which the hit test and
    /// the tile coverage rely on.
    /// </summary>
    internal static void ApplySpreadLayout(IReadOnlyList<PdfSpreadRow> rows, double zoom, double scale = 1)
    {
        double top = 0;
        foreach (var row in rows)
        {
            double column = 0;
            double height = 0;
            foreach (var slot in row.Slots)
            {
                slot.ApplyZoom(zoom);
                column = Math.Max(column, slot.DisplayWidth);
                height = Math.Max(height, slot.DisplayHeight);
            }

            row.ColumnWidth = column;
            var rowWidth = (2 * column) + PageGapDip;
            row.Left?.ApplyRowGeometry(top, height, (column - row.Left.DisplayWidth) / 2, rowWidth);
            row.Right?.ApplyRowGeometry(top, height, column + PageGapDip + ((column - row.Right.DisplayWidth) / 2), rowWidth);
            top += LaidOutHeight(height, scale);
        }
    }

    /// <summary>The page layout across changed (#2313): rebuild the page list, keeping the current page.</summary>
    internal void OnPageSpreadChanged()
    {
        if (_continuousSlots == null || ContinuousItems == null)
            return;
        RebuildContinuous();
    }

    /// <summary>
    /// The slots whose containers are realized: the slot items themselves, or both pages of
    /// each realized two-page row (#2313).
    /// </summary>
    private IEnumerable<PdfPageSlot> RealizedSlots()
    {
        if (ContinuousItems == null)
            yield break;
        foreach (var container in ContinuousItems.GetRealizedContainers())
        {
            switch (container.DataContext)
            {
                case PdfPageSlot slot:
                    yield return slot;
                    break;
                case PdfSpreadRow row:
                    foreach (var rowSlot in row.Slots)
                        yield return rowSlot;
                    break;
            }
        }
    }

    /// <summary>Whether the slot's container (or its row's, #2313) is realized.</summary>
    private bool IsSlotRealized(PdfPageSlot slot) =>
        ContinuousItems?.ContainerFromItem(slot.Row is { } row ? row : (object)slot) != null;

    /// <summary>
    /// The page's left edge in the page list's coordinates, for the tile coverage: its row's
    /// centred position plus the page's place in the row (#2313).
    /// </summary>
    private double SlotLeftInItems(PdfPageSlot slot)
    {
        if (ContinuousItems == null)
            return 0;
        return Math.Max(0, (ContinuousItems.Bounds.Width - slot.RowWidthDip) / 2) + slot.RowOffsetDip;
    }

    // ---- Scroll <-> CurrentPage sync -----------------------------------

    internal void ScrollToPageContinuous(int pageNumber) => ScrollToPageContinuous(pageNumber, 0);

    /// <param name="intraPageFraction">Fraction of the page to place above the
    /// viewport top — 0 for plain navigation (outline, page number, search);
    /// the mode switch passes the carried reading position (#693).</param>
    internal void ScrollToPageContinuous(int pageNumber, double intraPageFraction)
    {
        if (pageNumber < 1) return;
        _pendingContinuousFraction = intraPageFraction;
        // #2393: an explicit navigation supersedes the reading anchor a zoom change left
        // pending. Restoring a document sets its zoom and then its page in one turn; the
        // zoom's anchor (page 1) then landed after the page and took the reader back.
        _pendingZoomAnchorPage = 0;
        _anchorKeepsReadingPosition = false;

        // The slots may not exist yet: the document has loaded but the items panel
        // has not measured. Dropping the navigation here (the old early return) is
        // what silently swallowed "go to page N" issued right after open — the
        // caller's CurrentPage was then overwritten by the first scroll event.
        // Remember it and retry once the slots arrive.
        if (ContinuousScrollViewer == null || _continuousSlots == null)
        {
            _pendingContinuousPage = pageNumber;
            _pendingContinuousAttempts = 0;
            Dispatcher.UIThread.Post(RetryPendingContinuousScroll, DispatcherPriority.Loaded);
            return;
        }

        if (pageNumber > _continuousSlots.Count) return;

        // #2393: the slots are laid out at a new zoom but the scroller has not measured
        // them. An offset set now clamps to the old, shorter extent and leaves the items
        // panel realizing the last page against a collapsed extent: a white page area and a
        // scroll position that matched neither. Wait for the extent instead.
        if (_slotLayoutAwaitingMeasure)
        {
            _pendingContinuousPage = pageNumber;
            _pendingContinuousAttempts = 0;
            Dispatcher.UIThread.Post(RetryPendingContinuousScroll, DispatcherPriority.Loaded);
            return;
        }

        var slot = _continuousSlots[pageNumber - 1];
        var targetY = slot.TopDip + intraPageFraction * slot.DisplayHeight;
        var x = ContinuousScrollViewer.Offset.X;
        _pendingContinuousPage = pageNumber; // setting the offset calls OnContinuousScrolled before it returns
        ContinuousScrollViewer.Offset = new Vector(x, targetY);

        // A ScrollViewer CLAMPS Offset to its extent. Before layout has run the
        // extent is 0, so the assignment above silently becomes Offset.Y = 0 —
        // and OnContinuousScrolled then computes "topmost visible page = 1" and
        // overwrites CurrentPage, swallowing the navigation entirely.
        //
        // That is not a theoretical race. Open a document and immediately click
        // an outline entry, type a page number, or jump to a search hit, and the
        // jump is lost with no feedback. It only became reachable when continuous
        // scroll became the default view mode.
        //
        // So: remember where we were actually trying to go. Until we get there,
        // OnContinuousScrolled must not overwrite CurrentPage with the stale
        // offset, and we retry once layout gives the viewer a real extent.
        if (!ReachedContinuousTarget(targetY))
        {
            Dispatcher.UIThread.Post(RetryPendingContinuousScroll, DispatcherPriority.Loaded);
        }
        else
        {
            Land(pageNumber);
            // The handler waited for the landing; a field or a link gone to has not set CurrentPage itself.
            OnContinuousScrolled();
        }
    }

    /// <summary>
    /// Bounded so a document that never lays out cannot leave the pending page set
    /// forever — that would permanently disable the scroll -> CurrentPage sync and
    /// freeze the page number while the user scrolls.
    /// </summary>
    private const int MaxPendingContinuousScrollAttempts = 16;

    private void RetryPendingContinuousScroll()
    {
        if (_pendingContinuousPage is not { } page) return;

        if (++_pendingContinuousAttempts > MaxPendingContinuousScrollAttempts)
        {
            // Give up rather than spin. CurrentPage keeps the value the caller
            // asked for; only the scroll position failed to follow.
            _pendingContinuousPage = null;
            return;
        }

        // Slots still not built — the items panel hasn't measured yet. Wait.
        if (ContinuousScrollViewer == null || _continuousSlots == null)
        {
            Dispatcher.UIThread.Post(RetryPendingContinuousScroll, DispatcherPriority.Loaded);
            return;
        }

        if (page < 1 || page > _continuousSlots.Count) { _pendingContinuousPage = null; return; }

        // #2393: still waiting for the layout pass at the new zoom. The extent subscription posts
        // the next try; this one is bounded by the attempt count like the rest.
        if (_slotLayoutAwaitingMeasure && _pendingContinuousAttempts < MaxPendingContinuousScrollAttempts)
        {
            Dispatcher.UIThread.Post(RetryPendingContinuousScroll, DispatcherPriority.Loaded);
            return;
        }

        var slot = _continuousSlots[page - 1];
        var targetY = slot.TopDip + _pendingContinuousFraction * slot.DisplayHeight;
        if (ReachedContinuousTarget(targetY))
        {
            Land(page);
            return;
        }

        var before = ContinuousScrollViewer.Offset.Y;
        ContinuousScrollViewer.Offset = new Vector(ContinuousScrollViewer.Offset.X, targetY);

        if (ReachedContinuousTarget(targetY))
        {
            Land(page);
        }
        else if (!ContinuousScrollViewer.Offset.Y.Equals(before))
        {
            // We moved but haven't arrived — layout is still settling. Try again.
            Dispatcher.UIThread.Post(RetryPendingContinuousScroll, DispatcherPriority.Loaded);
        }
        else
        {
            // The offset didn't budge. Either the target is genuinely unreachable
            // (a short document whose last page sits above the max scroll) or the
            // extent is still zero. Give up rather than spin: CurrentPage stays
            // where the caller asked for it, which is the honest outcome.
            _pendingContinuousPage = null;
        }
    }

    private bool ReachedContinuousTarget(double targetY)
    {
        if (ContinuousScrollViewer == null) return false;

        // No extent yet => layout has not run => the Offset assignment was clamped
        // to 0 and we have arrived NOWHERE.
        //
        // This check is the whole fix. Without it, "clamped to max" reads as
        // arrival, and with extent 0 the max is 0 — so EVERY target looks reached
        // at offset 0. The pending-navigation latch cleared itself immediately, and
        // the scroll handler was then free to derive CurrentPage from the stale
        // offset and snap the user back to page 1. The guard was disarming itself.
        var extentHeight = ContinuousScrollViewer.Extent.Height;
        if (extentHeight <= 0) return false;

        // With a real extent, clamped-to-max DOES count as arrival: the last page's
        // top can legitimately exceed the maximum scroll offset, and demanding exact
        // equality there would spin forever.
        var offsetY = ContinuousScrollViewer.Offset.Y;
        var maxY = Math.Max(0, extentHeight - ContinuousScrollViewer.Viewport.Height);
        var effectiveTarget = Math.Min(targetY, maxY);

        return Math.Abs(offsetY - effectiveTarget) < 1.0;
    }

    private void OnContinuousScrolled()
    {
        if (ViewMode != PdfViewMode.Continuous || ContinuousScrollViewer == null || _continuousSlots == null)
            return;
        if (KeepHeldLeft())
            return; // that scrolled, and came through here

        // A programmatic jump is in flight and hasn't landed. The offset we would
        // read here is the STALE one, so deriving CurrentPage from it would undo
        // the navigation the user just asked for.
        _recomposeFromCacheOnLayout = true;
        if (_pendingContinuousPage is not null)
        {
            RenderVisibleContinuousTiles();
            return;
        }

        // The reader's page (#2438), the same page MostVisiblePage gives the "current
        // page" commands, so the status bar's page box and those commands agree. The reading position across a rebuild is kept as this
        // page plus a fraction that may be negative (its top below the viewport's top).
        int reading = ReadingPage(_continuousSlots);

        if (reading != CurrentPage)
        {
            // The viewer writes CurrentPage, marked scroll-driven so
            // OnCurrentPageChanged doesn't scroll back (feedback loop).
            AnchorPageChanged?.Invoke(reading);
        }

        RenderVisibleContinuousTiles();
    }

    // ---- Container realization -> on-demand render ---------------------

    // #1564: set by a scroll, consumed by the layout pass that follows it.
    private bool _recomposeFromCacheOnLayout;

    /// <summary>
    /// Publish the composites a scroll made possible from cached tiles in the
    /// SAME frame as the scroll (#1564).
    /// </summary>
    /// <remarks>
    /// The render pass is posted at <see cref="DispatcherPriority.Render"/>
    /// from the scroll handler and from container realization. Both happen
    /// before or during the layout pass of the frame that shows the new
    /// offset, and a Render-priority job posted then runs after that frame is
    /// drawn. So even a page whose every tile was rendered ahead appeared one
    /// frame late: measured on the #1544 bench with render-ahead, the turned-to
    /// page drew exactly one 60 Hz frame (17 ms) after the first change on 151
    /// of 162 turns (turn drawn p50 59–61 ms against first change 42–44 ms).
    /// LayoutUpdated is raised at the end of that layout pass, after the
    /// turned-to page's container is realized and before the frame renders;
    /// the composite set here invalidates layout, which the same frame
    /// re-measures. This only composites what is already cached
    /// (RecomposeSlot keeps the previous composite when a cell is missing and
    /// skips a band it already shows), once per layout pass after a scroll —
    /// the work the posted pass would have done one frame later, which then
    /// finds nothing to do. Rendering stays with the posted pass.
    /// </remarks>
    private void OnContinuousItemsLayoutUpdated(object? sender, EventArgs e)
    {
        // The items panel sizes the pages it has not realized from those it had realized before the pass,
        // which after opening a document are the previous document's. A scroll to the end then showed the
        // last page at an offset the slots give to an earlier one: a white page, and the wrong page number.
        // Measured again, it sizes them from this document's pages.
        if (_slotLayoutAwaitingMeasure && !ExtentReflectsSlots())
            ContinuousItems?.ItemsPanelRoot?.InvalidateMeasure();
        _slotLayoutAwaitingMeasure = false;   // #2393: the new slot sizes are measured
        PlacePagesOfNewList();
        if (_slotLayoutScale != LayoutHelper.GetLayoutScale(this))
            Dispatcher.UIThread.Post(ApplyContinuousZoom, DispatcherPriority.Loaded);
        // A zoom anchor waits for this pass (#2390); the extent may not have changed, so
        // nothing else would apply it.
        if (_pendingZoomAnchorPage > 0)
            Dispatcher.UIThread.Post(ApplyPendingZoomAnchor, DispatcherPriority.Loaded);
        if (!_recomposeFromCacheOnLayout)
            return;
        _recomposeFromCacheOnLayout = false;
        if (_continuousDetached || ContinuousItems == null || ViewMode != PdfViewMode.Continuous
            || _pendingContinuousPage is not null)
            return;
        try
        {
            foreach (var slot in RealizedSlots())
                RecomposeSlot(slot);
        }
#pragma warning disable CA1031 // UI boundary: a layout callback must not throw into the layout manager
        catch
        {
            // Layout callback: never throw into the layout manager.
        }
#pragma warning restore CA1031
    }

    /// <summary>The page list was given new slots, and no layout pass has placed them yet.</summary>
    private bool _pageListRebuilt;

    /// <summary>
    /// The items panel places the first page it realizes from the page height it last knew. After Rotate View
    /// (#2695) that is the height before the turn, and measuring again keeps the place: the page stood hundreds of
    /// dips from where its slot says, and the part of it in view was never drawn. Given the list again, the panel
    /// places it by the height it has now measured.
    /// </summary>
    private void PlacePagesOfNewList()
    {
        if (!_pageListRebuilt || ContinuousItems?.ItemsSource is not { } pages)
            return;
        var first = RealizedSlots().FirstOrDefault();
        if (first is null || ContinuousItems.ContainerFromItem(first.Row is { } row ? row : (object)first) is not { } container)
            return;
        _pageListRebuilt = false;
        if (Math.Abs(container.Bounds.Y - first.TopDip) < 1)
            return;
        ContinuousItems.ItemsSource = null;
        ContinuousItems.ItemsSource = pages;
    }

    /// <summary>Test hook: run what the end of a layout pass runs after a scroll.</summary>
    internal bool RecomposeFromCacheOnLayoutPending => _recomposeFromCacheOnLayout;

    private void OnContinuousContainerPrepared(object? sender, ContainerPreparedEventArgs e)
    {
        if (e.Container.DataContext is PdfPageSlot)
            RenderVisibleContinuousTiles();
    }

    private void OnContinuousContainerClearing(object? sender, ContainerClearingEventArgs e)
    {
        // A page scrolled out of the realized window. The render pass drops the
        // composites of pages that are no longer realized (#1466); its tiles stay
        // in the byte-budgeted cache for a quick, re-render-free return when the
        // page scrolls back (#848 makes that a cache hit).
        //
        // The slot cannot be read from the container here. Avalonia 12 raises
        // ContainerClearing AFTER ClearContainerForItemOverride has cleared the
        // presenter's Content, which clears its DataContext too, so the old
        // `e.Container.DataContext is PdfPageSlot` test never matched and every
        // composite was kept: 37 pages, 940 MB, paging a 126-page document.
        RenderVisibleContinuousTiles();
    }

    internal void RenderVisibleContinuousTiles()
    {
        if (_continuousDetached || ContinuousItems == null || _continuousRenderPassScheduled || _deferTileRenders)
            return;

        _continuousRenderPassScheduled = true;
        Dispatcher.UIThread.Post(() =>
        {
            _continuousRenderPassScheduled = false;
            RenderVisibleContinuousTilesNow();
        }, DispatcherPriority.Render);
    }

    private void RenderVisibleContinuousTilesNow()
    {
        // Runs from a Dispatcher.Post callback — an exception here (e.g. the
        // document being torn down mid-pass) is unhandled and destabilises the
        // dispatcher, so the whole pass is guarded.
#pragma warning disable CA1031 // UI boundary: an exception here destabilises the dispatcher
        try { RenderVisibleContinuousTilesNowCore(); } catch { /* guarded as above; a lost pass leaves tiles blank until the next one */ }
#pragma warning restore CA1031
    }

    private void RenderVisibleContinuousTilesNowCore()
    {
        if (_continuousDetached || ContinuousItems == null || ContinuousScrollViewer == null) return;

        var viewport = ContinuousScrollViewer.Viewport;
        var offset = ContinuousScrollViewer.Offset;
        if (viewport.Width <= 0 || viewport.Height <= 0 || ZoomLevel <= 0) return;
        var doc = Document;
        if (doc == null) return;
        int dpi = ContinuousRenderDpi;

        // Pass 1: compute the required grid cells for every realized page and the
        // union of their keys, so a queued cell render can tell whether it is
        // still needed after it clears the concurrency gate.
        var perSlot = new List<(PdfPageSlot Slot, List<(GridCell Cell, ContinuousTileKey Key)> Cells)>();
        var required = new HashSet<ContinuousTileKey>();
        var realized = new HashSet<PdfPageSlot>(ReferenceEqualityComparer.Instance);

        foreach (var slot in RealizedSlots())
        {
            realized.Add(slot);
            if (slot.PageNumber < 1 || slot.PageNumber > doc.PageCount) continue;
            SyncContinuousSlotFormFields(slot);
            SyncContinuousSlotSearchHighlights(slot);
            SyncContinuousSlotRedactionMarks(slot);

            var cells = RequiredTileCells(
                slot.DisplayWidth, slot.DisplayHeight, slot.TopDip,
                offset, viewport, ContinuousTileQuantumDip, ContinuousTileOverscanDip, SlotLeftInItems(slot));

            var keyed = new List<(GridCell, ContinuousTileKey)>(cells.Count);
            foreach (var cell in cells)
            {
                var key = CellKey(slot.PageNumber, dpi, slot.DisplayWidth, slot.DisplayHeight, cell);
                keyed.Add((cell, key));
                required.Add(key);
            }
            perSlot.Add((slot, keyed));
        }

        _continuousRequiredKeys = required;
        OnContinuousRequiredKeysChanged(required, offset, viewport, dpi);

        // #1466: only a realized page may hold a composite. Container recycling
        // cannot release it (see OnContinuousContainerClearing), so the pass
        // enforces it: jumping pages, which realizes one page at a time, kept
        // every composite it ever published. Runs before pass 2 publishes, so the
        // bound check after each publish counts realized pages only.
        if (_continuousSlots != null)
        {
            foreach (var slot in _continuousSlots)
            {
                if (slot.Bitmap != null && !realized.Contains(slot))
                    slot.ClearComposite();
                if (slot.FormFieldControls.Count > 0 && !realized.Contains(slot)
                    && !slot.FormFieldControls.Any(c => c.IsKeyboardFocusWithin))
                    ClearContinuousFormFields(slot);
            }
            RefreshContinuousByteMirrors();
        }

        // #1492: the same bound for decoded image samples. A page that is no
        // longer realized gives back the samples only it read.
        if (!_continuousImageSamples.IsEmpty)
        {
            var realizedPages = new HashSet<int>();
            foreach (var slot in realized)
                realizedPages.Add(slot.PageNumber);
            ReleaseImageSamplesOfUnrealizedPages(realizedPages);
        }

        // Pass 2: schedule renders for cells not yet cached, then (re)composite the
        // page from its cached cells. RecomposeSlot only swaps in a new band bitmap
        // once every covering cell is available, so the previous composite (which
        // covers the old band + overscan) stays on screen during a scroll until the
        // new one is ready — no blank strip (#848), and one bitmap means no seams.
        bool anyPending = false;
        foreach (var (slot, cells) in perSlot)
        {
            // #855: schedule the page's missing cells as ONE batch. A cell render
            // costs a WHOLE-page content-stream execution (RenderOptions.ClipRect
            // only shrinks the output bitmap and sets a canvas clip — every
            // operator still runs), so scheduling them individually made first
            // paint cost cells x full-page-render: 20 renders of the same page for
            // a 1280x900 window. See RenderContinuousCellsAsync.
            var pending = new List<(GridCell Cell, ContinuousTileKey Key)>();
            foreach (var (cell, key) in cells)
            {
                if (TryGetContinuousCached(key, out var c) && c != null) continue;
                if (_continuousInFlight.Contains(key))
                {
                    ContinuousRenderCoalescedRequestCount++;
                    continue;
                }
                pending.Add((cell, key));
            }
            // #2359: after a zoom step the page renders the cells in the
            // viewport first and the overscan after: the reader waits only for
            // the viewport, and the pixels of the old zoom stay up meanwhile.
            bool restAfter = false;
            if (pending.Count > 0 && SlotShowsAnotherZoom(slot, dpi))
            {
                var visible = VisibleCellKeys(slot, offset, viewport, dpi);
                var first = pending.FindAll(e => visible.Contains(e.Key));
                if (first.Count > 0 && first.Count < pending.Count)
                {
                    pending = first;
                    restAfter = true;
                }
            }
            if (pending.Count > 0)
            {
                anyPending = true;
                _ = RenderContinuousCellsAsync(slot, pending, renderRestAfter: restAfter);
            }
            RecomposeSlot(slot);
        }

        // #1564: the bands are complete (or waiting only on renders already in
        // flight, whose completion re-asks). Render the next turn's page ahead.
        if (!anyPending)
            MaybeScheduleContinuousLookAhead();
    }

    // UI-thread ownership policy stays inside the caller's existing try/catch boundary (#1965).
    private void ClaimContinuousRenderCells(
        List<(GridCell Cell, ContinuousTileKey Key)> batch, ContinuousLookAheadBatch? lookAhead,
        List<(GridCell Cell, ContinuousTileKey Key)> claimed)
    {
        foreach (var entry in batch)
        {
            if (lookAhead != null)
            {
                // The planner already skipped cached and in-flight cells on
                // this dispatcher turn; peek so nothing is promoted.
                if (PeekContinuousCached(entry.Key) != null || !_continuousInFlight.Add(entry.Key))
                    continue;
                claimed.Add(entry);
                continue;
            }
            if (TryGetContinuousCached(entry.Key, out var cached) && cached != null)
            {
                ContinuousRenderCacheHitCount++;
                continue;
            }
            if (!_continuousInFlight.Add(entry.Key))
            {
                ContinuousRenderCoalescedRequestCount++;
                continue;
            }
            claimed.Add(entry);
        }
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
    /// to produce one page. Measured on the ACC compensation report (page 1,
    /// 120 DPI, ~1.9s per full render): first paint took 35-50s, which is what
    /// made the #855 CI gate a coin flip against its 60s budget.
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
    private async Task RenderContinuousCellsAsync(
        PdfPageSlot slot, List<(GridCell Cell, ContinuousTileKey Key)> batch,
        ContinuousLookAheadBatch? lookAhead = null, bool renderRestAfter = false)
    {
        if (_continuousDetached || batch.Count == 0)
        {
            OnContinuousBandRenderFinished(lookAhead, current: false, batch);
            return;
        }
        // Fire-and-forget (`_ = RenderContinuousCellsAsync(...)`). An unobserved
        // exception here — e.g. the document being disposed mid-render during
        // teardown — must never surface: it would destabilise the whole
        // dispatcher (observed as cross-test dispatcher-pump timeouts / null
        // ItemsSource). Everything below the in-flight bookkeeping is guarded.
        var doc = Document;
        double zoom = ZoomLevel;
        if (doc == null || slot.PageNumber < 1 || slot.PageNumber > doc.PageCount || zoom <= 0)
        {
            OnContinuousBandRenderFinished(lookAhead, current: false, batch);
            return;
        }

        int pageNumber = slot.PageNumber;
        int dpi = batch[0].Key.Dpi;
        double exactDpi = ContinuousExactDpi;
        double pxPerDip = exactDpi / (96.0 * zoom);

        var claimed = new List<(GridCell Cell, ContinuousTileKey Key)>(batch.Count);
        Excise.Core.Document.PdfPage page;
        SKRect clip;
        double bandXDip, bandYDip;
        try
        {
            ClaimContinuousRenderCells(batch, lookAhead, claimed);
            if (claimed.Count == 0)
            {
                if (lookAhead == null)
                    RecomposeSlot(slot);
                // Nothing left to claim: a render-ahead step moves on to its
                // next target.
                OnContinuousBandRenderFinished(lookAhead, current: lookAhead != null && !_continuousDetached, claimed);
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

            page = _state.ShownPage(doc, pageNumber);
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
            foreach (var (_, key) in claimed) _continuousInFlight.Remove(key);
            OnContinuousBandRenderFinished(lookAhead, current: false, claimed);
            return;
        }
#pragma warning restore CA1031

        var documentToken = _continuousDocCts.Token;
        var token = lookAhead?.Token ?? documentToken;
        // #1492: every image and mask stream this band's render reads. Filled
        // by the renderer when RenderPage returns (or throws), on the render
        // thread, before the awaited task completes; read only after that.
        var imageSamples = new List<Excise.Core.Primitives.PdfStream>();
        var photos = new List<DrawnPicture>(); // #2615, filled the same way

        // Capture the gate: ContinuousRenderConcurrency may replace the field
        // while this render waits or runs, and the slot must be released on the
        // semaphore it was taken from.
        var renderGate = _continuousRenderGate;
        // #2384: until this method returns, its pending continuation keeps the document
        // reachable; a host reclaiming a replaced document's memory waits for it.
        var documentWork = _viewer.BeginDocumentWork(doc);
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
                    if (lookAhead != null) ContinuousLookAheadCancellationCount++;
                    else ContinuousRenderCancellationCount += claimed.Count;
                    return;
                }
                if (lookAhead == null)
                {
                    // A visible batch's cells are stale once no band needs them.
                    // (A render-ahead batch is exempt: its cells are never in
                    // the bands; OnContinuousRequiredKeysChanged cancels it.)
                    // A dropped cell's claim ends here: the finally below ends only
                    // the claims still in the list, and a claim left behind makes
                    // every later pass coalesce onto a render that never comes.
                    int stale = claimed.RemoveAll(e =>
                    {
                        if (_continuousRequiredKeys.Contains(e.Key)) return false;
                        _continuousInFlight.Remove(e.Key);
                        return true;
                    });
                    ContinuousRenderCancellationCount += stale;
                    if (claimed.Count == 0) return;
                    ContinuousRenderStartCount++;
                }
                else
                {
                    ContinuousLookAheadStartCount++;
                }
                var renderWatch = System.Diagnostics.Stopwatch.StartNew();
                // Read the styled property HERE, on the UI thread. Avalonia
                // properties are not thread-affine-safe to read from the render
                // task, and capturing it also pins the value for this pass.
                var showAnnotations = ShowAnnotations;
                var magnification = ZoomLevel;
                var showComments = ShowCommentAnnotations;
                var showFields = ShowFieldAndLinkAnnotations;
                var revealHidden = RevealHiddenAnnotations;
                var highlightFields = HighlightFormFields;
                var extendedOptionalContent = ShowExtendedOptionalContent;
                var renderStarting = ContinuousBandRenderStartingForTests;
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
                    ContinuousLookAheadCompletedCount++;
                }
                else
                {
                    ViewerMetrics.RecordBandRender(renderWatch.Elapsed, dpi);
                    ContinuousRenderCompletedCount++;
                    ContinuousRenderWallMs += renderWatch.ElapsedMilliseconds;
                }

                try
                {
                    if (token.IsCancellationRequested) return;
                    _viewer.Photos.Record(page, dpi, photos, wholePage: false);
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
                        if (lookAhead == null || IsSlotRealized(slot))
                            RecomposeSlot(slot);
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
            if (lookAhead != null) ContinuousLookAheadCancellationCount++;
            else ContinuousRenderCancellationCount += claimed.Count;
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
            bool current = !token.IsCancellationRequested && !_continuousDetached;
            if (current)
                RecordContinuousImageSamples(doc, pageNumber, imageSamples);
            // A cancelled document token means CancelContinuousCellRenders already
            // cleared the set for a new generation, which may have claimed these
            // same keys since: ending them here would end ITS claims (#2305).
            if (!documentToken.IsCancellationRequested)
                foreach (var (_, key) in claimed) _continuousInFlight.Remove(key);
            if (current)
            {
#pragma warning disable CA1031 // UI boundary: memory trim only, inside the render's finally
                try { ReleaseImageSamplesOfUnrealizedPages(); } catch { /* memory trim only; the next pass retries */ }
#pragma warning restore CA1031
            }
            // #1564: continue render-ahead (or start it, once the last visible
            // band has landed). A cancelled look-ahead still reports in, so a
            // visible pass that coalesced onto it gets its cells back.
            bool live = !documentToken.IsCancellationRequested && !_continuousDetached;
#pragma warning disable CA1031 // UI boundary: inside the render's finally; teardown may have disposed the document
            try { OnContinuousBandRenderFinished(lookAhead, live, claimed); } catch { /* render-ahead is an optimisation; teardown may have disposed the document */ }
#pragma warning restore CA1031
            if (renderRestAfter && live)
                RenderVisibleContinuousTiles();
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
            if (AddToContinuousCache(key, bitmap, lookAhead))
                cachedCount++;
        }

        return cachedCount;
    }

    /// <summary>
    /// The page a command that says "current page" must act on (#1650): in
    /// continuous mode the page with the greatest visible area in the viewport,
    /// otherwise the displayed page.
    /// </summary>
    /// <remarks>
    /// The same answer the scroll handler gives <see cref="CurrentPage"/>, read from the
    /// offset now: this is what the reader would point at and say "this page", which is
    /// what Remove Current Page, Extract, Export, Move and Rotate must use, and what the
    /// page box shows.
    /// </remarks>
    internal int MostVisiblePage
    {
        get
        {
            if (ViewMode != PdfViewMode.Continuous || ContinuousScrollViewer == null
                || _continuousSlots is not { Count: > 0 } slots)
                return CurrentPage;

            // ⚠️ A navigation still in flight must NOT be overridden. Setting
            // CurrentPage (Go To Page, a clicked link, a thumbnail) scrolls
            // asynchronously, so for a moment the anchor names the destination
            // while the offset still describes where the reader came from.
            // Answering from that offset would make a command act on the page
            // the user just navigated AWAY from — caught by
            // PageOrganizationCommandTests, which set a page and act at once.
            //
            // _pendingContinuousPage is that signal, and it is sufficient: an
            // externally set CurrentPage reaches ScrollToPageContinuous through
            // OnCurrentPageChanged, which sets it. A second guard ("the anchor
            // page has no pixels on screen") was written and MEASURED INERT —
            // removing it left PageOrganizationCommandTests and
            // CurrentPageCommandTargetTests green — so it is not here.
            if (_pendingContinuousPage is not null)
                return CurrentPage;

            return ReadingPage(slots);
        }
    }


    /// <summary>
    /// Rebuild a page's single displayed bitmap by compositing its cached grid
    /// cells into one buffer (#848). The band is the required cells' bounding box.
    /// If any covering cell is not cached yet, the current composite is kept (it
    /// still covers the previous band + overscan) so nothing blanks; the pending
    /// renders trigger another recompose when they land. Emitting ONE bitmap is
    /// what eliminates the inter-tile seams that many separate tile Images had —
    /// the cells are blitted edge-to-edge at integer pixel offsets into one buffer
    /// that is then displayed (and downscaled) as a single Image.
    /// </summary>
    private void RecomposeSlot(PdfPageSlot slot)
    {
        // Called from fire-and-forget cell renders too; must never throw (a
        // disposed document during teardown would otherwise surface unobserved).
#pragma warning disable CA1031 // UI boundary: called from fire-and-forget renders, must never throw
        try { RecomposeSlotCore(slot); } catch { /* reason above: must never throw */ }
#pragma warning restore CA1031
    }

    private void RecomposeSlotCore(PdfPageSlot slot)
    {
        if (_continuousDetached || ContinuousScrollViewer == null || _continuousDocCts.IsCancellationRequested) return;
        var doc = Document;
        if (doc == null || slot.PageNumber < 1 || slot.PageNumber > doc.PageCount) return;

        // #1466: only a realized page may hold a composite. A cell render can
        // finish after its page's container was recycled (a page jump realizes
        // the destination only); publishing then would leave a composite that
        // nothing releases until the next render pass.
        if (!IsSlotRealized(slot))
        {
            slot.ClearComposite();
            RefreshContinuousByteMirrors();
            // #1492: and its decoded image samples, unless a render of it is
            // still in flight (the render's finally re-checks once it lands).
            ReleaseImageSamplesOfUnrealizedPages();
            return;
        }

        var viewport = ContinuousScrollViewer.Viewport;
        var offset = ContinuousScrollViewer.Offset;
        if (viewport.Width <= 0 || viewport.Height <= 0 || ZoomLevel <= 0) return;
        int dpi = ContinuousRenderDpi;

        var cells = RequiredTileCells(slot.DisplayWidth, slot.DisplayHeight, slot.TopDip,
            offset, viewport, ContinuousTileQuantumDip, ContinuousTileOverscanDip, SlotLeftInItems(slot));
        if (cells.Count == 0) return; // page not visible — keep the last composite

        // #2359: after a zoom step a page shows the viewport's cells as soon as
        // they are in, without waiting for the overscan. The composite still has
        // the whole band's geometry, the missing overscan cells left transparent:
        // they are off screen, and when they land the full composite puts every
        // visible pixel exactly where it was.
        bool viewportFirst = SlotShowsAnotherZoom(slot, dpi)
            || (slot.CompositeIsPartial && SlotCompositeIsCurrent(slot, dpi));

        // Gather cached bitmaps for every required cell; bail (keep current
        // composite) if any is missing, except overscan cells after a zoom step
        // (see above).
        double pxPerDip = ContinuousPxPerDip;
        Func<ContinuousTileKey, bool>? mayBeMissing = null;
        if (viewportFirst)
        {
            HashSet<ContinuousTileKey>? visibleKeys = null;
            mayBeMissing = key => !(visibleKeys ??= VisibleCellKeys(slot, offset, viewport, dpi)).Contains(key);
        }
        if (GatherBand(slot, cells, dpi, pxPerDip, mayBeMissing) is not { } band)
            return; // incomplete — leave the previous composite up
        var parts = band.Parts;
        int missing = band.Missing;
        double bandX = band.X, bandY = band.Y, bandW = band.W, bandH = band.H;

        // Before the skip: a render may have settled what a picture already shown is (#2615).
        slot.PhotoAreas = _viewer.Photos.On(_state.ShownPage(doc, slot.PageNumber), dpi);

        // Skip if this exact band (origin + extent + zoom/dpi) is already composited,
        // with as many of its cells as it has now.
        var compositeKey = band.Key;
        if (slot.Bitmap != null && slot.CompositeKey.Equals(compositeKey)
            && Math.Abs(slot.TileDisplayWidth - bandW) < 0.5
            && Math.Abs(slot.TileDisplayHeight - bandH) < 0.5
            && slot.CompositeMissingCells == missing)
            return;

        // #2517: render-ahead may already have composed this band while idle.
        var composite = TakePreComposedBand(band) ?? ComposeBand(band);
        if (composite == null) return;
        int totalW = composite.PixelSize.Width, totalH = composite.PixelSize.Height;

        slot.SetComposite(composite, compositeKey, bandX, bandY, bandW, bandH, missing);
        if (slot.FieldsAwaitDrawing)
        {
            slot.FieldsAwaitDrawing = false;
            FormFieldInputFactory.PageDrawnAgain(slot.FormFieldControls);
        }
        ViewerMetrics.RecordComposite(ContinuousTileByteSize(totalW, totalH), dpi);
        RefreshContinuousByteMirrors();

        // #1466 bound check. Runs per composite on the UI thread, so the common
        // path is one alloc-free walk of the slots; the band's upper bound
        // (ContinuousCompositeByteSize builds a mosaic) and the strings are only
        // computed when tracing is on or the bound is exceeded.
        long residentBytes = ContinuousCompositeResidentBytes();
        long bound = EffectiveContinuousCompositeByteBound;
        bool overBound = residentBytes > bound;
        if (overBound)
            ContinuousCompositeOverBoundCount++;
        if (!TraceEnabled && !overBound)
            return;

        long bandUpperBoundBytes = ContinuousCompositeByteSize(cells, pxPerDip);
        Trace($"Composite page={slot.PageNumber} band={bandX:F0},{bandY:F0} {bandW:F0}x{bandH:F0} px={totalW}x{totalH} cells={parts.Length} dpi={dpi} zoom={ZoomLevel:F3} bandUpperBoundBytes={bandUpperBoundBytes}");
        if (overBound)
        {
            int composites = 0;
            if (_continuousSlots != null)
                foreach (var s in _continuousSlots)
                    if (s.Bitmap != null) composites++;
            Trace($"WARNING composite bytes over bound (#{ContinuousCompositeOverBoundCount}): residentBytes={residentBytes} " +
                  $"bound={bound} zoom={ZoomLevel:F3} dpi={dpi} pagesWithComposite={composites} " +
                  $"page={slot.PageNumber} bandUpperBoundBytes={bandUpperBoundBytes} (#1466)");
        }
    }


    /// <summary>
    /// Whether <paramref name="slot"/> shows a composite rendered at
    /// <paramref name="dpi"/> for its current page size: false at a new zoom,
    /// before first paint and after <see cref="PdfPageSlot.MarkCompositeStale"/>.
    /// </summary>
    private static bool SlotCompositeIsCurrent(PdfPageSlot slot, int dpi) =>
        slot.Bitmap != null
        && slot.CompositeKey.Dpi == dpi
        && slot.CompositeKey.PageWidthDip == (int)Math.Round(slot.DisplayWidth)
        && slot.CompositeKey.PageHeightDip == (int)Math.Round(slot.DisplayHeight);

    /// <summary>
    /// Whether <paramref name="slot"/> shows a composite rendered at another
    /// zoom (#2359). Not before first paint or after a content change
    /// (<see cref="PdfPageSlot.MarkCompositeStale"/>): those render the band in
    /// one pass, as two passes would cost a second render of the page.
    /// </summary>
    private static bool SlotShowsAnotherZoom(PdfPageSlot slot, int dpi) =>
        slot.Bitmap != null && slot.CompositeKey.Dpi != 0 && !SlotCompositeIsCurrent(slot, dpi);

    /// <summary>The keys of the page's cells that intersect the viewport, without overscan (#2359).</summary>
    private HashSet<ContinuousTileKey> VisibleCellKeys(PdfPageSlot slot, Vector offset, Size viewport, int dpi)
    {
        var keys = new HashSet<ContinuousTileKey>();
        foreach (var cell in RequiredTileCells(slot.DisplayWidth, slot.DisplayHeight, slot.TopDip,
                     offset, viewport, ContinuousTileQuantumDip, 0, SlotLeftInItems(slot)))
            keys.Add(CellKey(slot.PageNumber, dpi, slot.DisplayWidth, slot.DisplayHeight, cell));
        return keys;
    }

    private WriteableBitmap? PeekContinuousCached(ContinuousTileKey key)
    {
        for (var node = _continuousCache.First; node != null; node = node.Next)
            if (node.Value.Key.Equals(key)) return node.Value.Bitmap;
        return null;
    }


    private bool TryGetContinuousCached(ContinuousTileKey key, out WriteableBitmap? bmp)
    {
        for (var node = _continuousCache.First; node != null; node = node.Next)
        {
            if (node.Value.Key.Equals(key))
            {
                _continuousCache.Remove(node);
                _continuousCache.AddFirst(node);
                _continuousLookAheadTiles.Remove(key);
                bmp = node.Value.Bitmap;
                return true;
            }
        }
        bmp = null;
        return false;
    }

    /// <summary>
    /// Transfers ownership of <paramref name="bmp"/> to the tile cache. A tile
    /// replaced under the same key, and every tile evicted to get back under the
    /// byte budget, is disposed (#1467). Internal for tests.
    /// </summary>
    /// <param name="lookAhead">
    /// A render-ahead tile (#1564). It goes in at the MRU end like any other —
    /// the next page is worth more than a page scrolled past long ago — but its
    /// eviction never takes a tile of the current bands: when the budget
    /// cannot hold it without doing so, the look-ahead tile itself is dropped.
    /// </param>
    /// <returns>False when the tile was not kept (a refused look-ahead tile).</returns>
    internal bool AddToContinuousCache(ContinuousTileKey key, WriteableBitmap bmp, bool lookAhead = false)
    {
        if (lookAhead)
            return AddLookAheadTileToContinuousCache(key, bmp);
        _continuousLookAheadTiles.Remove(key);
        for (var node = _continuousCache.First; node != null; node = node.Next)
        {
            if (!node.Value.Key.Equals(key)) continue;
            var replaced = node.Value.Bitmap;
            _continuousCache.Remove(node);
            // Re-adding the very same instance must not dispose the bitmap
            // being inserted.
            if (!ReferenceEquals(replaced, bmp)) replaced.Dispose();
            break;
        }
        _continuousCache.AddFirst((key, bmp));
        // Evict the LRU tail until back under the byte budget — see the
        // ContinuousCacheByteBudget field comment for how that number was
        // measured (#615). Unlink BEFORE disposing: ContinuousCacheResidentBytes
        // reads every remaining entry's PixelSize, which throws on a disposed
        // bitmap. See the _continuousCache field comment for why disposing a
        // tile here is safe.
        long budget = ContinuousCacheBudgetNow();
        while (_continuousCache.Count > ContinuousCacheMinEntries &&
               ContinuousCacheResidentBytes() > budget)
        {
            var (evictedKey, evicted) = _continuousCache.Last!.Value;
            _continuousCache.RemoveLast();
            _continuousLookAheadTiles.Remove(evictedKey);
            evicted.Dispose();
        }
        RefreshContinuousByteMirrors();
        return true;
    }

    private bool AddLookAheadTileToContinuousCache(ContinuousTileKey key, WriteableBitmap bmp)
    {
        // A look-ahead render never replaces a cached tile: the planner and the
        // claim both skipped cached keys, and a key cached since then by a
        // visible render is the one to keep.
        if (PeekContinuousCached(key) != null)
        {
            bmp.Dispose();
            return false;
        }

        _continuousCache.AddFirst((key, bmp));
        _continuousLookAheadTiles.Add(key);
        long budget = ContinuousCacheBudgetNow();
        long resident = ContinuousCacheResidentBytes();
        var node = _continuousCache.Last;
        while (node != null && resident > budget && _continuousCache.Count > ContinuousCacheMinEntries)
        {
            var previous = node.Previous;
            if (node != _continuousCache.First && !_continuousRequiredKeys.Contains(node.Value.Key))
            {
                var bitmap = node.Value.Bitmap;
                resident -= ContinuousTileByteSize(bitmap.PixelSize.Width, bitmap.PixelSize.Height);
                _continuousCache.Remove(node);
                _continuousLookAheadTiles.Remove(node.Value.Key);
                bitmap.Dispose();
            }
            node = previous;
        }

        bool kept = true;
        if (resident > budget && _continuousCache.Count > ContinuousCacheMinEntries)
        {
            // Only the current bands (and this tile) are left, and they do not
            // fit: the bands win.
            _continuousCache.RemoveFirst();
            _continuousLookAheadTiles.Remove(key);
            bmp.Dispose();
            kept = false;
        }
        RefreshContinuousByteMirrors();
        return kept;
    }

    internal long ContinuousCacheResidentBytes()
    {
        long total = 0;
        foreach (var entry in _continuousCache)
            total += ContinuousTileByteSize(entry.Bitmap.PixelSize.Width, entry.Bitmap.PixelSize.Height);
        return total;
    }


    /// <summary>
    /// Resident bytes of the page composites the slots currently show (#1466) —
    /// the second half of the continuous view's bitmap memory, next to
    /// <see cref="ContinuousCacheResidentBytes"/> for tiles. Composites already
    /// replaced and awaiting release are not counted. Internal for tests.
    /// </summary>
    internal long ContinuousCompositeResidentBytes()
    {
        if (_continuousSlots == null) return 0;
        long total = 0;
        foreach (var slot in _continuousSlots)
        {
            if (slot.Bitmap is { } composite)
                total += ContinuousTileByteSize(composite.PixelSize.Width, composite.PixelSize.Height);
        }
        return total;
    }

}
