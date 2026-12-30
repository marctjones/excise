using Excise.Objects.Primitives;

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
/// <para>A render that releases samples (CLI, thumbnails,
/// print) neither reads nor fills it.</para>
/// </remarks>
internal static class FunctionShadingRasterCache
{
    /// <summary>All kept grids together stay under this (a grid is at most 257×257×4 bytes, about 260 KB).</summary>
    internal const long BudgetBytes = 16L * 1024 * 1024;

    private static readonly ShadingRasterCache<Key> Cache = new(BudgetBytes, (key, raster) => new Grid(key, raster));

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

    private sealed class Grid(Key key, MeshShadingRaster raster) : KeptShadingRaster<Key>(raster, key.ColorSpaceSource)
    {
        // Without the source, which may go away while its grid is kept.
        private readonly Key _key = key with { ColorSpaceSource = null };

        public override bool IsFrom(Key key) =>
            IsReplacedBy(key)
            && ReferenceEquals(_key.Function, key.Function)
            && ReferenceEquals(_key.ColorSpace, key.ColorSpace)
            && (_key.XMin, _key.XMax, _key.YMin, _key.YMax) == (key.XMin, key.XMax, key.YMin, key.YMax)
            && HasSource(key.ColorSpaceSource);

        /// <summary>One grid per size: one of this size whose inputs no longer match is stale.</summary>
        public override bool IsReplacedBy(Key key) => _key.Columns == key.Columns && _key.Rows == key.Rows;
    }

    /// <inheritdoc cref="ShadingRasterCache{TKey}.ChargedBytes"/>
    internal static long ChargedBytes => Cache.ChargedBytes;

    /// <inheritdoc cref="ShadingRasterCache{TKey}.EntryCount"/>
    internal static int EntryCount(PdfDictionary shading) => Cache.EntryCount(shading);

    public static MeshShadingRaster? TryGet(PdfDictionary shading, Key key) => Cache.TryGet(shading, key);

    public static void Store(PdfDictionary shading, Key key, MeshShadingRaster raster) => Cache.Store(shading, key, raster);
}
