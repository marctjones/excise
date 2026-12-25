using System;
using System.Collections.Generic;
using global::Avalonia;
using global::Avalonia.Media.Imaging;
using global::Avalonia.Platform;

using static Excise.Avalonia.Controls.PdfViewerControl;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Composing a page's band from its cached cells, and composing the next page's
/// band while idle so a page turn only swaps in a finished bitmap (#2517).
/// </summary>
/// <remarks>
/// A page turn onto a page that render-ahead (#1564) filled renders nothing, but
/// it still allocated and filled the page's composite on the UI thread before the
/// frame that shows it: on Linux at 1x about 2.5 ms to allocate and 1.5 ms to copy
/// 1.2 megapixels, four times the pixels on a 2x display. Once render-ahead is
/// idle, the next page's band is composed at the offset a turn lands on, from
/// the same cached cells by the same copy, so the turn's composite is the same
/// pixels made earlier. Cost: one page composite held beside its tiles (about
/// 11 MiB at fit-width on a 2x display), dropped when the reader moves elsewhere,
/// on any trim, and with the document.
/// </remarks>
internal sealed partial class ContinuousPageView
{
    /// <summary>
    /// A page's band as gathered from the cache: each cell with its bitmap (null
    /// for an overscan cell allowed to be missing), its content pixel size, and
    /// the band's composite key and page-local DIP rectangle.
    /// </summary>
    private sealed record BandParts(
        int PageNumber,
        (GridCell Cell, WriteableBitmap? Bmp, int PxW, int PxH)[] Parts,
        ContinuousTileKey Key, double X, double Y, double W, double H, int Missing);

    /// <summary>
    /// Gather the cached bitmap of every cell in <paramref name="cells"/>, or null
    /// when one is missing that <paramref name="mayBeMissing"/> does not allow.
    /// Each cell is laid out by its place on the page
    /// (<see cref="ContinuousCellPixelExtent"/>), so cells of different renders
    /// abut; what one render shifts by is under a pixel and does not add up.
    /// </summary>
    private BandParts? GatherBand(PdfPageSlot slot, IReadOnlyList<GridCell> cells, int dpi, double pxPerDip,
        Func<ContinuousTileKey, bool>? mayBeMissing)
    {
        var parts = new (GridCell Cell, WriteableBitmap? Bmp, int PxW, int PxH)[cells.Count];
        int minCol = int.MaxValue, minRow = int.MaxValue, missing = 0;
        double bandX = double.MaxValue, bandY = double.MaxValue, bandRight = 0, bandBottom = 0;
        for (int i = 0; i < cells.Count; i++)
        {
            var cell = cells[i];
            var key = CellKey(slot.PageNumber, dpi, slot.DisplayWidth, slot.DisplayHeight, cell);
            var bmp = PeekContinuousCached(key);
            int pxW = ContinuousCellPixelExtent(cell.XDip, cell.WidthDip, pxPerDip);
            int pxH = ContinuousCellPixelExtent(cell.YDip, cell.HeightDip, pxPerDip);
            if (bmp == null)
            {
                if (mayBeMissing == null || !mayBeMissing(key)) return null;
                missing++;
            }
            else
            {
                pxW = Math.Min(bmp.PixelSize.Width, pxW);
                pxH = Math.Min(bmp.PixelSize.Height, pxH);
            }
            parts[i] = (cell, bmp, pxW, pxH);
            minCol = Math.Min(minCol, cell.Col);
            minRow = Math.Min(minRow, cell.Row);
            bandX = Math.Min(bandX, cell.XDip);
            bandY = Math.Min(bandY, cell.YDip);
            bandRight = Math.Max(bandRight, cell.XDip + cell.WidthDip);
            bandBottom = Math.Max(bandBottom, cell.YDip + cell.HeightDip);
        }
        var compositeKey = new ContinuousTileKey(slot.PageNumber, dpi,
            (int)Math.Round(slot.DisplayWidth), (int)Math.Round(slot.DisplayHeight), minCol, minRow);
        // Shown at the size of its own pixels, from the pixel it starts at: shown at the cells' size, which may
        // end inside a pixel, the picture is stretched by a part of one, which softens the text and costs time (#2751).
        double left = PagePixelAt(bandX, pxPerDip), top = PagePixelAt(bandY, pxPerDip);
        return new BandParts(slot.PageNumber, parts, compositeKey,
            left / pxPerDip, top / pxPerDip,
            (PagePixelAt(bandRight, pxPerDip) - left) / pxPerDip, (PagePixelAt(bandBottom, pxPerDip) - top) / pxPerDip,
            missing);
    }

    /// <summary>
    /// The cells blitted edge-to-edge at integer pixel offsets into one new
    /// bitmap, which the caller owns; null for an empty band.
    /// </summary>
    private static WriteableBitmap? ComposeBand(BandParts band)
    {
        var (totalW, totalH, offsets) = ComputeMosaic(
            System.Linq.Enumerable.Select(band.Parts, p => (p.Cell.Col, p.Cell.Row, p.PxW, p.PxH)));
        if (totalW <= 0 || totalH <= 0) return null;

        var composite = new WriteableBitmap(new PixelSize(totalW, totalH),
            new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var dst = composite.Lock())
        {
            foreach (var (cell, bmp, pxW, pxH) in band.Parts)
            {
                if (bmp == null) continue;
                var (x, y) = offsets[(cell.Col, cell.Row)];
                BlitCell(dst, bmp, x, y, pxW, pxH);
            }
        }
        return composite;
    }

    // The next page's band, composed while idle (#2517). Never bound to an
    // Image until a turn takes it, so it is disposed directly when dropped.
    private BandParts? _preComposedBand;
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2213:Disposable fields should be disposed",
        Justification = "Disposed by DropPreComposedBand, which teardown, trims and the reader moving call.")]
    private WriteableBitmap? _preComposedBitmap;

    internal int PreComposedTakenCount { get; private set; }
    internal int PreComposedBuiltCount { get; private set; }

    /// <summary>The bytes the idle composite holds (0 when none).</summary>
    internal long PreComposedBytes => _preComposedBitmap is { } b
        ? ContinuousTileByteSize(b.PixelSize.Width, b.PixelSize.Height) : 0;

    /// <summary>
    /// Render-ahead is idle at this position: compose the band a turn to the next
    /// page would show, if every cell of it is cached. Cheap to call again: a
    /// band already composed from the same cells is kept.
    /// </summary>
    private void PreComposeNextPage(Vector offset, Size viewport, int dpi)
    {
        if (!_renderAheadEnabled || _continuousSlots == null || ContinuousScrollViewer == null || Document is not { } doc)
            return;
        int target = CurrentPage + 1;
        if (target < 1 || target > _continuousSlots.Count || target > doc.PageCount)
            return;
        var slot = _continuousSlots[target - 1];
        var predicted = PredictedContinuousOffset(_continuousSlots, target, offset, viewport,
            ContinuousScrollViewer.Extent.Height);
        var cells = RequiredTileCells(slot.DisplayWidth, slot.DisplayHeight, slot.TopDip,
            predicted, viewport, ContinuousTileQuantumDip, ContinuousTileOverscanDip, SlotLeftInItems(slot));
        if (cells.Count == 0)
            return;
        if (GatherBand(slot, cells, dpi, ContinuousPxPerDip, mayBeMissing: null) is not { } band)
            return;
        if (_preComposedBand != null && SameBand(_preComposedBand, band))
            return;
        DropPreComposedBand();
        _preComposedBitmap = ComposeBand(band);
        if (_preComposedBitmap is not { } bitmap)
            return;
        _preComposedBand = band;
        PreComposedBuiltCount++;
        Trace($"PreCompose page={target} px={bitmap.PixelSize.Width}x{bitmap.PixelSize.Height}");
    }

    /// <summary>
    /// The idle composite of <paramref name="band"/>, handed over to the caller,
    /// when it was composed from exactly these cached bitmaps; otherwise null.
    /// </summary>
    private WriteableBitmap? TakePreComposedBand(BandParts band)
    {
        if (_preComposedBand is not { } pre || _preComposedBitmap is not { } bitmap || !SameBand(pre, band))
            return null;
        _preComposedBand = null;
        _preComposedBitmap = null;
        PreComposedTakenCount++;
        return bitmap;
    }

    /// <summary>
    /// Same page, key, geometry and the very same cell bitmaps: an evicted or
    /// re-rendered cell is a new bitmap, so a stale composite never matches.
    /// </summary>
    private static bool SameBand(BandParts a, BandParts b)
    {
        if (a.PageNumber != b.PageNumber || !a.Key.Equals(b.Key) || a.Missing != 0 || b.Missing != 0
            || a.Parts.Length != b.Parts.Length
            || Math.Abs(a.X - b.X) >= 0.5 || Math.Abs(a.Y - b.Y) >= 0.5
            || Math.Abs(a.W - b.W) >= 0.5 || Math.Abs(a.H - b.H) >= 0.5)
            return false;
        for (int i = 0; i < a.Parts.Length; i++)
        {
            var (ca, ba, wa, ha) = a.Parts[i];
            var (cb, bb, wb, hb) = b.Parts[i];
            if (!ReferenceEquals(ba, bb) || wa != wb || ha != hb || ca.Col != cb.Col || ca.Row != cb.Row)
                return false;
        }
        return true;
    }

    /// <summary>Release the idle composite, if any.</summary>
    private void DropPreComposedBand()
    {
        _preComposedBand = null;
        var bitmap = _preComposedBitmap;
        _preComposedBitmap = null;
        bitmap?.Dispose();
    }
}
