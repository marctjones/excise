using System.Runtime.CompilerServices;
using Excise.Core.Primitives;

namespace Excise.Rendering.Shadings;

/// <summary>
/// Function-based shading grids (ShadingType 1) kept with their shading
/// dictionary between renders that keep samples (the viewer), so a zoom step
/// or another band of the same page does not evaluate the function again
/// (issue #2358).
/// </summary>
/// <remarks>
/// <para><b>Why this is pixel-identical.</b> The grid is sampled in shading
/// space at the size in <see cref="Key"/>; the CTM only chooses that size and
/// is applied when the grid is drawn. A render that asks for the same size gets
/// the bytes it would have computed.</para>
///
/// <para><b>What the grid depends on</b>, checked against the sampling code:
/// the shading's /Function (resolved; the evaluator already caches a sampled
/// function's data by its dictionary), its /ColorSpace (resolved) and, when that
/// is a NAME, the resource object it resolves through (as for the mesh cache and
/// the #1404 gradient memo), its /Domain values, the document (function
/// resolution and the per-document DeviceCMYK output intent), and the grid
/// size. An entry is valid only when all of them match, so a shading whose
/// entries are replaced (an edit) misses.</para>
///
/// <para><b>Lifetime.</b> An entry lives no longer than its shading dictionary,
/// and all entries together are held to <see cref="BudgetBytes"/>, least
/// recently used first out. A render that releases samples (CLI, thumbnails,
/// print) neither reads nor fills it.</para>
/// </remarks>
internal static class FunctionShadingRasterCache
{
    /// <summary>All kept grids together stay under this (a grid is at most 257×257×4 bytes, about 260 KB).</summary>
    internal const long BudgetBytes = 16L * 1024 * 1024;

    private static readonly ConditionalWeakTable<PdfDictionary, List<Entry>> Entries = new();
    private static readonly LinkedList<Slot> Lru = new();
    private static readonly object Gate = new();
    private static long _bytes;

    internal readonly record struct Key(
        PdfObject? Function,
        PdfObject? ColorSpace,
        PdfObject? ColorSpaceSource,
        double XMin,
        double XMax,
        double YMin,
        double YMax,
        int Columns,
        int Rows);

    private sealed class Entry
    {
        public required PdfObject? Function { get; init; }
        public required PdfObject? ColorSpace { get; init; }
        public required WeakReference<PdfObject>? ColorSpaceSource { get; init; }
        public required double XMin { get; init; }
        public required double XMax { get; init; }
        public required double YMin { get; init; }
        public required double YMax { get; init; }
        public required int Columns { get; init; }
        public required int Rows { get; init; }
        public required MeshShadingRaster Raster { get; init; }
        public LinkedListNode<Slot>? Node { get; set; }
    }

    // The LRU list must not keep a grid alive once its shading is gone, so it
    // holds the shading weakly and the byte count it charged.
    private readonly record struct Slot(WeakReference<PdfDictionary> Owner, long Bytes);

    /// <summary>Total bytes the cache is charging (tests and diagnostics).</summary>
    internal static long ChargedBytes
    {
        get
        {
            lock (Gate)
                return _bytes;
        }
    }

    /// <summary>How many grids are kept for <paramref name="shading"/> (tests).</summary>
    internal static int EntryCount(PdfDictionary shading)
    {
        lock (Gate)
            return Entries.TryGetValue(shading, out var list) ? list.Count : 0;
    }

    public static MeshShadingRaster? TryGet(PdfDictionary shading, Key key)
    {
        lock (Gate)
        {
            if (!Entries.TryGetValue(shading, out var list))
                return null;

            foreach (var entry in list)
            {
                if (!Matches(entry, key))
                    continue;

                if (entry.Node is { List: not null } node)
                {
                    Lru.Remove(node);
                    Lru.AddLast(node);
                }

                return entry.Raster;
            }

            return null;
        }
    }

    public static void Store(PdfDictionary shading, Key key, MeshShadingRaster raster)
    {
        var bytes = raster.Pixels.LongLength;
        var entry = new Entry
        {
            Function = key.Function,
            ColorSpace = key.ColorSpace,
            ColorSpaceSource = key.ColorSpaceSource is null ? null : new WeakReference<PdfObject>(key.ColorSpaceSource),
            XMin = key.XMin,
            XMax = key.XMax,
            YMin = key.YMin,
            YMax = key.YMax,
            Columns = key.Columns,
            Rows = key.Rows,
            Raster = raster,
        };

        lock (Gate)
        {
            var list = Entries.GetOrCreateValue(shading);

            // One grid per size: an entry of this size whose inputs no longer
            // match is stale.
            for (var i = list.Count - 1; i >= 0; i--)
            {
                if (list[i].Columns == key.Columns && list[i].Rows == key.Rows)
                {
                    Unlink(list[i]);
                    list.RemoveAt(i);
                }
            }

            list.Add(entry);
            entry.Node = Lru.AddLast(new Slot(new WeakReference<PdfDictionary>(shading), bytes));
            _bytes += bytes;

            while (_bytes > BudgetBytes && Lru.First is { } oldest)
            {
                Lru.RemoveFirst();
                _bytes -= oldest.Value.Bytes;
                if (oldest.Value.Owner.TryGetTarget(out var oldOwner)
                    && Entries.TryGetValue(oldOwner, out var oldList))
                {
                    oldList.RemoveAll(e => ReferenceEquals(e.Node, oldest));
                }
            }
        }
    }

    private static bool Matches(Entry entry, Key key)
    {
        if (entry.Columns != key.Columns
            || entry.Rows != key.Rows
            || !ReferenceEquals(entry.Function, key.Function)
            || !ReferenceEquals(entry.ColorSpace, key.ColorSpace)
            || entry.XMin != key.XMin
            || entry.XMax != key.XMax
            || entry.YMin != key.YMin
            || entry.YMax != key.YMax)
        {
            return false;
        }

        if (entry.ColorSpaceSource is null)
            return key.ColorSpaceSource is null;

        return entry.ColorSpaceSource.TryGetTarget(out var source) && ReferenceEquals(source, key.ColorSpaceSource);
    }

    private static void Unlink(Entry entry)
    {
        if (entry.Node is { List: not null } node)
        {
            Lru.Remove(node);
            _bytes -= node.Value.Bytes;
        }
    }
}
