using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Media.Imaging;

namespace Excise.Avalonia.Controls;

/// <summary>Pure continuous-view layout, DPI and mosaic math shared with the tests.</summary>
internal static class ContinuousViewMath
{
    internal static int EffectiveContinuousDpi(int baseDpi, double zoom, int maxDpi, double renderScaling) =>
        (int)Math.Round(ExactContinuousDpi(baseDpi, zoom, maxDpi, renderScaling));

    internal static double ExactContinuousDpi(int baseDpi, double zoom, int maxDpi, double renderScaling)
    {
        double dpr = Math.Clamp(renderScaling <= 0 ? 1.0 : renderScaling, 1.0, 4.0);
        return Math.Clamp(baseDpi * zoom * dpr, PdfViewerControl.MinContinuousDpi, maxDpi * dpr);
    }

    internal static HashSet<int> ContinuousImageSampleKeepPages(
        IEnumerable<int> pages, IEnumerable<PdfViewerControl.ContinuousTileKey> inFlight)
    {
        var keep = new HashSet<int>(pages);
        foreach (var key in inFlight)
            keep.Add(key.Page);
        return keep;
    }

    internal static int FindReadingContinuousPage(IReadOnlyList<PdfPageSlot> slots, double offsetY, double viewportHeight)
    {
        if (slots.Count == 0)
            return 1;
        if (viewportHeight <= 0)
            return FindTopVisibleContinuousPage(slots, offsetY + 1);

        var viewTop = offsetY;
        var viewBottom = offsetY + viewportHeight;
        var first = FindTopVisibleContinuousPage(slots, offsetY + 1) - 1;
        var best = first;
        var bestShare = double.NegativeInfinity;
        for (var i = first; i < slots.Count; i++)
        {
            var top = slots[i].TopDip;
            if (top >= viewBottom)
                break;
            var height = slots[i].RowHeightDip;
            if (height <= 0)
                continue;
            var visible = Math.Min(top + height, viewBottom) - Math.Max(top, viewTop);
            var share = Math.Clamp(visible / height, 0, 1);
            if (share > bestShare + (1.0 / height))
            {
                bestShare = share;
                best = i;
            }
        }

        return best + 1;
    }

    internal static int FindTopVisibleContinuousPage(IReadOnlyList<PdfPageSlot> slots, double offsetY)
    {
        if (slots.Count == 0)
            return 1;

        int low = 0;
        int high = slots.Count - 1;
        int result = slots.Count - 1;
        while (low <= high)
        {
            int mid = low + ((high - low) / 2);
            var bottom = slots[mid].TopDip + slots[mid].RowHeightDip + PdfViewerControl.PageGapDip;
            if (offsetY < bottom)
            {
                result = mid;
                high = mid - 1;
            }
            else
            {
                low = mid + 1;
            }
        }

        return result + 1;
    }

    internal static bool TryMapContinuousPointToPage(
        IReadOnlyList<PdfPageSlot> slots,
        double itemsWidthDip,
        Point itemsPointDip,
        out int pageNumber,
        out Point pagePointDip)
    {
        pageNumber = 0;
        pagePointDip = default;
        if (slots.Count == 0) return false;

        var candidate = FindTopVisibleContinuousPage(slots, itemsPointDip.Y);
        for (var index = candidate - 1; index < slots.Count && index <= candidate; index++)
        {
            var slot = slots[index];
            if (index > candidate - 1 && (slot.Row is null || slot.Row != slots[candidate - 1].Row))
                break;

            double yInPage = itemsPointDip.Y - slot.TopDip;
            if (yInPage < 0 || yInPage > slot.DisplayHeight) continue;

            double xOffset = Math.Max(0, (itemsWidthDip - slot.RowWidthDip) / 2) + slot.RowOffsetDip;
            double xInPage = itemsPointDip.X - xOffset;
            if (xInPage < 0 || xInPage > slot.DisplayWidth) continue;

            pageNumber = slot.PageNumber;
            pagePointDip = new Point(xInPage, yInPage);
            return true;
        }

        return false;
    }

    internal static (int TotalW, int TotalH, Dictionary<(int Col, int Row), (int X, int Y)> Offsets)
        ComputeMosaic(IEnumerable<(int Col, int Row, int PxW, int PxH)> cells)
    {
        var colW = new SortedDictionary<int, int>();
        var rowH = new SortedDictionary<int, int>();
        var list = new List<(int Col, int Row)>();
        foreach (var c in cells)
        {
            colW[c.Col] = c.PxW;
            rowH[c.Row] = c.PxH;
            list.Add((c.Col, c.Row));
        }

        var xOff = new Dictionary<int, int>();
        int ax = 0;
        foreach (var kv in colW) { xOff[kv.Key] = ax; ax += kv.Value; }
        var yOff = new Dictionary<int, int>();
        int ay = 0;
        foreach (var kv in rowH) { yOff[kv.Key] = ay; ay += kv.Value; }

        var offsets = new Dictionary<(int, int), (int, int)>();
        foreach (var (col, row) in list) offsets[(col, row)] = (xOff[col], yOff[row]);
        return (ax, ay, offsets);
    }

    internal static unsafe void BlitCell(global::Avalonia.Platform.ILockedFramebuffer dst,
        WriteableBitmap src, int xPx, int yPx, int copyW, int copyH)
    {
        using var s = src.Lock();
        const int bpp = 4;
        int dstW = dst.Size.Width, dstH = dst.Size.Height;
        copyW = Math.Min(copyW, Math.Min(src.PixelSize.Width, Math.Max(0, dstW - xPx)));
        copyH = Math.Min(copyH, src.PixelSize.Height);
        int copyBytes = copyW * bpp;
        if (copyBytes <= 0) return;
        byte* dstBase = (byte*)dst.Address;
        byte* srcBase = (byte*)s.Address;
        for (int row = 0; row < copyH; row++)
        {
            int dy = yPx + row;
            if (dy < 0 || dy >= dstH) continue;
            byte* d = dstBase + (long)dy * dst.RowBytes + (long)xPx * bpp;
            byte* sp = srcBase + (long)row * s.RowBytes;
            System.Buffer.MemoryCopy(sp, d, copyBytes, copyBytes);
        }
    }

    internal static long ContinuousTileByteSize(int pixelWidth, int pixelHeight) =>
        (long)pixelWidth * pixelHeight * 4;

    internal static int ContinuousCellPixelExtent(double startDip, double lengthDip, double pxPerDip) =>
        Math.Max(1, PagePixelAt(startDip + lengthDip, pxPerDip) - PagePixelAt(startDip, pxPerDip));

    internal static int PagePixelAt(double dip, double pxPerDip) =>
        (int)Math.Floor((dip * pxPerDip) + 1e-6);

    internal static long ContinuousCompositeByteSize(IEnumerable<PdfViewerControl.GridCell> cells, double pxPerDip)
    {
        var (totalW, totalH, _) = ComputeMosaic(System.Linq.Enumerable.Select(cells, c =>
            (c.Col, c.Row, ContinuousCellPixelExtent(c.XDip, c.WidthDip, pxPerDip), ContinuousCellPixelExtent(c.YDip, c.HeightDip, pxPerDip))));
        return ContinuousTileByteSize(totalW, totalH);
    }
}
