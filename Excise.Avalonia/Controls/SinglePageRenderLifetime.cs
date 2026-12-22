using System;
using System.Collections.Generic;
using System.Threading;
using Avalonia;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Owns the cancellable render generation and bounded LRU for single-page
/// viewer bitmaps. Navigation and display binding deliberately remain in
/// <see cref="PdfViewerControl"/>; this type owns only resource lifetime.
/// </summary>
/// <remarks>
/// Two bounds, both enforced on insert and when lowered (#1614): a count of
/// entries, and a byte budget over the sizes <c>bytesOf</c> reports at insert.
/// An entry the caller keeps (the bitmap on screen) and the entry being added
/// are never evicted, so one oversized page can leave the cache over budget
/// until the next insert.
/// </remarks>
internal sealed class SinglePageRenderLifetime<TBitmap> : IDisposable
    where TBitmap : class, IDisposable
{
    private readonly object _gate = new();
    private int _cacheCapacity;
    private long _byteBudget;
    private long _residentBytes;
    private readonly Func<TBitmap, long> _bytesOf;
    private readonly LinkedList<CacheEntry> _cache = new();
    private CancellationTokenSource? _activeRenderSource;
    private long _activeGeneration;
    private long _cacheHits;
    private long _cacheMisses;
    private bool _disposed;

    internal SinglePageRenderLifetime(int cacheCapacity, long byteBudget = long.MaxValue,
        Func<TBitmap, long>? bytesOf = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cacheCapacity);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(byteBudget);

        _cacheCapacity = cacheCapacity;
        _byteBudget = byteBudget;
        _bytesOf = bytesOf ?? (static _ => 0);
    }

    /// <summary>
    /// Starts a new render generation, cancelling and disposing the source for
    /// any previous generation. The returned lease lets a completion prove it
    /// still belongs to the current request before it publishes UI state.
    /// </summary>
    internal RenderLease BeginRender()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            CancelActiveRenderNoLock();

            _activeRenderSource = new CancellationTokenSource();
            _activeGeneration++;
            return new RenderLease(this, _activeGeneration, _activeRenderSource.Token);
        }
    }

    /// <summary>
    /// Supersedes the current render without starting another one. This is used
    /// by document invalidation, detach, and cache hits: all three make an older
    /// in-flight completion stale even though no replacement render is needed.
    /// </summary>
    internal void CancelRender()
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            CancelActiveRenderNoLock();
            _activeGeneration++;
        }
    }

    /// <summary>
    /// The cached bitmap for (page, dpi, rotation). <paramref name="rotation"/> is the
    /// page's /Rotate when it was rendered: rotating a page in place keeps its number
    /// and usually its DPI, and a key without it handed back the unrotated bitmap
    /// under overlays placed for the new rotation (#1983).
    /// </summary>
    internal bool TryGet(int pageNumber, int dpi, out TBitmap? bitmap, out Size dipSize, int rotation = 0)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            for (var node = _cache.First; node != null; node = node.Next)
            {
                if (!node.Value.Matches(pageNumber, dpi, rotation))
                    continue;

                _cache.Remove(node);
                _cache.AddFirst(node);
                _cacheHits++;
                bitmap = node.Value.Bitmap;
                dipSize = node.Value.DipSize;
                return true;
            }

            _cacheMisses++;
            bitmap = null;
            dipSize = default;
            return false;
        }
    }

    /// <summary>
    /// Whether (page, dpi) is cached, without counting a hit or miss and
    /// without moving the entry in LRU order. Render-ahead (#1564) asks this
    /// to decide whether a neighbour needs rendering; that question is not a
    /// display request and must not promote the entry.
    /// </summary>
    internal bool Contains(int pageNumber, int dpi, int rotation = 0)
    {
        lock (_gate)
        {
            if (_disposed)
                return false;
            foreach (var entry in _cache)
            {
                if (entry.Matches(pageNumber, dpi, rotation))
                    return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Transfers ownership of <paramref name="bitmap"/> to the cache. Replaced
    /// and evicted entries are disposed immediately.
    /// </summary>
    /// <remarks>
    /// Eviction skips every entry <paramref name="keep"/> accepts — the bitmap
    /// still bound to the page Image while the new one is being published. A
    /// kept entry can leave the cache one over capacity until the next insert
    /// or <see cref="SetCapacity"/>; that matters only at small capacities,
    /// where the entry being replaced on screen is otherwise the LRU tail.
    /// </remarks>
    internal void Add(int pageNumber, int dpi, TBitmap bitmap, Size dipSize, Func<TBitmap, bool>? keep = null,
        int rotation = 0)
    {
        ArgumentNullException.ThrowIfNull(bitmap);

        lock (_gate)
        {
            ThrowIfDisposed();
            for (var node = _cache.First; node != null; node = node.Next)
            {
                if (!node.Value.Matches(pageNumber, dpi, rotation))
                    continue;

                RemoveAndDisposeNoLock(node);
                break;
            }

            long bytes = _bytesOf(bitmap);
            _cache.AddFirst(new CacheEntry(pageNumber, dpi, rotation, bitmap, dipSize, bytes));
            _residentBytes += bytes;
            // The entry being added is never evicted by its own insert.
            TrimToCapacityNoLock(b => ReferenceEquals(b, bitmap) || keep?.Invoke(b) == true);
        }
    }

    /// <summary>
    /// Change the LRU capacity. Lowering it disposes least-recently-used
    /// entries until the cache fits, skipping any entry <paramref name="keep"/>
    /// accepts (the bitmap on screen) and nothing else: no insert is being
    /// protected, so a render-ahead result at the head goes too. Returns how
    /// many entries were disposed.
    /// </summary>
    internal int SetCapacity(int capacity, Func<TBitmap, bool>? keep)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);

        lock (_gate)
        {
            ThrowIfDisposed();
            _cacheCapacity = capacity;
            return TrimToCapacityNoLock(keep);
        }
    }

    /// <summary>
    /// Change the byte budget (#1614). Lowering it disposes least-recently-used
    /// entries until the cache fits, sparing only what <paramref name="keep"/>
    /// accepts, as <see cref="SetCapacity"/> does. Returns how many were disposed.
    /// </summary>
    internal int SetByteBudget(long byteBudget, Func<TBitmap, bool>? keep)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(byteBudget);

        lock (_gate)
        {
            ThrowIfDisposed();
            _byteBudget = byteBudget;
            return TrimToCapacityNoLock(keep);
        }
    }

    /// <summary>
    /// Evict down to both bounds now, sparing what <paramref name="keep"/> accepts. The
    /// viewer calls it once a new page is on screen: the insert had to spare the page
    /// that was still shown, and at high zoom that one page is the whole budget.
    /// Returns how many entries were disposed.
    /// </summary>
    internal int EnforceBounds(Func<TBitmap, bool>? keep)
    {
        lock (_gate)
        {
            if (_disposed)
                return 0;
            return TrimToCapacityNoLock(keep);
        }
    }

    /// <summary>
    /// Whether an entry of <paramref name="bytes"/> fits in the byte budget next to
    /// every cached entry <paramref name="protect"/> accepts, so inserting it would
    /// evict none of them. Render-ahead asks this before rendering a neighbour: at
    /// high zoom the next page alone can exceed what is left, and rendering it would
    /// only evict the page on screen's other neighbour, or itself on the next turn.
    /// </summary>
    /// <param name="bytes">Size of the entry that would be added.</param>
    /// <param name="protect">(page, dpi, bitmap) of a cached entry: true for one that must stay.</param>
    internal bool FitsAlongside(long bytes, Func<int, int, TBitmap, bool> protect)
    {
        ArgumentNullException.ThrowIfNull(protect);
        lock (_gate)
        {
            if (_disposed)
                return false;
            long protectedBytes = 0;
            foreach (var entry in _cache)
            {
                if (protect(entry.PageNumber, entry.Dpi, entry.Bitmap))
                    protectedBytes += entry.Bytes;
            }
            return protectedBytes + bytes <= _byteBudget;
        }
    }

    private int TrimToCapacityNoLock(Func<TBitmap, bool>? keep)
    {
        int disposed = 0;
        // A stale entry (#2289) is kept only while it is on screen, whatever the bounds.
        for (var stale = _cache.First; stale != null;)
        {
            var next = stale.Next;
            if (stale.Value.Stale && (keep == null || !keep(stale.Value.Bitmap)))
            {
                RemoveAndDisposeNoLock(stale);
                disposed++;
            }
            stale = next;
        }

        var node = _cache.Last;
        while (node != null && (_cache.Count > _cacheCapacity || _residentBytes > _byteBudget))
        {
            var previous = node.Previous;
            if (keep == null || !keep(node.Value.Bitmap))
            {
                RemoveAndDisposeNoLock(node);
                disposed++;
            }
            node = previous;
        }
        return disposed;
    }

    private void RemoveAndDisposeNoLock(LinkedListNode<CacheEntry> node)
    {
        _cache.Remove(node);
        _residentBytes -= node.Value.Bytes;
        node.Value.Bitmap.Dispose();
    }

    /// <summary>
    /// Dispose every cached entry <paramref name="keep"/> rejects (#1478) and
    /// report how many and how many bytes (<paramref name="bytesOf"/> sizes an
    /// entry before it is disposed). Kept entries keep their LRU order.
    /// </summary>
    internal (int Count, long Bytes) Trim(Func<TBitmap, bool> keep, Func<TBitmap, long> bytesOf)
    {
        ArgumentNullException.ThrowIfNull(keep);
        ArgumentNullException.ThrowIfNull(bytesOf);

        lock (_gate)
        {
            if (_disposed)
                return default;

            int count = 0;
            long bytes = 0;
            var node = _cache.First;
            while (node != null)
            {
                var next = node.Next;
                if (!keep(node.Value.Bitmap))
                {
                    bytes += bytesOf(node.Value.Bitmap);
                    RemoveAndDisposeNoLock(node);
                    count++;
                }
                node = next;
            }
            return (count, bytes);
        }
    }

    /// <summary>
    /// Drop every entry: the page content changed, so none may be served again. An entry
    /// <paramref name="keep"/> accepts (the bitmap the page Image still shows) is not disposed
    /// here: a layout pass before the new render lands measures it (#2289). It stays in the
    /// cache as stale, still counted against the budget, never served, and the first eviction
    /// pass that does not spare it disposes it, which is the <see cref="EnforceBounds"/> call
    /// once the new page is on screen.
    /// </summary>
    /// <param name="pages">The pages whose content changed; null for every page.</param>
    internal void InvalidateCache(Func<TBitmap, bool>? keep = null, IReadOnlySet<int>? pages = null)
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            var spared = new List<CacheEntry>();
            foreach (var entry in _cache)
            {
                if (pages?.Contains(entry.PageNumber) == false)
                    spared.Add(entry);
                else if (keep?.Invoke(entry.Bitmap) == true)
                    spared.Add(entry with { Stale = true });
                else
                    entry.Bitmap.Dispose();
            }
            _cache.Clear();
            _residentBytes = 0;
            foreach (var entry in spared)
            {
                _cache.AddLast(entry);
                _residentBytes += entry.Bytes;
            }
        }
    }

    /// <summary>
    /// Bytes held by the cached bitmaps, as <c>bytesOf</c> sized them at insert
    /// (the generic bitmap type does not know its own pixel format).
    /// </summary>
    internal long ResidentBytes()
    {
        lock (_gate)
            return _residentBytes;
    }

    internal CacheDiagnostics GetCacheDiagnostics()
    {
        lock (_gate)
        {
            return new CacheDiagnostics(
                EntryCount: _cache.Count,
                Capacity: _cacheCapacity,
                ByteBudget: _byteBudget,
                Hits: _cacheHits,
                Misses: _cacheMisses,
                IsDisposed: _disposed);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            _disposed = true;
            CancelActiveRenderNoLock();
            _activeGeneration++;
            DisposeCacheNoLock();
        }
    }

    private bool IsCurrent(long generation)
    {
        lock (_gate)
        {
            return !_disposed
                && _activeRenderSource != null
                && _activeGeneration == generation;
        }
    }

    private void Complete(long generation)
    {
        lock (_gate)
        {
            if (_activeRenderSource == null || _activeGeneration != generation)
                return;

            _activeRenderSource.Dispose();
            _activeRenderSource = null;
        }
    }

    private void CancelActiveRenderNoLock()
    {
        if (_activeRenderSource == null)
            return;

        _activeRenderSource.Cancel();
        _activeRenderSource.Dispose();
        _activeRenderSource = null;
    }

    private void DisposeCacheNoLock()
    {
        foreach (var entry in _cache)
            entry.Bitmap.Dispose();
        _cache.Clear();
        _residentBytes = 0;
    }

    private void ThrowIfDisposed()
        => ObjectDisposedException.ThrowIf(_disposed, this);

    private sealed record CacheEntry(int PageNumber, int Dpi, int Rotation, TBitmap Bitmap, Size DipSize, long Bytes)
    {
        /// <summary>Drawn before a content change; held only while still on screen (#2289).</summary>
        public bool Stale { get; init; }

        /// <summary>A stale entry matches no key: serving or replacing it would undo the redraw or
        /// dispose the bitmap on screen.</summary>
        public bool Matches(int pageNumber, int dpi, int rotation) =>
            !Stale && PageNumber == pageNumber && Dpi == dpi && Rotation == rotation;
    }

    internal readonly record struct CacheDiagnostics(
        int EntryCount,
        int Capacity,
        long ByteBudget,
        long Hits,
        long Misses,
        bool IsDisposed);

    internal sealed class RenderLease : IDisposable
    {
        private readonly SinglePageRenderLifetime<TBitmap> _owner;
        private readonly long _generation;
        private bool _disposed;

        internal RenderLease(
            SinglePageRenderLifetime<TBitmap> owner,
            long generation,
            CancellationToken token)
        {
            _owner = owner;
            _generation = generation;
            Token = token;
        }

        internal CancellationToken Token { get; }

        internal bool IsCurrent => !_disposed && _owner.IsCurrent(_generation);

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            _owner.Complete(_generation);
        }
    }
}
