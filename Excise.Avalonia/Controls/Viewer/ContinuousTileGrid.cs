using System;
using System.Collections.Generic;
using Avalonia;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Rendering;
using SkiaSharp;

namespace Excise.Avalonia.Controls;

/// <summary>Content-addressed tile grid math for the continuous view (#848).</summary>
internal static class ContinuousTileGrid
{
    internal static IReadOnlyList<PdfViewerControl.GridCell> RequiredTileCells(
        double pageWidthDip, double pageHeightDip, double pageTopDip,
        Vector viewportOffset, Size viewport,
        int quantumDip, int overscanDip, double pageLeftDip = 0)
    {
        var cells = new List<PdfViewerControl.GridCell>();
        if (pageWidthDip <= 0 || pageHeightDip <= 0 ||
            viewport.Width <= 0 || viewport.Height <= 0 || quantumDip <= 0)
            return cells;

        double visibleLeft = Math.Clamp(viewportOffset.X - pageLeftDip, 0, pageWidthDip);
        double visibleTop = Math.Clamp(viewportOffset.Y - pageTopDip, 0, pageHeightDip);
        double visibleRight = Math.Clamp(viewportOffset.X + viewport.Width - pageLeftDip, 0, pageWidthDip);
        double visibleBottom = Math.Clamp(viewportOffset.Y + viewport.Height - pageTopDip, 0, pageHeightDip);

        if (visibleRight <= visibleLeft || visibleBottom <= visibleTop)
            return cells;

        double exLeft = Math.Max(0, visibleLeft - overscanDip);
        double exTop = Math.Max(0, visibleTop - overscanDip);
        double exRight = Math.Min(pageWidthDip, visibleRight + overscanDip);
        double exBottom = Math.Min(pageHeightDip, visibleBottom + overscanDip);

        int colStart = (int)Math.Floor(exLeft / quantumDip);
        int colEnd = (int)Math.Ceiling(exRight / quantumDip);
        int rowStart = (int)Math.Floor(exTop / quantumDip);
        int rowEnd = (int)Math.Ceiling(exBottom / quantumDip);

        for (int row = rowStart; row < rowEnd; row++)
        {
            double cellY = row * (double)quantumDip;
            double cellBottom = Math.Min(cellY + quantumDip, pageHeightDip);
            double cellH = cellBottom - cellY;
            if (cellH <= 0) continue;

            for (int col = colStart; col < colEnd; col++)
            {
                double cellX = col * (double)quantumDip;
                double cellRight = Math.Min(cellX + quantumDip, pageWidthDip);
                double cellW = cellRight - cellX;
                if (cellW <= 0) continue;

                cells.Add(new PdfViewerControl.GridCell(col, row, cellX, cellY, cellW, cellH));
            }
        }

        return cells;
    }

    internal static PdfViewerControl.ContinuousTileKey CellKey(
        int page, int dpi, double pageWidthDip, double pageHeightDip, PdfViewerControl.GridCell cell) =>
        new(page, dpi,
            (int)Math.Round(pageWidthDip), (int)Math.Round(pageHeightDip),
            cell.Col, cell.Row);

    internal static PdfViewerControl.ContinuousTileRequest CellToRequest(
        PdfViewerControl.GridCell cell, double zoom, PdfPage page)
    {
        double dipPerPoint = PdfViewerControl.PointsToDip * zoom;
        var band = PdfCoordinateMapper.ToContentPoints(page, PdfPageRect.VisualPoints(
            page.PageNumber,
            cell.XDip / dipPerPoint,
            cell.YDip / dipPerPoint,
            cell.WidthDip / dipPerPoint,
            cell.HeightDip / dipPerPoint));
        var visible = page.EffectiveCropBox;
        var clip = new SKRect(
            (float)Math.Max(band.X, visible.Left),
            (float)Math.Max(band.Y, visible.Bottom),
            (float)Math.Min(band.Right, visible.Right),
            (float)Math.Min(band.Y2, visible.Top));

        return new PdfViewerControl.ContinuousTileRequest(
            clip,
            (int)Math.Floor(cell.XDip),
            (int)Math.Floor(cell.YDip),
            Math.Max(1, (int)Math.Ceiling(cell.WidthDip)),
            Math.Max(1, (int)Math.Ceiling(cell.HeightDip)));
    }

    internal static bool SlotIntersectsViewport(PdfPageSlot slot, Vector offset, Size viewport) =>
        RequiredTileCells(slot.DisplayWidth, slot.DisplayHeight, slot.TopDip,
            offset, viewport, PdfViewerControl.ContinuousTileQuantumDip, PdfViewerControl.ContinuousTileOverscanDip).Count > 0;
}
