using System;
using System.Collections.Generic;
using global::Avalonia.Media.Imaging;
using static Excise.Avalonia.Controls.PdfViewerControl;

namespace Excise.Avalonia.Controls;

/// <summary>
/// The continuous view's tile LRU (#848, #1467, #1478, #1564): insert, peek,
/// promote, evict and trim. A tile is disposed the moment it leaves the list.
/// Look-ahead tiles are marked so trims and budget cuts drop them first; a
/// visible pass that uses one unmarks it. Current-band keys come from
/// <see cref="ContinuousRenderSchedule"/>; this store does not decide which
/// cells a pass still needs.
/// </summary>
internal sealed class ContinuousTileStore
{
    // Tiles are never an Image.Source: tiles are only read by BlitCell while
    // RecomposeSlotCore builds a composite, and the only bitmap bound to an
    // Image is the per-page COMPOSITE. Eviction and compositing both run on
    // the UI thread, so a tile cannot be disposed mid-blit.
    private readonly LinkedList<(ContinuousTileKey Key, WriteableBitmap Bitmap)> _cache = new();
    private readonly HashSet<ContinuousTileKey> _lookAheadTiles = new();
    private readonly ContinuousPageView _view;
    private readonly ContinuousRenderSchedule _schedule;

    // Always keep at least this many entries, even if a single tile alone
    // exceeds the byte budget -- a single huge page must not defeat the LRU
    // entirely and force a full re-render on every scroll frame.
    internal const int MinEntries = 2;

    /// <summary>
    /// How many pages keep tiles where one page shows at a time: that page, the next one drawn ahead, and the
    /// two before it. Going further back draws again.
    /// </summary>
    internal const int PagesKeptWhenShownAlone = 4;

    internal ContinuousTileStore(ContinuousPageView view, ContinuousRenderSchedule schedule)
    {
        _view = view;
        _schedule = schedule;
    }

    /// <summary>
    /// Test hook: replace <see cref="ContinuousCacheByteBudget"/> so a test can
    /// force tile eviction with real (Skia-backed) bitmaps without allocating
    /// hundreds of MB. Null in production.
    /// </summary>
    internal long? ByteBudgetOverride { get; set; }

    /// <summary>
    /// The host-configured tile budget (<see cref="ContinuousTileCacheByteBudget"/>);
    /// starts at <see cref="ContinuousCacheByteBudget"/>.
    /// </summary>
    internal long ByteBudgetSetting { get; set; } = ContinuousCacheByteBudget;

    internal long EffectiveByteBudget => ByteBudgetOverride ?? ByteBudgetSetting;

    /// <summary>
    /// Test hook: replace <see cref="ContinuousCompositeByteBound"/> so a test can
    /// drive the over-bound warning with ordinary composites. Null in production.
    /// </summary>
    internal long? CompositeByteBoundOverride { get; set; }

    internal long EffectiveCompositeByteBound =>
        CompositeByteBoundOverride ?? ContinuousCompositeByteBound;

    internal int Count => _cache.Count;

    internal HashSet<ContinuousTileKey> LookAheadTiles => _lookAheadTiles;

    internal IEnumerable<(ContinuousTileKey Key, WriteableBitmap Bitmap)> Entries => _cache;

    internal IReadOnlyList<(ContinuousTileKey Key, WriteableBitmap Bitmap)> EntriesForTests() =>
        new List<(ContinuousTileKey, WriteableBitmap)>(_cache);

    /// <summary>
    /// The byte budget the tile cache may fill right now. Without a shared
    /// budget this is <see cref="EffectiveByteBudget"/>. With one, the shared
    /// budget first takes what it may from the other viewers, and the result
    /// is the smaller of the two. Call it once per eviction pass, not per
    /// tile: it may evict other viewers' tiles.
    /// </summary>
    internal long BudgetNow()
    {
        long own = EffectiveByteBudget;
        if (_view.Viewer.SharedTileBudget is not { } shared || ByteBudgetOverride != null)
            return own;
        long resident = ResidentBytes();
        return Math.Min(own, shared.BudgetFor(_view.Viewer, resident, ProtectedBytes()));
    }

    /// <summary>
    /// What a shared budget must leave this viewer: its current bands' tiles,
    /// plus the most recent tile when that one is not in a band (the tile being
    /// cached, which the LRU loop never evicts first).
    /// </summary>
    internal long ProtectedBytes()
    {
        long bytes = 0;
        bool first = true;
        foreach (var (key, bitmap) in _cache)
        {
            if (first || _schedule.RequiredKeys.Contains(key))
                bytes += ContinuousTileByteSize(bitmap.PixelSize.Width, bitmap.PixelSize.Height);
            first = false;
        }
        return bytes;
    }

    internal WriteableBitmap? Peek(ContinuousTileKey key)
    {
        for (var node = _cache.First; node != null; node = node.Next)
            if (node.Value.Key.Equals(key)) return node.Value.Bitmap;
        return null;
    }

    internal bool TryGet(ContinuousTileKey key, out WriteableBitmap? bmp)
    {
        for (var node = _cache.First; node != null; node = node.Next)
        {
            if (node.Value.Key.Equals(key))
            {
                _cache.Remove(node);
                _cache.AddFirst(node);
                _lookAheadTiles.Remove(key);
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
    /// byte budget, is disposed (#1467).
    /// </summary>
    /// <param name="lookAhead">
    /// A render-ahead tile (#1564). It goes in at the MRU end like any other —
    /// the next page is worth more than a page scrolled past long ago — but its
    /// eviction never takes a tile of the current bands: when the budget
    /// cannot hold it without doing so, the look-ahead tile itself is dropped.
    /// </param>
    /// <returns>False when the tile was not kept (a refused look-ahead tile).</returns>
    internal bool Add(ContinuousTileKey key, WriteableBitmap bmp, bool lookAhead = false)
    {
        if (lookAhead)
            return AddLookAhead(key, bmp);
        _lookAheadTiles.Remove(key);
        for (var node = _cache.First; node != null; node = node.Next)
        {
            if (!node.Value.Key.Equals(key)) continue;
            var replaced = node.Value.Bitmap;
            _cache.Remove(node);
            // Re-adding the very same instance must not dispose the bitmap
            // being inserted.
            if (!ReferenceEquals(replaced, bmp)) replaced.Dispose();
            break;
        }
        _cache.AddFirst((key, bmp));
        DropPagesLongPassed();
        // Evict the LRU tail until back under the byte budget. Unlink BEFORE
        // disposing: ResidentBytes reads every remaining entry's PixelSize,
        // which throws on a disposed bitmap.
        long budget = BudgetNow();
        while (_cache.Count > MinEntries && ResidentBytes() > budget)
        {
            var (evictedKey, evicted) = _cache.Last!.Value;
            _cache.RemoveLast();
            _lookAheadTiles.Remove(evictedKey);
            evicted.Dispose();
        }
        _view.RefreshContinuousByteMirrors();
        return true;
    }

    /// <summary>
    /// Where one page shows at a time, keep the tiles of <see cref="PagesKeptWhenShownAlone"/> pages, the ones
    /// used last. At every zoom: going back to a zoom stays quick.
    /// </summary>
    private void DropPagesLongPassed()
    {
        if (_view.ShownAlone == null)
            return;
        var kept = new HashSet<int>();
        foreach (var key in _schedule.RequiredKeys)
            kept.Add(key.Page);
        HashSet<int>? passed = null;
        foreach (var (key, _) in _cache)
        {
            if (kept.Contains(key.Page))
                continue;
            if (kept.Count < PagesKeptWhenShownAlone)
                kept.Add(key.Page);
            else
                (passed ??= new HashSet<int>()).Add(key.Page);
        }
        if (passed != null)
            Drop(passed);
    }

    private bool AddLookAhead(ContinuousTileKey key, WriteableBitmap bmp)
    {
        // A look-ahead render never replaces a cached tile: the planner and the
        // claim both skipped cached keys, and a key cached since then by a
        // visible render is the one to keep.
        if (Peek(key) != null)
        {
            bmp.Dispose();
            return false;
        }

        _cache.AddFirst((key, bmp));
        _lookAheadTiles.Add(key);
        DropPagesLongPassed();
        long budget = BudgetNow();
        long resident = ResidentBytes();
        var node = _cache.Last;
        while (node != null && resident > budget && _cache.Count > MinEntries)
        {
            var previous = node.Previous;
            if (node != _cache.First && !_schedule.RequiredKeys.Contains(node.Value.Key))
            {
                var bitmap = node.Value.Bitmap;
                resident -= ContinuousTileByteSize(bitmap.PixelSize.Width, bitmap.PixelSize.Height);
                _cache.Remove(node);
                _lookAheadTiles.Remove(node.Value.Key);
                bitmap.Dispose();
            }
            node = previous;
        }

        bool kept = true;
        if (resident > budget && _cache.Count > MinEntries)
        {
            // Only the current bands (and this tile) are left, and they do not
            // fit: the bands win.
            _cache.RemoveFirst();
            _lookAheadTiles.Remove(key);
            bmp.Dispose();
            kept = false;
        }
        _view.RefreshContinuousByteMirrors();
        return kept;
    }

    /// <summary>
    /// A shared budget needs <paramref name="bytesWanted"/> for another
    /// viewer: evict render-ahead tiles, then other tiles outside the current
    /// bands, least recently used first, and with
    /// <paramref name="includeBands"/> the band tiles last. Stops once enough
    /// is freed. Keeps <see cref="MinEntries"/>. Composites are never touched.
    /// </summary>
    internal (int Tiles, long Bytes) EvictForSharedBudget(long bytesWanted, bool includeBands)
    {
        int tiles = 0;
        long freed = 0;
        for (int pass = 0; pass < 3 && freed < bytesWanted; pass++)
        {
            if (pass == 2 && !includeBands)
                break;
            var node = _cache.Last;
            while (node != null && freed < bytesWanted && _cache.Count > MinEntries)
            {
                var previous = node.Previous;
                var key = node.Value.Key;
                bool inBand = _schedule.RequiredKeys.Contains(key);
                bool take = pass switch
                {
                    0 => !inBand && _lookAheadTiles.Contains(key),
                    1 => !inBand,
                    _ => true,
                };
                if (take)
                {
                    var bitmap = node.Value.Bitmap;
                    freed += ContinuousTileByteSize(bitmap.PixelSize.Width, bitmap.PixelSize.Height);
                    _cache.Remove(node);
                    _lookAheadTiles.Remove(key);
                    bitmap.Dispose();
                    tiles++;
                }
                node = previous;
            }
        }
        if (tiles > 0)
        {
            _view.RefreshContinuousByteMirrors();
            if (TraceEnabled)
                Trace($"SharedTileBudget evicted tiles={tiles} bytes={freed} bands={includeBands}");
        }
        return (tiles, freed);
    }

    /// <summary>
    /// Evict tiles until the cache fits <see cref="BudgetNow"/>, skipping every
    /// tile of the current bands: render-ahead tiles first (#1564), then
    /// least-recently-used ones. Unlike <see cref="Trim"/> this stops as soon
    /// as the budget is met. Returns how many tiles were disposed.
    /// </summary>
    internal int EnforceBudget()
    {
        long budget = BudgetNow();
        long resident = ResidentBytes();
        int evicted = 0;
        for (int pass = 0; pass < 2; pass++)
        {
            bool lookAheadOnly = pass == 0;
            var node = _cache.Last;
            while (node != null && resident > budget && _cache.Count > MinEntries)
            {
                var previous = node.Previous;
                var key = node.Value.Key;
                if (!_schedule.RequiredKeys.Contains(key)
                    && (!lookAheadOnly || _lookAheadTiles.Contains(key)))
                {
                    var bitmap = node.Value.Bitmap;
                    resident -= ContinuousTileByteSize(bitmap.PixelSize.Width, bitmap.PixelSize.Height);
                    _cache.Remove(node);
                    _lookAheadTiles.Remove(key);
                    bitmap.Dispose();
                    evicted++;
                }
                node = previous;
            }
        }
        if (evicted > 0)
            _view.RefreshContinuousByteMirrors();
        return evicted;
    }

    /// <summary>
    /// Unlink and dispose every tile whose key is not in <paramref name="keep"/>
    /// (all of them when it is null). Sized before disposal: a disposed bitmap
    /// throws on PixelSize. <c>LookAhead</c> counts the render-ahead tiles
    /// among them (#1564).
    /// </summary>
    internal (int Count, long Bytes, int LookAhead) Trim(IReadOnlySet<ContinuousTileKey>? keep)
    {
        int count = 0;
        long bytes = 0;
        int lookAhead = 0;
        var node = _cache.First;
        while (node != null)
        {
            var next = node.Next;
            if (keep == null || !keep.Contains(node.Value.Key))
            {
                var bitmap = node.Value.Bitmap;
                bytes += ContinuousTileByteSize(bitmap.PixelSize.Width, bitmap.PixelSize.Height);
                _cache.Remove(node);
                if (_lookAheadTiles.Remove(node.Value.Key))
                    lookAhead++;
                bitmap.Dispose();
                count++;
            }
            node = next;
        }
        return (count, bytes, lookAhead);
    }

    /// <summary>
    /// Dispose every tile, or every tile of <paramref name="pages"/> when that
    /// set is not null. Used on cache invalidation and when a field fill
    /// redraws only some pages.
    /// </summary>
    internal void Drop(IReadOnlySet<int>? pages = null)
    {
        for (var node = _cache.First; node != null;)
        {
            var next = node.Next;
            if (pages?.Contains(node.Value.Key.Page) != false)
            {
                _cache.Remove(node);
                _lookAheadTiles.Remove(node.Value.Key);
                node.Value.Bitmap.Dispose();
            }
            node = next;
        }
    }

    internal long ResidentBytes()
    {
        long total = 0;
        foreach (var entry in _cache)
            total += ContinuousTileByteSize(entry.Bitmap.PixelSize.Width, entry.Bitmap.PixelSize.Height);
        return total;
    }
}
