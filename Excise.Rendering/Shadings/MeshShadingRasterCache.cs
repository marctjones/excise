using System.Runtime.CompilerServices;
using Excise.Core.Primitives;
using SkiaSharp;

namespace Excise.Rendering.Shadings;

/// <summary>
/// A mesh shading's raster (ShadingType 4–7) as <c>RasterizeMeshPatches</c> /
/// <c>RasterizeMeshTriangles</c> filled it: premultiplied Rgba8888 bytes, rows
/// packed, over the mesh's bounds in shading space.
/// </summary>
internal sealed class MeshShadingRaster
{
    public MeshShadingRaster(byte[] pixels, int width, int height, double minX, double minY, double maxX, double maxY)
    {
        Pixels = pixels;
        Width = width;
        Height = height;
        MinX = minX;
        MinY = minY;
        MaxX = maxX;
        MaxY = maxY;
    }

    public byte[] Pixels { get; }
    public int Width { get; }
    public int Height { get; }
    public double MinX { get; }
    public double MinY { get; }
    public double MaxX { get; }
    public double MaxY { get; }

    public static SKImageInfo InfoFor(int width, int height)
        => new(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);

    /// <summary>A copy of the pixels as an image the caller disposes.</summary>
    public SKImage ToImage()
        => SKImage.FromPixelCopy(InfoFor(Width, Height), Pixels, Width * 4);
}

/// <summary>
/// Mesh shading rasters kept with their shading stream between renders that
/// keep samples (the viewer), so a zoom step or another band of the same page
/// does not decode and rasterize the mesh again (issue #2358).
/// </summary>
/// <remarks>
/// <para><b>Why this is pixel-identical.</b> The mesh is rasterized in shading
/// space at a size taken from the mesh's own bounds (2 pixels per unit, clamped),
/// never from the CTM, the DPI or the band clip, and the canvas transform only
/// applies when the raster is drawn. So every render of a page produced the
/// same bytes; this keeps them instead of recomputing them.</para>
///
/// <para><b>What the raster depends on</b>, checked against the decode and
/// rasterize code: the stream's dictionary and decoded bytes, the document
/// (function resolution and the per-document DeviceCMYK output intent), and,
/// when <c>/ColorSpace</c> is a NAME, the resource object it resolves through
/// (a /DefaultRGB in a form can recolour the same shading; the #1404 gradient
/// memo keys on the same thing). An entry is valid only for the same decoded
/// bytes array, shading type and colour-space source, so a stream whose bytes
/// are replaced (a redaction, an edit) misses.</para>
///
/// <para><b>Lifetime.</b> An entry lives no longer than its stream object, and
/// all entries together are held to <see cref="BudgetBytes"/>, least recently
/// used first out. A render that releases samples (CLI, thumbnails, print)
/// neither reads nor fills it.</para>
/// </remarks>
internal static class MeshShadingRasterCache
{
    /// <summary>All kept rasters together stay under this (a raster is at most 1024×1024×4 = 4 MB).</summary>
    internal const long BudgetBytes = 64L * 1024 * 1024;

    private static readonly ConditionalWeakTable<PdfStream, Entry> Entries = new();
    private static readonly LinkedList<Slot> Lru = new();
    private static readonly object Gate = new();
    private static long _bytes;

    internal readonly record struct Key(int ShadingType, PdfObject? ColorSpaceSource);

    private sealed class Entry
    {
        public required WeakReference<byte[]> Data { get; init; }
        public required int ShadingType { get; init; }
        public required WeakReference<PdfObject>? ColorSpaceSource { get; init; }
        public required MeshShadingRaster Raster { get; init; }
        public LinkedListNode<Slot>? Node { get; set; }
    }

    // The LRU list must not keep a raster alive once its stream is gone, so it
    // holds the stream weakly and the byte count it charged.
    private readonly record struct Slot(WeakReference<PdfStream> Owner, long Bytes);

    /// <summary>Total bytes the cache is charging (tests and diagnostics).</summary>
    internal static long ChargedBytes
    {
        get
        {
            lock (Gate)
                return _bytes;
        }
    }

    public static MeshShadingRaster? TryGet(PdfStream owner, byte[] data, Key key)
    {
        if (!Entries.TryGetValue(owner, out var entry) || !Matches(entry, data, key))
            return null;

        lock (Gate)
        {
            if (entry.Node is { List: not null } node)
            {
                Lru.Remove(node);
                Lru.AddLast(node);
            }
        }

        return entry.Raster;
    }

    public static void Store(PdfStream owner, byte[] data, Key key, MeshShadingRaster raster)
    {
        var bytes = raster.Pixels.LongLength;
        if (bytes > BudgetBytes)
            return;

        var entry = new Entry
        {
            Data = new WeakReference<byte[]>(data),
            ShadingType = key.ShadingType,
            ColorSpaceSource = key.ColorSpaceSource is null ? null : new WeakReference<PdfObject>(key.ColorSpaceSource),
            Raster = raster,
        };

        lock (Gate)
        {
            if (Entries.TryGetValue(owner, out var previous))
                Unlink(previous);

            Entries.AddOrUpdate(owner, entry);
            entry.Node = Lru.AddLast(new Slot(new WeakReference<PdfStream>(owner), bytes));
            _bytes += bytes;

            while (_bytes > BudgetBytes && Lru.First is { } oldest)
            {
                Lru.RemoveFirst();
                _bytes -= oldest.Value.Bytes;
                if (oldest.Value.Owner.TryGetTarget(out var oldOwner)
                    && Entries.TryGetValue(oldOwner, out var oldEntry)
                    && ReferenceEquals(oldEntry.Node, oldest))
                {
                    Entries.Remove(oldOwner);
                }
            }
        }
    }

    /// <summary>Drop every entry (tests).</summary>
    internal static void Clear()
    {
        lock (Gate)
        {
            Entries.Clear();
            Lru.Clear();
            _bytes = 0;
        }
    }

    private static bool Matches(Entry entry, byte[] data, Key key)
    {
        if (entry.ShadingType != key.ShadingType
            || !entry.Data.TryGetTarget(out var cachedData)
            || !ReferenceEquals(cachedData, data))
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
