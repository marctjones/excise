using System;
using System.Collections.Generic;
using SkiaSharp;
using static Excise.Avalonia.Controls.PdfViewerControl;
using Excise.Core.Document;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Claims the missing cells of one continuous band and measures the clip that
/// covers them (#855, #2855). The schedule owns the claims; this type only
/// asks for them and turns the claimed cells into one band.
/// </summary>
internal sealed class ContinuousBandClaim
{
    internal readonly record struct Result(
        Excise.Core.Document.PdfPage Page,
        SKRect Clip,
        double BandXDip,
        double BandYDip,
        double PxPerDip,
        int PageNumber,
        int Dpi,
        double Zoom,
        double ExactDpi);

    private readonly ContinuousPageView _view;
    private readonly ContinuousTileStore _tiles;
    private readonly ContinuousRenderSchedule _schedule;

    internal ContinuousBandClaim(
        ContinuousPageView view, ContinuousTileStore tiles, ContinuousRenderSchedule schedule)
    {
        _view = view;
        _tiles = tiles;
        _schedule = schedule;
    }

    internal bool TryClaim(
        PdfPageSlot slot,
        List<(GridCell Cell, ContinuousTileKey Key)> batch,
        bool lookAhead,
        List<(GridCell Cell, ContinuousTileKey Key)> claimed,
        out Result result)
    {
        result = default;
        var doc = _view.Document;
        double zoom = _view.ZoomLevel;
        int pageNumber = slot.PageNumber;
        int dpi = batch[0].Key.Dpi;
        double exactDpi = _view.ContinuousExactDpi;
        double pxPerDip = exactDpi / (96.0 * zoom);

        _schedule.Claim(batch, lookAhead, _tiles, claimed);
        if (claimed.Count == 0)
            return false;

        // Bounding box of the claimed cells, in page-local DIPs. The cells of
        // one pass form a rectangular block, so this is normally exactly their
        // union; when earlier cells are already cached it can cover a little
        // more, which costs nothing — it is one render either way.
        double bandXDip = double.MaxValue, bandYDip = double.MaxValue;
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

        var page = _view.ShownPage(doc!, pageNumber);
        // The band is mapped to a content-space clip by the same
        // (rotation-aware) helper a single cell uses — a batch of one is
        // byte-for-byte the render the per-cell path used to issue.
        var bandCell = new GridCell(
            claimed[0].Cell.Col, claimed[0].Cell.Row,
            bandXDip, bandYDip, bandRight - bandXDip, bandBottom - bandYDip);
        var clip = CellToRequest(bandCell, zoom, page).ClipRect;
        result = new Result(page, clip, bandXDip, bandYDip, pxPerDip, pageNumber, dpi, zoom, exactDpi);
        return true;
    }
}
