using System.Collections.Generic;
using System.Linq;
using Avalonia;
using static Excise.Avalonia.Controls.PdfViewerControl;
using Excise.Core.Document;

namespace Excise.Avalonia.Controls;

/// <summary>
/// One pass over the realized continuous pages: required cells, release of unrealized work,
/// then schedule missing tiles and recompose (#1466, #1492, #2359, #2855).
/// </summary>
internal sealed class ContinuousVisibleTilePass
{
    private readonly ContinuousPageView _view;

    internal ContinuousVisibleTilePass(ContinuousPageView view) => _view = view;

    internal void Run()
    {
        if (_view.Detached || _view.ContinuousItems == null || _view.ContinuousScrollViewer == null) return;

        var viewport = _view.ContinuousScrollViewer.Viewport;
        var offset = _view.ContinuousScrollViewer.Offset;
        if (viewport.Width <= 0 || viewport.Height <= 0 || _view.ZoomLevel <= 0) return;
        var doc = _view.Document;
        if (doc == null) return;
        int dpi = _view.ContinuousRenderDpi;

        var (perSlot, required, realized) = CollectRequired(doc, offset, viewport, dpi);
        _view.Schedule.SetRequired(required);
        if (_view.ShownAlone is { } alone)
            _view.Schedule.CancelRendersOfOtherPages(alone.PageNumber, _view.Turn.Awaited?.PageNumber);
        _view.LookAhead.OnRequiredKeysChanged(required, offset, viewport, dpi);
        ReleaseUnrealized(realized);
        ScheduleAndRecompose(perSlot, offset, viewport, dpi);
        _view.Turn.ReportLoading();
    }

    private (List<(PdfPageSlot Slot, List<(GridCell Cell, ContinuousTileKey Key)> Cells)> PerSlot,
        HashSet<ContinuousTileKey> Required,
        HashSet<PdfPageSlot> Realized) CollectRequired(
        Excise.Core.Document.PdfDocument doc, Vector offset, Size viewport, int dpi)
    {
        // Pass 1: compute the required grid cells for every realized page, and for one being turned to, and the
        // union of their keys, so a queued cell render can tell whether it is
        // still needed after it clears the concurrency gate.
        var perSlot = new List<(PdfPageSlot Slot, List<(GridCell Cell, ContinuousTileKey Key)> Cells)>();
        var required = new HashSet<ContinuousTileKey>();
        var realized = new HashSet<PdfPageSlot>(ReferenceEqualityComparer.Instance);

        IEnumerable<PdfPageSlot> slots = _view.RealizedSlots();
        if (_view.Turn.Awaited is { } awaited)
            slots = slots.Append(awaited);
        foreach (var slot in slots)
        {
            realized.Add(slot);
            if (slot.PageNumber < 1 || slot.PageNumber > doc.PageCount || !_view.Pipeline.IsOfThisList(slot)) continue;
            _view.SyncRealizedSlotOverlays(slot);

            var cells = RequiredTileCells(
                slot.DisplayWidth, slot.DisplayHeight, slot.TopDip,
                ReferenceEquals(slot, _view.Turn.Awaited) ? _view.Turn.OffsetOnAwaited() : offset,
                viewport, ContinuousTileQuantumDip, ContinuousTileOverscanDip, _view.SlotLeftInItems(slot));

            var keyed = new List<(GridCell, ContinuousTileKey)>(cells.Count);
            foreach (var cell in cells)
            {
                var key = CellKey(slot.PageNumber, dpi, slot.DisplayWidth, slot.DisplayHeight, cell);
                keyed.Add((cell, key));
                required.Add(key);
            }
            perSlot.Add((slot, keyed));
        }

        return (perSlot, required, realized);
    }

    private void ReleaseUnrealized(HashSet<PdfPageSlot> realized)
    {
        // #1466: only a realized page may hold a composite. Container recycling
        // cannot release it (see OnContinuousContainerClearing), so the pass
        // enforces it: jumping pages, which realizes one page at a time, kept
        // every composite it ever published. Runs before pass 2 publishes, so the
        // bound check after each publish counts realized pages only.
        if (_view.Slots != null)
        {
            foreach (var slot in _view.Slots)
            {
                if (slot.Bitmap != null && !realized.Contains(slot))
                    slot.ClearComposite();
                if (slot.FormFieldControls.Count > 0 && !realized.Contains(slot)
                    && !slot.FormFieldControls.Any(c => c.IsKeyboardFocusWithin))
                    ContinuousPageView.ClearContinuousFormFields(slot);
            }
            _view.RefreshContinuousByteMirrors();
        }

        // #1492: the same bound for decoded image samples. A page that is no
        // longer realized gives back the samples only it read.
        if (!_view.ContinuousImageSamplesEmpty)
        {
            var realizedPages = new HashSet<int>();
            foreach (var slot in realized)
                realizedPages.Add(slot.PageNumber);
            _view.ReleaseImageSamplesOfUnrealizedPages(realizedPages);
        }
    }

    private void ScheduleAndRecompose(
        List<(PdfPageSlot Slot, List<(GridCell Cell, ContinuousTileKey Key)> Cells)> perSlot,
        Vector offset, Size viewport, int dpi)
    {
        // Pass 2: schedule renders for cells not yet cached, then (re)composite the
        // page from its cached cells. RecomposeSlot only swaps in a new band bitmap
        // once every covering cell is available, so the previous composite (which
        // covers the old band + overscan) stays on screen during a scroll until the
        // new one is ready — no blank strip (#848), and one bitmap means no seams.
        bool anyPending = false;
        foreach (var (slot, cells) in perSlot)
        {
            var pending = PendingCells(slot, cells, offset, viewport, dpi, out var restAfter);
            if (pending.Count > 0)
            {
                anyPending = true;
                _ = _view.Cells.RenderAsync(slot, pending, renderRestAfter: restAfter);
            }
            _view.RecomposeSlot(slot);
        }

        // #1564: the bands are complete (or waiting only on renders already in
        // flight, whose completion re-asks). Render the next turn's page ahead.
        if (!anyPending)
            _view.MaybeScheduleContinuousLookAhead();
    }

    private List<(GridCell Cell, ContinuousTileKey Key)> PendingCells(
        PdfPageSlot slot,
        List<(GridCell Cell, ContinuousTileKey Key)> cells,
        Vector offset, Size viewport, int dpi, out bool restAfter)
    {
        // #855: schedule the page's missing cells as ONE batch. A cell render
        // costs a WHOLE-page content-stream execution (RenderOptions.ClipRect
        // only shrinks the output bitmap and sets a canvas clip — every
        // operator still runs), so scheduling them individually made first
        // paint cost cells x full-page-render: 20 renders of the same page for
        // a 1280x900 window. See RenderContinuousCellsAsync.
        restAfter = false;
        var pending = new List<(GridCell Cell, ContinuousTileKey Key)>();
        foreach (var (cell, key) in cells)
        {
            if (_view.Tiles.TryGet(key, out var c) && c != null) continue;
            if (_view.Schedule.InFlight.Contains(key))
            {
                _view.Schedule.CoalescedRequestCount++;
                continue;
            }
            pending.Add((cell, key));
        }
        // #2359: after a zoom step the page renders the cells in the
        // viewport first and the overscan after: the reader waits only for
        // the viewport, and the pixels of the old zoom stay up meanwhile.
        if (pending.Count > 0 && ContinuousPageView.SlotShowsAnotherZoom(slot, dpi))
        {
            var visible = _view.VisibleCellKeys(slot, offset, viewport, dpi);
            var first = pending.FindAll(e => visible.Contains(e.Key));
            if (first.Count > 0 && first.Count < pending.Count)
            {
                pending = first;
                restAfter = true;
            }
        }
        return pending;
    }
}
