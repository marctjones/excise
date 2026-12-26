using System;
using System.Collections.Generic;
using System.Threading;
using global::Avalonia.Media.Imaging;
using global::Avalonia.Threading;
using static Excise.Avalonia.Controls.PdfViewerControl;

namespace Excise.Avalonia.Controls;

/// <summary>
/// The continuous view's cache API: the viewer composes these with the
/// single-page cache. Tile retention lives on <see cref="ContinuousTileStore"/>;
/// this partial routes the host-facing limits, trims and gauges.
/// </summary>
internal sealed partial class ContinuousPageView : IDisposable
{
    /// <summary>The host-configured tile budget, behind the viewer's <c>ContinuousTileCacheByteBudget</c>.</summary>
    internal long ContinuousCacheByteBudgetSetting
    {
        get => _tiles.ByteBudgetSetting;
        set => _tiles.ByteBudgetSetting = value;
    }

    /// <summary>How many band renders may run at once, behind the viewer's <c>ContinuousRenderConcurrency</c>.</summary>
    internal int ContinuousRenderConcurrency
    {
        get => _schedule.Concurrency;
        set => _schedule.Concurrency = value;
    }

    /// <summary>Tiles in the LRU now.</summary>
    internal int ContinuousCacheCount => _tiles.Count;

    /// <summary>The page slots, for the single-page placeholder's composite copy (#1473).</summary>
    internal List<PdfPageSlot>? ContinuousSlots => _continuousSlots;

    /// <summary>
    /// A shared budget needs <paramref name="bytesWanted"/> for another
    /// viewer: evict render-ahead tiles, then other tiles outside the current
    /// bands, least recently used first, and with
    /// <paramref name="includeBands"/> the band tiles last.
    /// </summary>
    internal (int Tiles, long Bytes) EvictTilesForSharedBudget(long bytesWanted, bool includeBands) =>
        _tiles.EvictForSharedBudget(bytesWanted, includeBands);

    /// <summary>
    /// Evict tiles until the cache fits the current budget, skipping every tile
    /// of the current bands. Returns how many tiles were disposed.
    /// </summary>
    internal int EnforceContinuousCacheBudget() => _tiles.EnforceBudget();

    /// <summary>
    /// Unlink and dispose every tile whose key is not in <paramref name="keep"/>
    /// (all of them when it is null).
    /// </summary>
    internal (int Count, long Bytes, int LookAhead) TrimContinuousTiles(IReadOnlySet<ContinuousTileKey>? keep) =>
        _tiles.Trim(keep);

    /// <summary>
    /// Clear the composite of every page whose band no longer intersects the
    /// viewport — the realized slot outside the #1466 bound, which keeps its
    /// last composite until its container is recycled. Visible pages keep
    /// theirs. Released via <see cref="PdfPageSlot.ClearComposite"/>, never
    /// disposed directly.
    /// </summary>
    internal (int Count, long Bytes) ClearCompositesOutsideViewport()
    {
        if (_continuousSlots == null)
            return default;

        var viewport = ContinuousScrollViewer?.Viewport ?? default;
        var offset = ContinuousScrollViewer?.Offset ?? default;
        int count = 0;
        long bytes = 0;
        foreach (var slot in _continuousSlots)
        {
            if (slot.Bitmap is not { } composite || SlotIntersectsViewport(slot, offset, viewport))
                continue;
            bytes += ContinuousTileByteSize(composite.PixelSize.Width, composite.PixelSize.Height);
            slot.ClearComposite();
            count++;
        }
        return (count, bytes);
    }

    /// <summary>
    /// Every band tile of the pages that have a band render in flight. A Critical
    /// trim keeps these (#2304): the render completes its band from them when it
    /// lands, and nothing asks for them again if they are gone, because a trim
    /// must not cause a render (#1478). At most the visible bands' tiles.
    /// </summary>
    internal HashSet<ContinuousTileKey> ContinuousBandKeysWithRenderInFlight()
    {
        var pages = new HashSet<int>();
        foreach (var key in _schedule.InFlight)
        {
            if (_schedule.RequiredKeys.Contains(key))
                pages.Add(key.Page);
        }
        var keys = new HashSet<ContinuousTileKey>();
        if (pages.Count == 0) return keys;
        foreach (var key in _schedule.RequiredKeys)
        {
            if (pages.Contains(key.Page))
                keys.Add(key);
        }
        return keys;
    }

    /// <summary>Snapshot of the tile LRU, most recent first (tests only).</summary>
    internal IReadOnlyList<(ContinuousTileKey Key, WriteableBitmap Bitmap)> ContinuousCacheEntriesForTests() =>
        _tiles.EntriesForTests();

    /// <summary>
    /// The pages of the current bands with at least one required tile not in
    /// the cache: a band render of each is still to come (#2071).
    /// </summary>
    internal HashSet<int> ContinuousBandPagesAwaitingTiles()
    {
        var pages = new HashSet<int>();
        foreach (var key in _schedule.RequiredKeys)
        {
            if (!pages.Contains(key.Page) && _tiles.Peek(key) == null)
                pages.Add(key.Page);
        }
        return pages;
    }

    /// <summary>The band keys the last continuous render pass required (tests only).</summary>
    internal IReadOnlySet<ContinuousTileKey> ContinuousRequiredKeysForTests => _schedule.RequiredKeys;

    /// <summary>
    /// #1479 measurement: how many continuous-view tile bytes are also baked into
    /// a live page composite.
    /// </summary>
    internal ContinuousBitmapOverlap MeasureContinuousBitmapOverlap()
    {
        long tileBytes = 0, bakedBytes = 0;
        int baked = 0;
        int q = ContinuousTileQuantumDip;
        foreach (var (key, bitmap) in _tiles.Entries)
        {
            long bytes = ContinuousTileByteSize(bitmap.PixelSize.Width, bitmap.PixelSize.Height);
            tileBytes += bytes;
            if (_continuousSlots == null || key.Page < 1 || key.Page > _continuousSlots.Count) continue;
            var slot = _continuousSlots[key.Page - 1];
            var composite = slot.CompositeKey;
            if (slot.Bitmap == null || composite.Dpi != key.Dpi ||
                composite.PageWidthDip != key.PageWidthDip || composite.PageHeightDip != key.PageHeightDip)
                continue;
            int lastCol = (int)Math.Floor((slot.TileDisplayX + slot.TileDisplayWidth - 0.5) / q);
            int lastRow = (int)Math.Floor((slot.TileDisplayY + slot.TileDisplayHeight - 0.5) / q);
            if (key.Col < composite.Col || key.Col > lastCol || key.Row < composite.Row || key.Row > lastRow)
                continue;
            bakedBytes += bytes;
            baked++;
        }
        return new ContinuousBitmapOverlap(
            _tiles.Count, tileBytes, baked, bakedBytes, ContinuousCompositeResidentBytes());
    }

    // #1491 gauge sources. ViewerMetrics reads these from the listener's thread,
    // so the byte totals (which walk UI-thread collections) are mirrors refreshed
    // on the UI thread; the counts are single int reads.
    private long _metricsContinuousTileBytes;
    private long _metricsContinuousCompositeBytes;
    internal long MetricsContinuousTileBytes => Volatile.Read(ref _metricsContinuousTileBytes);
    internal long MetricsContinuousCompositeBytes => Volatile.Read(ref _metricsContinuousCompositeBytes);
    internal int MetricsContinuousTileCount => _tiles.Count;
    internal int MetricsContinuousInFlightCount => _schedule.InFlightCount;
    internal int MetricsContinuousCacheHits => ContinuousRenderCacheHitCount;

    /// <summary>
    /// Refresh the continuous byte mirrors after the tile cache or the slot
    /// composites change. UI thread only; a no-op unless a byte gauge is enabled.
    /// </summary>
    internal void RefreshContinuousByteMirrors()
    {
        if (!ViewerMetrics.ByteGaugesEnabled) return;
        Volatile.Write(ref _metricsContinuousTileBytes, ContinuousCacheResidentBytes());
        Volatile.Write(ref _metricsContinuousCompositeBytes, ContinuousCompositeResidentBytes());
    }
}
