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
using Excise.Core.Document;

namespace Excise.Avalonia.Controls;

/// <summary>
/// The page view's layout, scroll and composite pipeline. Tile store, schedule,
/// look-ahead and the render batch keep their own owners.
/// </summary>
internal sealed class ContinuousViewPipeline
{
    private readonly ContinuousPageView _view;
    private readonly ContinuousSlotLayout _layout;
    private readonly ContinuousScrollPosition _position;
    private readonly ContinuousPagePlacement _placement;

    internal ContinuousViewPipeline(ContinuousPageView view, ContinuousSlotLayout layout, ContinuousScrollPosition position)
    {
        _view = view;
        _layout = layout;
        _position = position;
        _placement = new ContinuousPagePlacement(view, layout);
        // A navigation's own scroll came while it was still pending. A field or a link gone to has not
        // set CurrentPage itself.
        _position.Landed += OnContinuousScrolled;
    }

    // Tile LRU, render schedule and look-ahead each have an owner (#2814, #2855).
    // COMPOSITES must NOT be disposed while bound: Avalonia 12's Bitmap.Dispose
    // releases its IRef<IBitmapImpl>, and an Image that still points at it throws
    // ObjectDisposedException on its next measure or render. PdfPageSlot therefore
    // releases a replaced or cleared composite only after the binding has moved
    // off it (ReleaseAfterBindingMoves, #1466); composites are bounded separately,
    // by ContinuousCompositeByteBound.
    // #1492: the image and mask streams each page's band renders read, and the
    // document they belong to. A page's decoded samples stay pinned while it is
    // realized or has a render in flight, and are released once it is neither.
    internal bool ContinuousImageSamplesEmpty => _continuousImageSamples.IsEmpty && _drawnPages.Count == 0;
    private readonly DecodedImageSampleRetention _continuousImageSamples = new();
    private Excise.Core.Document.PdfDocument? _continuousImageSamplesDocument;
    // The pages whose decoded content streams a render may have left behind; of the document above.
    private readonly HashSet<int> _drawnPages = new();

    /// <summary>
    /// Test hook: replace <see cref="ContinuousCacheByteBudget"/> so a test can
    /// force tile eviction with real (Skia-backed) bitmaps without allocating
    /// hundreds of MB. Null in production.
    /// </summary>
    internal long? ContinuousCacheByteBudgetOverride
    {
        get => _view._tiles.ByteBudgetOverride;
        set => _view._tiles.ByteBudgetOverride = value;
    }

    /// <summary>
    /// Test hook: replace <see cref="ContinuousCompositeByteBound"/> so a test can
    /// drive the over-bound warning with ordinary composites. Null in production.
    /// </summary>
    internal long? ContinuousCompositeByteBoundOverride
    {
        get => _view._tiles.CompositeByteBoundOverride;
        set => _view._tiles.CompositeByteBoundOverride = value;
    }

    private long EffectiveContinuousCompositeByteBound => _view._tiles.EffectiveCompositeByteBound;

    /// <summary>
    /// How many published composites have left the slots' composites above
    /// <see cref="EffectiveContinuousCompositeByteBound"/> (#1466). Reported in
    /// the over-bound warning itself.
    /// </summary>
    internal int ContinuousCompositeOverBoundCount { get; private set; }

    internal int ContinuousRenderDpi =>
        EffectiveContinuousDpi(ContinuousBaseDpi, _view.ZoomLevel, MaxContinuousDpi, _view.EffectiveRenderScaling);

    internal double ContinuousExactDpi =>
        ExactContinuousDpi(ContinuousBaseDpi, _view.ZoomLevel, MaxContinuousDpi, _view.EffectiveRenderScaling);

    /// <summary>Pixels drawn for each DIP of a page: the display's own number, up to the resolution cap.</summary>
    internal double ContinuousPxPerDip => ContinuousExactDpi / (96.0 * _view.ZoomLevel);


    private bool _continuousRenderPassScheduled;
    // True once the control has left the visual tree — hard-stops all continuous
    // rendering so a closed viewer can't touch a disposed document (#848).
    internal bool Detached { get => _continuousDetached; set => _continuousDetached = value; }
    private bool _continuousDetached;
    // True while the scroller subscriptions and page-list hooks are live (#1929).
    private bool _continuousSubscribed;

    internal int ContinuousRenderStartCount => _view._schedule.StartCount;
    internal int ContinuousRenderCancellationCount => _view._schedule.CancellationCount;
    internal int ContinuousRenderCacheHitCount => _view._schedule.CacheHitCount;
    internal int ContinuousRenderCoalescedRequestCount => _view._schedule.CoalescedRequestCount;

    // #855 diagnostics. A continuous-render wait that fails on CI reports only
    // "did not render within Ns", which cannot distinguish "genuinely slow" from
    // "waiting on something that will never arrive" — the two have completely
    // different fixes, and the first read of #855 guessed wrong. These make the
    // NEXT failure legible from the CI log alone (no Windows machine required).
    internal int ContinuousRenderCompletedCount => _view._schedule.CompletedCount;
    internal long ContinuousRenderWallMs => _view._schedule.WallMs;
    internal int ContinuousRequiredCellCount => _view._schedule.RequiredCount;
    internal int ContinuousInFlightCount => _view._schedule.InFlightCount;
    internal int ContinuousEffectiveRenderDpi => ContinuousRenderDpi;

    /// <summary>
    /// One-line snapshot of the continuous render pipeline, for embedding in a
    /// test's timeout message (#855). Names the two things a wall-clock timeout
    /// cannot tell apart: how much work the pass demanded (cells/inflight) and
    /// how much of it actually ran (starts/completed/wall).
    /// </summary>
    internal string ContinuousDiagnostics()
    {
        var vp = _view.ContinuousScrollViewer?.Viewport ?? default;
        var off = _view.ContinuousScrollViewer?.Offset ?? default;
        int slots = _layout.Slots?.Count ?? -1;
        long perCell = ContinuousRenderCompletedCount > 0
            ? ContinuousRenderWallMs / ContinuousRenderCompletedCount
            : -1;
        return $"cellsRequired={ContinuousRequiredCellCount} inFlight={ContinuousInFlightCount} " +
               $"starts={ContinuousRenderStartCount} completed={ContinuousRenderCompletedCount} " +
               $"cacheHits={ContinuousRenderCacheHitCount} coalesced={ContinuousRenderCoalescedRequestCount} " +
               $"cancelled={ContinuousRenderCancellationCount} renderWallMs={ContinuousRenderWallMs} " +
               $"perCellMs={perCell} gate={_view._schedule.GateAvailable} " +
               $"passScheduled={_continuousRenderPassScheduled} detached={_continuousDetached} " +
               $"viewMode={_view.ViewMode} zoom={_view.ZoomLevel:F2} dpi={ContinuousEffectiveRenderDpi} " +
               $"viewport={vp.Width:F0}x{vp.Height:F0} offsetY={off.Y:F0} slots={slots}";
    }

    /// <summary>
    /// Subscribe to the scroller and hook the page list. Runs at construction and on every
    /// attach (#1929); <see cref="UnsubscribeContinuous"/> is its mirror, run on detach. The
    /// guard keeps the first attach, which follows construction, from subscribing twice.
    /// </summary>
    internal void SubscribeContinuous()
    {
        if (_continuousSubscribed) return;
        _continuousSubscribed = true;

        if (_view.ContinuousItems != null)
        {
            _view.ContinuousItems.ContainerPrepared += OnContinuousContainerPrepared;
            _view.ContinuousItems.ContainerClearing += OnContinuousContainerClearing;
            _view.ContinuousItems.GotFocus += _view.KeepPageOfFocusedField;
            _view.ContinuousItems.LostFocus += _view.KeepPageOfFocusedField;
            _view.ContinuousItems.LayoutUpdated += OnContinuousItemsLayoutUpdated;
        }
        if (_view.ContinuousScrollViewer != null)
        {
            _view._continuousOffsetSubscription = _view.ContinuousScrollViewer
                .GetObservable(ScrollViewer.OffsetProperty)
                .Subscribe(new AnonymousObserver<Vector>(_ => OnContinuousScrolled()));
            _view._continuousViewportSubscription = _view.ContinuousScrollViewer
                .GetObservable(ScrollViewer.ViewportProperty)
                .Subscribe(new AnonymousObserver<Size>(OnContinuousViewportChanged));
            _view._continuousExtentSubscription = _view.ContinuousScrollViewer
                .GetObservable(ScrollViewer.ExtentProperty)
                .Subscribe(new AnonymousObserver<Size>(_ => _position.OnExtentChanged()));
        }
    }

    internal void UnsubscribeContinuous()
    {
        _continuousSubscribed = false;
        _view._continuousOffsetSubscription?.Dispose();
        _view._continuousOffsetSubscription = null;
        _view._continuousViewportSubscription?.Dispose();
        _view._continuousViewportSubscription = null;
        _view._continuousExtentSubscription?.Dispose();
        _view._continuousExtentSubscription = null;

        if (_view.ContinuousItems != null)
        {
            _view.ContinuousItems.ContainerPrepared -= OnContinuousContainerPrepared;
            _view.ContinuousItems.ContainerClearing -= OnContinuousContainerClearing;
            _view.ContinuousItems.GotFocus -= _view.KeepPageOfFocusedField;
            _view.ContinuousItems.LostFocus -= _view.KeepPageOfFocusedField;
            _view.ContinuousItems.LayoutUpdated -= OnContinuousItemsLayoutUpdated;
        }
    }

    private void OnContinuousViewportChanged(Size viewport)
    {
        _view.OnScrollViewerViewportChanged(viewport);
        _layout.Centre(viewport.Height);
        RenderVisibleContinuousTiles();
    }


    /// <summary>(Re)build the per-page slots from the current document.</summary>
    internal void RebuildContinuous()
    {
        if (_view.ContinuousItems == null) return;
        var doc = _view.Document;
        if (doc == null) { ClearContinuous(); return; }

        var slots = new List<PdfPageSlot>(doc.PageCount);
        for (int i = 1; i <= doc.PageCount; i++)
        {
            var page = _view._state.ShownPage(doc, i);
            slots.Add(new PdfPageSlot(i, page.VisualWidth, page.VisualHeight, _view.ZoomLevel) { Rotation = page.Rotation });
        }
        // Shown alone, the page on screen stays there until its successor is drawn.
        var shown = _view.ViewMode == PdfViewMode.SinglePage && _layout.Only is { Bitmap: not null } only ? only : null;
        // #1466: the outgoing slots can still hold their band-sized composites. Release them rather
        // than leave them to the finalizer; each slot defers the dispose until its binding has moved.
        // (A structural refresh DOES invalidate now — #1651.)
        ReleaseSlotComposites(_layout.Slots, except: shown);
        LayOut(slots, shown);
        _view.Viewer.RedrawPageOverlays(); // the overlays went with the old slots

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
        if (!_position.RestoreKeptReading())
        {
            _view._formFields.ClearKeptField();
            if (_layout.Only != null)
                return; // it is the page shown, or the one awaited
            _goesToCurrentPage = true;
            _offsetWithNewPages = _view.ContinuousScrollViewer?.Offset.Y ?? 0;
            Dispatcher.UIThread.Post(GoToCurrentPage, DispatcherPriority.Loaded);
        }
    }

    // A new page list goes to the current page once it is laid out, unless the view mode puts it somewhere first.
    private bool _goesToCurrentPage;

    /// <summary>Where the view stood when it was given the page list it is to go to the current page of.</summary>
    private double _offsetWithNewPages;

    private void GoToCurrentPage()
    {
        if (!_goesToCurrentPage)
            return;
        _goesToCurrentPage = false;
        // The reader has scrolled since: going to the page now would throw them back to its top (#2937).
        if (_position.PendingPage is null && _view.ContinuousScrollViewer is { } scroller &&
            Math.Abs(scroller.Offset.Y - Math.Min(_offsetWithNewPages, Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height))) >= 1)
            return;
        _position.GoTo(_view.CurrentPage);
    }

    /// <summary>Give the pages to the page list in the layout of the view mode: one of them, rows of two, or all.</summary>
    /// <param name="shown">A page of the list before, to show until the current page is drawn.</param>
    private void LayOut(List<PdfPageSlot> slots, PdfPageSlot? shown = null)
    {
        _spreadChanged = false;
        foreach (var slot in slots)
            slot.Row = null;
        var current = _view.ViewMode == PdfViewMode.SinglePage && slots.Count > 0
            ? slots[Math.Clamp(_view.CurrentPage, 1, slots.Count) - 1]
            : null;
        var rows = current != null || _view.PageSpread == PdfPageSpread.Single
            ? null
            : PdfSpreadRow.Build(slots, _view.PageSpread == PdfPageSpread.TwoPagesWithCover);
        _view.Turn.Await(shown != null ? current : null);
        _view.Viewer.SetError(null);
        _layout.Replace(slots, rows, shown ?? current, _view.ContinuousScrollViewer.Viewport.Height,
            _view.ZoomLevel, LayoutHelper.GetLayoutScale(_view));
        _view.RefreshContinuousByteMirrors();
        if (current != null)
            ShowOnly(_layout.Only!);
        else
            _view.ContinuousItems.ItemsSource = rows is null ? slots : rows;
        _placement.SizeList();
        RenderVisibleContinuousTiles();
        _view.Turn.ReportLoading();
    }

    /// <summary>Put another page in the place of the one shown alone.</summary>
    internal void ShowOnly(PdfPageSlot slot)
    {
        var before = _layout.Only;
        _layout.ShowOnly(slot);
        _recomposeFromCacheOnLayout = true;
        if (_view.ContinuousItems.ItemsSource is not PdfPageSlot[] shown || !ReferenceEquals(shown[0], slot))
            _view.ContinuousItems.ItemsSource = new[] { slot };
        if (before != null && !ReferenceEquals(before, slot) && !IsOfThisList(before))
            before.ClearComposite();
        _view.UpdateLayout(); // drawn in this frame, from what is cached
        if (_view.ContinuousItems is { IsMeasureValid: true, IsArrangeValid: true })
            _layout.Measured(); // also where nothing moved, and so no layout pass ran
    }

    /// <summary>Whether a slot is one of the current page list, not a page that is kept on screen from the one before.</summary>
    internal bool IsOfThisList(PdfPageSlot slot) =>
        _layout.Slots is { } slots && slot.PageNumber <= slots.Count && ReferenceEquals(slots[slot.PageNumber - 1], slot);

    /// <summary>
    /// Another view mode or page layout across: the same pages in another layout, at the place the reader is at.
    /// Their pictures stay, so the page on screen is not drawn again.
    /// </summary>
    internal void OnViewModeChanged()
    {
        _view.CancelContinuousLookAhead();
        if (_layout.Slots is not { } slots)
            return;
        // While a page gone to is not reached, the scroll position still tells of another page.
        var fraction = _view.Turn.Awaited is { } awaited ? Math.Max(0, (_view.Turn.OffsetOnAwaited().Y - awaited.TopDip) / awaited.DisplayHeight)
            : _position.PendingPage is null && (!_goesToCurrentPage || _position.ReadingPage == _view.CurrentPage) ? _position.IntraPageFraction()
            : 0;
        _goesToCurrentPage = false;
        // A shorter page list moves the scroll position, which must not become the page the reader is on.
        var page = _view.CurrentPage;
        _position.Await(page);
        LayOut(slots);
        _view.UpdateLayout();
        _position.GoTo(page, fraction);
    }

    internal void ClearContinuous()
    {
        ReleaseSlotComposites(_layout.Slots);
        _layout.Only?.ClearComposite();
        _view.Turn.Await(null);
        _view.Viewer.SetError(null);
        if (_view.ContinuousItems != null) _view.ContinuousItems.ItemsSource = null;
        _layout.Clear();
        _placement.SizeList();
        _view.Turn.ReportLoading();
        // The next document must not start from this one's scroll position: the page it is on is read
        // back from the offset, before the scroll to its own page has run (#2678).
        _position.ScrollToStart();
        _view.RefreshContinuousByteMirrors();
    }

    // Clear every slot's composite; each slot disposes it once its binding has
    // moved (PdfPageSlot.ReleaseAfterBindingMoves, #1466).
    private static void ReleaseSlotComposites(IEnumerable<PdfPageSlot>? slots, PdfPageSlot? except = null)
    {
        if (slots == null) return;
        foreach (var slot in slots)
        {
            if (!ReferenceEquals(slot, except))
                slot.ClearComposite();
        }
    }

    // Cancel every in-flight grid-cell render and start a fresh generation. Safe
    // to call repeatedly (detach, document change, cache invalidation) — a queued
    // render observes the cancelled token and bails.
    internal void CancelContinuousCellRenders()
    {
        _view._schedule.BeginNewGeneration();
        // The look-ahead batch is linked to the old document token, so it is
        // already cancelled; drop its plan with it (#1564).
        _view.CancelContinuousLookAhead();
    }

    /// <param name="keepComposites">
    /// What is on screen stays until it is drawn again. By default so where one page shows at a time.
    /// </param>
    internal void InvalidateContinuousCache(bool? keepComposites = null)
    {
        CancelContinuousCellRenders();
        _view.Viewer.SetError(null); // the page is drawn again
        _continuousRenderPassScheduled = false;
        _position.Forget();
        // Clear each slot's composite (released once its binding has moved,
        // #1466) and dispose every cached tile (#1467). The slots themselves are
        // rebuilt by RebuildContinuous. A reload that keeps its slots (#1876)
        // leaves each composite on screen until the new cells replace it, and
        // drops what a rebuilt slot would have started without.
        if ((keepComposites ?? _layout.Only != null) && _layout.Slots != null)
        {
            foreach (var slot in _layout.Slots)
            {
                slot.MarkCompositeStale();
                slot.SelectionRects.Clear();
                // The page shown alone stays on screen until it is drawn again, and so do its inputs: the
                // field being filled in keeps the focus until then.
                if (ReferenceEquals(slot, _layout.Only))
                    slot.FormFieldsBuiltForZoom = double.NaN;
                else
                    ContinuousPageView.ClearContinuousFormFields(slot);
            }
        }
        else
        {
            ReleaseSlotComposites(_layout.Slots);
            _layout.Only?.ClearComposite();
        }
        _view._tiles.Drop();
        _view.DropPreComposedBand();
        _view.RefreshContinuousByteMirrors();
        // Links (#667) and annotations (#1074) share the tile cache's lifetime:
        // an annotation cache that outlived the document would hover notes
        // from the previous file.
        _view.RaiseCachesInvalidated();
        // Selection state is per-document/page; drop the letter cache and any
        // in-flight selection so a document or render change can't reuse stale
        // glyphs (#815). Highlight rects live on the slots and are discarded when
        // the slots are rebuilt.
        _view._selection.ClearCacheAndSelection();

        // #1492: records of another document are dropped, never released —
        // those streams are not this viewer's to touch any more. On the same
        // document (an annotation toggle, a redaction's render-version bump) the
        // records stay: a page's streams only over-approximate what it now
        // reads, which costs at most a re-decode, and dropping them would pin
        // every visited page's samples until that page rendered again.
        if (!ReferenceEquals(_continuousImageSamplesDocument, _view.Document))
        {
            _continuousImageSamples.Clear();
            _drawnPages.Clear();
            _continuousImageSamplesDocument = _view.Document;
        }
    }

    /// <summary>
    /// Merge the image and mask streams one band render of <paramref name="pageNumber"/>
    /// read into its record (#1492), and that it read the page's content. Dropped when the render
    /// belonged to a document the viewer no longer shows.
    /// </summary>
    internal void RecordContinuousImageSamples(
        Excise.Core.Document.PdfDocument renderedDocument,
        int pageNumber,
        IReadOnlyCollection<Excise.Objects.Primitives.PdfStream> streams)
    {
        if (!ReferenceEquals(renderedDocument, _view.Document))
            return;
        if (!ReferenceEquals(_continuousImageSamplesDocument, renderedDocument))
        {
            _continuousImageSamples.Clear();
            _drawnPages.Clear();
            _continuousImageSamplesDocument = renderedDocument;
        }
        _drawnPages.Add(pageNumber);
        _continuousImageSamples.Record(pageNumber, streams);
    }

    /// <summary>
    /// Release the decoded image samples of pages that are no longer realized
    /// (#1492), keeping every stream a realized page or a page with a render in
    /// flight has read. Recomputed from the current state on every call, so
    /// calling it again is harmless.
    /// </summary>
    internal void ReleaseImageSamplesOfUnrealizedPages(IReadOnlySet<int>? realizedPages = null)
    {
        if (ContinuousImageSamplesEmpty || _continuousDetached)
            return;

        if (realizedPages == null)
        {
            var pages = new HashSet<int>();
            if (_view.ContinuousItems != null)
            {
                foreach (var slot in RealizedSlots())
                    pages.Add(slot.PageNumber);
            }
            realizedPages = pages;
        }

        ReleaseDecodedContent(realizedPages);
        if (_view._lookAhead.SamplePages.Count > 0)
        {
            // #1564: the neighbours rendered ahead from here keep theirs too.
            var keep = new HashSet<int>(realizedPages);
            keep.UnionWith(_view._lookAhead.SamplePages);
            realizedPages = keep;
        }
        ReleaseContinuousImageSamples(realizedPages, ViewerMetrics.DecodedSampleReleaseUnrealized);
    }

    /// <summary>
    /// Release the decoded content streams of the drawn pages outside <paramref name="keepPages"/> that have no
    /// render in flight: every page read kept megabytes of them until the document closed. A page rendered
    /// ahead gives them back too; decoding them again is a small part of drawing it. Off the UI thread, because
    /// a release waits for a decode in progress and takes a checksum.
    /// </summary>
    internal void ReleaseDecodedContent(IReadOnlySet<int> keepPages)
    {
        if (_drawnPages.Count == 0 || _view.Document is not { } document || !ReferenceEquals(document, _continuousImageSamplesDocument))
            return;
        var keep = ContinuousImageSampleKeepPages(keepPages, _view._schedule.InFlight);
        var release = _drawnPages.Where(page => !keep.Contains(page) && page <= document.PageCount).ToList();
        _drawnPages.IntersectWith(keep);
        if (release.Count == 0)
            return;
        var work = _view.Viewer.BeginDocumentWork(document);
        _ = Task.Run(() =>
        {
#pragma warning disable CA1031 // memory trim only; the document may have closed
            try
            {
                foreach (var page in release)
                    document.GetPage(page).ReleaseDecodedContentStreams();
            }
            catch { /* reason above */ }
#pragma warning restore CA1031
            finally
            {
                work?.Dispose();
            }
        });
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

        var keep = ContinuousImageSampleKeepPages(keepPages, _view._schedule.InFlight);
        var document = _view.Document;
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
        if (_layout.Slots == null) return;

        _view.Viewer.SetError(null); // the page is drawn again
        var reading = _position.CaptureReading();
        _layout.ApplyZoom(_view.ZoomLevel, LayoutHelper.GetLayoutScale(_view));
        _placement.SizeList();
        if (_view.SelectionEnds() != null)
            _view.DrawContinuousSelectionSpan(); // its rectangles were for the old zoom

        _position.RestoreReading(reading);

        RenderVisibleContinuousTiles();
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

    internal void RefreshContinuousLayout()
    {
        if (_view.Document == null)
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
        var doc = _view.Document;
        var slots = _layout.Slots;
        if (doc == null || !ReferenceEquals(requested, doc)
            || slots == null || slots.Count != doc.PageCount)
            return false;
        for (int i = 0; i < slots.Count; i++)
        {
            var page = _view._state.ShownPage(doc, i + 1);
            if (slots[i].WidthPt != page.VisualWidth || slots[i].HeightPt != page.VisualHeight
                || slots[i].Rotation != page.Rotation)
                return false;
        }
        return true;
    }

    private bool _spreadChanged;

    /// <summary>
    /// The page layout across changed (#2313): the same pages and pictures, at the place the reader is at. Done after
    /// the current dispatcher job, because the change can come from a layout, such as a window that became too
    /// narrow for two pages, and Avalonia cannot take another page list during one (#2936).
    /// </summary>
    internal void OnPageSpreadChanged()
    {
        if (_spreadChanged || _layout.Slots == null || _layout.Only != null || _view.ContinuousItems == null)
            return;
        _spreadChanged = true;
        Dispatcher.UIThread.Post(() =>
        {
            // A document or view mode that changed meanwhile was laid out with the new spread already.
            if (_spreadChanged && _layout.Only == null)
                OnViewModeChanged();
            _spreadChanged = false;
        }, DispatcherPriority.Render);
    }

    /// <summary>
    /// The slots whose containers are realized: the slot items themselves, or both pages of
    /// each realized two-page row (#2313).
    /// </summary>
    internal IEnumerable<PdfPageSlot> RealizedSlots()
    {
        if (_view.ContinuousItems == null)
            yield break;
        foreach (var container in _view.ContinuousItems.GetRealizedContainers())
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
    internal bool IsSlotRealized(PdfPageSlot slot) =>
        _view.ContinuousItems?.ContainerFromItem(slot.Row is { } row ? row : (object)slot) != null;

    /// <summary>
    /// The page's left edge in the page list's coordinates, for the tile coverage: its row's
    /// centred position plus the page's place in the row (#2313).
    /// </summary>
    internal double SlotLeftInItems(PdfPageSlot slot)
    {
        if (_view.ContinuousItems == null)
            return 0;
        // The page list is as wide as the one page it shows.
        if (_layout.Only is { } only && !ReferenceEquals(slot, only))
            return 0;
        return Math.Max(0, (_view.ContinuousItems.Bounds.Width - slot.RowWidthDip) / 2) + slot.RowOffsetDip;
    }

    // ---- Scroll <-> CurrentPage sync -----------------------------------

    private void OnContinuousScrolled()
    {
        if (_view.ContinuousScrollViewer == null || _layout.Slots == null)
            return;
        if (_position.KeepHeldLeft())
            return; // that scrolled, and came through here

        _recomposeFromCacheOnLayout = true;

        // Null while a programmatic jump is in flight and hasn't landed: the offset is then the
        // STALE one, and deriving CurrentPage from it would undo the navigation the user just
        // asked for.
        //
        // The reader's page (#2438), the same page MostVisiblePage gives the "current
        // page" commands, so the status bar's page box and those commands agree. The reading position across a rebuild is kept as this
        // page plus a fraction that may be negative (its top below the viewport's top).
        if (_position.ReadingPage is { } reading && reading != _view.CurrentPage)
        {
            // The viewer writes CurrentPage, marked scroll-driven so
            // OnCurrentPageChanged doesn't scroll back (feedback loop).
            _view.RaiseAnchorPageChanged(reading);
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
        _layout.Measured();   // #2393: the new slot sizes are measured
        _placement.PlaceRowsInView();
        if (_layout.Scale != LayoutHelper.GetLayoutScale(_view))
            Dispatcher.UIThread.Post(ApplyContinuousZoom, DispatcherPriority.Loaded);
        _position.OnLayoutPass();
        if (!_recomposeFromCacheOnLayout)
            return;
        _recomposeFromCacheOnLayout = false;
        if (_continuousDetached || _view.ContinuousItems == null
            || _position.PendingPage is not null)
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
        if (_continuousDetached || _view.ContinuousItems == null || _continuousRenderPassScheduled || _deferTileRenders)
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

    private void RenderVisibleContinuousTilesNowCore() => _view.RunVisibleTilePass();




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
    internal void RecomposeSlot(PdfPageSlot slot)
    {
        // Called from fire-and-forget cell renders too; must never throw (a
        // disposed document during teardown would otherwise surface unobserved).
#pragma warning disable CA1031 // UI boundary: called from fire-and-forget renders, must never throw
        try
        {
            RecomposeSlotCore(slot);
            _view.Turn.ReportLoading();
        }
        catch { /* reason above: must never throw */ }
#pragma warning restore CA1031
    }

    private void RecomposeSlotCore(PdfPageSlot slot)
    {
        if (_continuousDetached || _view.ContinuousScrollViewer == null || _view._schedule.DocumentCancelled) return;
        var doc = _view.Document;
        if (doc == null || slot.PageNumber < 1 || slot.PageNumber > doc.PageCount || !IsOfThisList(slot)) return;

        // #1466: only a realized page may hold a composite. A cell render can
        // finish after its page's container was recycled (a page jump realizes
        // the destination only); publishing then would leave a composite that
        // nothing releases until the next render pass.
        if (!IsSlotRealized(slot))
        {
            if (ReferenceEquals(slot, _view.Turn.Awaited))
            {
                _view.Turn.ShowIfDrawn();
                return;
            }
            slot.ClearComposite();
            _view.RefreshContinuousByteMirrors();
            // #1492: and its decoded image samples, unless a render of it is
            // still in flight (the render's finally re-checks once it lands).
            ReleaseImageSamplesOfUnrealizedPages();
            return;
        }

        var viewport = _view.ContinuousScrollViewer.Viewport;
        var offset = _view.ContinuousScrollViewer.Offset;
        if (viewport.Width <= 0 || viewport.Height <= 0 || _view.ZoomLevel <= 0) return;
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
        if (_view.GatherBand(slot, cells, dpi, pxPerDip, mayBeMissing) is not { } band)
            return; // incomplete — leave the previous composite up
        var parts = band.Parts;
        int missing = band.Missing;
        double bandX = band.X, bandY = band.Y, bandW = band.W, bandH = band.H;

        // Before the skip: a render may have settled what a picture already shown is (#2615).
        slot.PhotoAreas = _view._viewer.Photos.On(_view._state.ShownPage(doc, slot.PageNumber), dpi);

        // Skip if this exact band (origin + extent + zoom/dpi) is already composited,
        // with as many of its cells as it has now.
        var compositeKey = band.Key;
        if (slot.Bitmap != null && slot.CompositeKey.Equals(compositeKey)
            && Math.Abs(slot.TileDisplayWidth - bandW) < 0.5
            && Math.Abs(slot.TileDisplayHeight - bandH) < 0.5
            && slot.CompositeMissingCells == missing)
            return;

        // A tool's bar takes a strip of the view and gives it back: the picture shown still holds all of the
        // band, and at most a row and a column more.
        if (SlotCompositeIsCurrent(slot, dpi) && !slot.CompositeIsPartial && CompositeHolds(slot, bandX, bandY, bandW, bandH))
            return;

        // #2517: render-ahead may already have composed this band while idle.
        var composite = _view.TakePreComposedBand(band) ?? ContinuousBandCompose.ComposeBand(band);
        if (composite == null) return;
        int totalW = composite.PixelSize.Width, totalH = composite.PixelSize.Height;

        slot.SetComposite(composite, compositeKey, bandX, bandY, bandW, bandH, missing);
        if (slot.FieldsAwaitDrawing)
        {
            slot.FieldsAwaitDrawing = false;
            FormFieldInputFactory.PageDrawnAgain(slot.FormFieldControls);
        }
        ViewerMetrics.RecordComposite(ContinuousTileByteSize(totalW, totalH), dpi);
        _view.RefreshContinuousByteMirrors();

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
        Trace($"Composite page={slot.PageNumber} band={bandX:F0},{bandY:F0} {bandW:F0}x{bandH:F0} px={totalW}x{totalH} cells={parts.Length} dpi={dpi} zoom={_view.ZoomLevel:F3} bandUpperBoundBytes={bandUpperBoundBytes}");
        if (overBound)
        {
            int composites = 0;
            if (_layout.Slots != null)
                foreach (var s in _layout.Slots)
                    if (s.Bitmap != null) composites++;
            Trace($"WARNING composite bytes over bound (#{ContinuousCompositeOverBoundCount}): residentBytes={residentBytes} " +
                  $"bound={bound} zoom={_view.ZoomLevel:F3} dpi={dpi} pagesWithComposite={composites} " +
                  $"page={slot.PageNumber} bandUpperBoundBytes={bandUpperBoundBytes} (#1466)");
        }
    }

    private static bool CompositeHolds(PdfPageSlot slot, double x, double y, double width, double height) =>
        slot.TileDisplayX < x + 0.5 && slot.TileDisplayX + slot.TileDisplayWidth > x + width - 0.5
        && slot.TileDisplayY < y + 0.5 && slot.TileDisplayY + slot.TileDisplayHeight > y + height - 0.5
        && slot.TileDisplayWidth < width + ContinuousTileQuantumDip + 0.5
        && slot.TileDisplayHeight < height + ContinuousTileQuantumDip + 0.5;

    /// <summary>
    /// Whether <paramref name="slot"/> shows a composite rendered at
    /// <paramref name="dpi"/> for its current page size: false at a new zoom,
    /// before first paint and after <see cref="PdfPageSlot.MarkCompositeStale"/>.
    /// </summary>
    internal static bool SlotCompositeIsCurrent(PdfPageSlot slot, int dpi) =>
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
    internal static bool SlotShowsAnotherZoom(PdfPageSlot slot, int dpi) =>
        slot.Bitmap != null && slot.CompositeKey.Dpi != 0 && !SlotCompositeIsCurrent(slot, dpi);

    /// <summary>The keys of the page's cells that intersect the viewport, without overscan (#2359).</summary>
    internal HashSet<ContinuousTileKey> VisibleCellKeys(PdfPageSlot slot, Vector offset, Size viewport, int dpi)
    {
        var keys = new HashSet<ContinuousTileKey>();
        foreach (var cell in RequiredTileCells(slot.DisplayWidth, slot.DisplayHeight, slot.TopDip,
                     offset, viewport, ContinuousTileQuantumDip, 0, SlotLeftInItems(slot)))
            keys.Add(CellKey(slot.PageNumber, dpi, slot.DisplayWidth, slot.DisplayHeight, cell));
        return keys;
    }

    internal bool AddToContinuousCache(ContinuousTileKey key, WriteableBitmap bmp, bool lookAhead = false) =>
        _view._tiles.Add(key, bmp, lookAhead);

    internal long ContinuousCacheResidentBytes() => _view._tiles.ResidentBytes();


    /// <summary>
    /// Resident bytes of the page composites the slots currently show (#1466) —
    /// the second half of the continuous view's bitmap memory, next to
    /// <see cref="ContinuousCacheResidentBytes"/> for tiles. Composites already
    /// replaced and awaiting release are not counted. Internal for tests.
    /// </summary>
    internal long ContinuousCompositeResidentBytes()
    {
        if (_layout.Slots == null) return 0;
        long total = 0;
        foreach (var slot in _layout.Slots)
        {
            if (slot.Bitmap is { } composite)
                total += ContinuousTileByteSize(composite.PixelSize.Width, composite.PixelSize.Height);
        }
        return total;
    }

}
