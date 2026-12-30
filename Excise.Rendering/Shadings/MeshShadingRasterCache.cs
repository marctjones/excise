using Excise.Objects.Primitives;
using SkiaSharp;

namespace Excise.Rendering.Shadings;

/// <summary>
/// A mesh shading's raster (ShadingType 4–7) as <see cref="MeshRasterBuilder"/>
/// filled it: premultiplied Rgba8888 bytes, rows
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
/// <para>A render that releases samples (CLI, thumbnails, print)
/// neither reads nor fills it.</para>
/// </remarks>
internal static class MeshShadingRasterCache
{
    /// <summary>All kept rasters together stay under this (a raster is at most 1024×1024×4 = 4 MB).</summary>
    internal const long BudgetBytes = 64L * 1024 * 1024;

    private static readonly ShadingRasterCache<(byte[] Data, Key Key)> Cache =
        new(BudgetBytes, (from, raster) => new Mesh(from.Data, from.Key, raster));

    internal readonly record struct Key(int ShadingType, PdfObject? ColorSpaceSource);

    private sealed class Mesh(byte[] data, Key key, MeshShadingRaster raster)
        : KeptShadingRaster<(byte[] Data, Key Key)>(raster, key.ColorSpaceSource)
    {
        private readonly WeakReference<byte[]> _data = new(data);
        private readonly int _shadingType = key.ShadingType;

        public override bool IsFrom((byte[] Data, Key Key) from) =>
            _shadingType == from.Key.ShadingType
            && _data.TryGetTarget(out var own) && ReferenceEquals(own, from.Data)
            && HasSource(from.Key.ColorSpaceSource);

        /// <summary>One raster per mesh.</summary>
        public override bool IsReplacedBy((byte[] Data, Key Key) from) => true;
    }

    /// <inheritdoc cref="ShadingRasterCache{TKey}.ChargedBytes"/>
    internal static long ChargedBytes => Cache.ChargedBytes;

    public static MeshShadingRaster? TryGet(PdfStream owner, byte[] data, Key key) => Cache.TryGet(owner, (data, key));

    public static void Store(PdfStream owner, byte[] data, Key key, MeshShadingRaster raster) =>
        Cache.Store(owner, (data, key), raster);
}
