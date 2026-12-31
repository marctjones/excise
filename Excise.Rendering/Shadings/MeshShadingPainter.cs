using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Rendering.Canvas;
using SkiaSharp;

namespace Excise.Rendering.Shadings;

internal enum MeshPaint
{
    /// <summary>The mesh decoded to no patch or triangle.</summary>
    Empty,

    /// <summary>The mesh's bounds have no area; nothing was drawn.</summary>
    Degenerate,

    Drawn,
}

/// <summary>
/// Draws the mesh shadings (types 4 to 7): decodes and rasterizes the mesh, or takes the raster an earlier
/// render of the viewer kept (#2358, <see cref="MeshShadingRasterCache"/>).
/// </summary>
internal sealed class MeshShadingPainter
{
    private readonly PageCanvas _canvas;
    private readonly PdfDocument _document;
    private readonly RenderOptions _options;
    private readonly ShadingEntries _entries;
    private readonly ShadingColorSpaces _colorSpaces;

    internal MeshShadingPainter(
        PageCanvas canvas, PdfDocument document, RenderOptions options, ShadingEntries entries,
        ShadingColorSpaces colorSpaces)
    {
        _canvas = canvas;
        _document = document;
        _options = options;
        _entries = entries;
        _colorSpaces = colorSpaces;
    }

    internal MeshPaint Paint(PdfStream stream, int shadingType, ShadingPaintState state)
    {
        var cacheKey = CacheKey(stream, shadingType, out var data);
        if (cacheKey is { } lookup && MeshShadingRasterCache.TryGet(stream, data!, lookup) is { } kept)
        {
            Draw(kept, state);
            return MeshPaint.Drawn;
        }

        if (!TryRasterize(stream, shadingType, out var raster))
            return MeshPaint.Empty;
        if (raster == null)
            return MeshPaint.Degenerate;

        if (cacheKey is { } key)
            MeshShadingRasterCache.Store(stream, data!, key, raster);

        Draw(raster, state);
        return MeshPaint.Drawn;
    }

    // False when the mesh decodes to nothing; a null raster when its bounds have no area.
    private bool TryRasterize(PdfStream stream, int shadingType, out MeshShadingRaster? raster)
    {
        raster = null;
        if (shadingType is 4 or 5)
        {
            var triangles = shadingType == 4 ? DecodeFreeFormTriangles(stream) : DecodeLatticeTriangles(stream);
            if (triangles.Count > 0)
                raster = MeshRasterBuilder.FromTriangles(triangles);
            return triangles.Count > 0;
        }

        var tensorPatch = shadingType == 7;
        var patches = DecodePatches(stream, tensorPatch);
        if (patches.Count > 0)
            raster = MeshRasterBuilder.FromPatches(patches, tensorPatch);
        return patches.Count > 0;
    }

    private List<MeshTriangle> DecodeFreeFormTriangles(PdfStream stream)
    {
        var samples = new MeshSampleReader(stream, _document, _entries, _colorSpaces);
        var triangles = new List<MeshTriangle>();
        var pending = new List<MeshVertex>(3);
        MeshTriangle? previous = null;

        while (samples.TryReadVertex(hasFlag: true, out var vertex))
        {
            if (vertex.Flag == 0 || previous == null)
            {
                pending.Add(vertex);
                if (pending.Count < 3)
                    continue;

                previous = new MeshTriangle(pending[0], pending[1], pending[2]);
                triangles.Add(previous);
                pending.Clear();
                continue;
            }

            pending.Clear();
            previous = vertex.Flag switch
            {
                1 => new MeshTriangle(previous.B, previous.C, vertex),
                2 => new MeshTriangle(previous.A, previous.C, vertex),
                _ => null
            };

            if (previous != null)
                triangles.Add(previous);
        }

        return triangles;
    }

    private List<MeshTriangle> DecodeLatticeTriangles(PdfStream stream)
    {
        var verticesPerRow = stream.ResolveInt(_document, "VerticesPerRow", 0);
        if (verticesPerRow < 2)
            return [];

        var samples = new MeshSampleReader(stream, _document, _entries, _colorSpaces);
        var vertices = new List<MeshVertex>();
        while (samples.TryReadVertex(hasFlag: false, out var vertex))
            vertices.Add(vertex);

        var rowCount = vertices.Count / verticesPerRow;
        var triangles = new List<MeshTriangle>();
        for (var row = 0; row < rowCount - 1; row++)
        {
            var rowOffset = row * verticesPerRow;
            var nextRowOffset = (row + 1) * verticesPerRow;
            for (var col = 0; col < verticesPerRow - 1; col++)
            {
                var v00 = vertices[rowOffset + col];
                var v10 = vertices[rowOffset + col + 1];
                var v01 = vertices[nextRowOffset + col];
                var v11 = vertices[nextRowOffset + col + 1];
                triangles.Add(new MeshTriangle(v00, v10, v01));
                triangles.Add(new MeshTriangle(v10, v11, v01));
            }
        }

        return triangles;
    }

    private List<MeshPatch> DecodePatches(PdfStream stream, bool tensorPatch)
    {
        var samples = new MeshSampleReader(stream, _document, _entries, _colorSpaces);
        var patches = new List<MeshPatch>();
        MeshPatch? previous = null;

        while (samples.TryReadPatch(tensorPatch, out var flag, out var points, out var colors))
        {
            previous = MeshPatch.From(
                PdfMeshPatchBuilder.ResolveCanonicalPatchPoints(points, previous, flag, tensorPatch),
                PdfMeshPatchBuilder.ResolveCanonicalPatchColors(colors, previous, flag));
            patches.Add(previous);
        }

        return patches;
    }

    /// <summary>
    /// The key a mesh raster is kept under, or null when this render must not
    /// keep one: a render that releases samples (CLI, thumbnails, print), or a
    /// /ColorSpace name whose lookup fails (<see cref="ShadingColorSpaces.TryGetSource"/>).
    /// </summary>
    private MeshShadingRasterCache.Key? CacheKey(PdfStream stream, int shadingType, out byte[]? data)
    {
        data = null;
        if (_options.ReleaseDecodedImageSamples || !_colorSpaces.TryGetSource(stream, out var colorSpaceSource))
            return null;

        data = stream.DecodedData;
        return new MeshShadingRasterCache.Key(shadingType, colorSpaceSource);
    }

    private void Draw(MeshShadingRaster raster, ShadingPaintState state)
    {
        var (minX, minY, maxX, maxY) = (raster.MinX, raster.MinY, raster.MaxX, raster.MaxY);
        using var image = raster.ToImage();
        using var shader = SKShader.CreateImage(
            image,
            SKShaderTileMode.Clamp,
            SKShaderTileMode.Clamp,
            SKMatrix.CreateScale(
                (float)((maxX - minX) / raster.Width),
                (float)((maxY - minY) / raster.Height)));

        using var paint = new SKPaint
        {
            Shader = shader,
            BlendMode = state.BlendMode,
            Color = SKColors.White.WithAlpha(state.Alpha),
            IsAntialias = _options.AntiAlias
        };

        _canvas.Save();
        try
        {
            _canvas.Translate((float)minX, (float)minY);
            _canvas.DrawRect(
                new SKRect(0, 0, (float)(maxX - minX), (float)(maxY - minY)),
                paint);
        }
        finally
        {
            _canvas.Restore();
        }
    }
}
