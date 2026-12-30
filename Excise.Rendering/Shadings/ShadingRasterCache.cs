using System.Runtime.CompilerServices;
using Excise.Objects.Primitives;

namespace Excise.Rendering.Shadings;

/// <summary>
/// Drawn shadings kept with their shading object, between renders that keep samples (the viewer).
/// </summary>
/// <remarks>
/// An entry lives no longer than its shading, and all entries together are held to
/// <paramref name="budgetBytes"/>, least recently used first out.
/// </remarks>
/// <typeparam name="TKey">What a raster was drawn from.</typeparam>
internal sealed class ShadingRasterCache<TKey>(
    long budgetBytes, Func<TKey, MeshShadingRaster, KeptShadingRaster<TKey>> keep)
{
    private readonly ConditionalWeakTable<PdfDictionary, List<Entry>> _entries = new();
    private readonly LinkedList<Slot> _lru = new();
    private readonly object _gate = new();
    private long _bytes;

    private readonly record struct Entry(KeptShadingRaster<TKey> Kept, LinkedListNode<Slot> Node);

    // The LRU list must not keep a raster alive once its shading is gone, so it
    // holds the shading weakly and the byte count it charged.
    private readonly record struct Slot(WeakReference<PdfDictionary> Owner, long Bytes);

    /// <summary>Total bytes the cache is charging (tests and diagnostics).</summary>
    public long ChargedBytes
    {
        get
        {
            lock (_gate)
                return _bytes;
        }
    }

    /// <summary>How many rasters are kept for <paramref name="shading"/> (tests).</summary>
    public int EntryCount(PdfDictionary shading)
    {
        lock (_gate)
            return _entries.TryGetValue(shading, out var list) ? list.Count : 0;
    }

    public MeshShadingRaster? TryGet(PdfDictionary shading, TKey key)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(shading, out var list))
                return null;

            foreach (var (kept, node) in list)
            {
                if (!kept.IsFrom(key))
                    continue;
                _lru.Remove(node);
                _lru.AddLast(node);
                return kept.Raster;
            }

            return null;
        }
    }

    public void Store(PdfDictionary shading, TKey key, MeshShadingRaster raster)
    {
        var bytes = raster.Pixels.LongLength;
        if (bytes > budgetBytes)
            return;

        lock (_gate)
        {
            var list = _entries.GetOrCreateValue(shading);
            for (var i = list.Count - 1; i >= 0; i--)
            {
                if (!list[i].Kept.IsReplacedBy(key))
                    continue;
                _lru.Remove(list[i].Node);
                _bytes -= list[i].Node.Value.Bytes;
                list.RemoveAt(i);
            }

            list.Add(new Entry(keep(key, raster), _lru.AddLast(new Slot(new WeakReference<PdfDictionary>(shading), bytes))));
            _bytes += bytes;

            while (_bytes > budgetBytes && _lru.First is { } oldest)
            {
                _lru.RemoveFirst();
                _bytes -= oldest.Value.Bytes;
                if (oldest.Value.Owner.TryGetTarget(out var owner) && _entries.TryGetValue(owner, out var oldList))
                    oldList.RemoveAll(e => ReferenceEquals(e.Node, oldest));
            }
        }
    }
}

/// <summary>A raster and what it was drawn from.</summary>
/// <param name="raster">The raster.</param>
/// <param name="colorSpaceSource">The resource a /ColorSpace name resolves through; null when it is not a name.</param>
internal abstract class KeptShadingRaster<TKey>(MeshShadingRaster raster, PdfObject? colorSpaceSource)
{
    private readonly WeakReference<PdfObject>? _colorSpaceSource =
        colorSpaceSource is null ? null : new WeakReference<PdfObject>(colorSpaceSource);

    public MeshShadingRaster Raster => raster;

    /// <summary>Whether drawing from <paramref name="key"/> would give this raster again.</summary>
    public abstract bool IsFrom(TKey key);

    /// <summary>Whether a raster drawn from <paramref name="key"/> takes the place of this one.</summary>
    public abstract bool IsReplacedBy(TKey key);

    protected bool HasSource(PdfObject? source) => _colorSpaceSource is null
        ? source is null
        : _colorSpaceSource.TryGetTarget(out var own) && ReferenceEquals(own, source);
}
