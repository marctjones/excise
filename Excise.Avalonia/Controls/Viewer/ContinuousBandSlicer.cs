using System;
using System.Collections.Generic;
using SkiaSharp;
using static Excise.Avalonia.Controls.PdfViewerControl;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Cuts one band bitmap into its grid cells and stores each tile (#855, #2855).
/// The tile store owns the cache; this type only slices.
/// </summary>
internal sealed class ContinuousBandSlicer
{
    private readonly ContinuousTileStore _tiles;

    internal ContinuousBandSlicer(ContinuousTileStore tiles) => _tiles = tiles;

    /// <summary>
    /// Cuts the band bitmap into its constituent grid cells and caches each under
    /// its own key. Offsets are cumulative sums of the per-cell pixel
    /// extents — identical to <see cref="ComputeMosaic"/>'s layout — so slicing and
    /// re-compositing round-trips the band exactly. Returns how many cells were
    /// cached; 0 means the band did not match the expected geometry and the caller
    /// should leave the cells to be rendered individually next pass.
    /// </summary>
    internal int SliceBandIntoCells(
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
