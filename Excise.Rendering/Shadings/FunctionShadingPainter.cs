using Excise.Core.Document;
using Excise.Objects.ColorSpaces;
using Excise.Objects.Primitives;
using Excise.Rendering.Canvas;
using Excise.Rendering.Resources;
using Excise.Rendering.Skia;
using SkiaSharp;

namespace Excise.Rendering.Shadings;

/// <summary>Draws the function-based shadings (type 1) from a grid of samples over their domain.</summary>
internal sealed class FunctionShadingPainter
{
    /// <summary>MuPDF's FUNSEGS: the most segments a function-based shading grid has per axis.</summary>
    internal const int MaxGridSegments = 256;

    /// <summary>
    /// The most formula steps for one grid, a few seconds of work. The full grid stays available to formulas
    /// of up to 2,000 steps.
    /// </summary>
    internal const long MaxSteps = 2_000L * 257 * 257;

    private readonly PageCanvas _canvas;
    private readonly PdfDocument _document;
    private readonly RenderOptions _options;
    private readonly ShadingEntries _entries;
    private readonly ShadingColorSpaces _colorSpaces;
    private readonly CancellationToken _cancellationToken;

    internal FunctionShadingPainter(
        PageCanvas canvas, PdfDocument document, RenderOptions options, ShadingEntries entries,
        ShadingColorSpaces colorSpaces, CancellationToken cancellationToken)
    {
        _canvas = canvas;
        _document = document;
        _options = options;
        _entries = entries;
        _colorSpaces = colorSpaces;
        _cancellationToken = cancellationToken;
    }

    internal bool Paint(PdfDictionary shading, ShadingPaintState state)
    {
        var funcRef = shading.GetOptional("Function");
        var funcObj = funcRef != null ? _document.Resolve(funcRef) : null;
        var colorSpace = _colorSpaces.Resolve(shading);
        var domain = _entries.Numbers(shading, "Domain")
                     ?? new[] { 0.0, 1.0, 0.0, 1.0 };
        if (domain.Length < 4)
            return false;

        var matrix = _entries.Matrix(shading);
        if (!PdfMatrix.Invert(matrix).HasValue)
            return false;

        var bounds = _canvas.LocalClipBounds;
        if (_entries.BoundingBox(shading) is { } bbox)
            bounds.Intersect(bbox);
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return false;

        var xMin = Math.Min(domain[0], domain[1]);
        var xMax = Math.Max(domain[0], domain[1]);
        var yMin = Math.Min(domain[2], domain[3]);
        var yMax = Math.Max(domain[2], domain[3]);
        if (!(xMax > xMin) || !(yMax > yMin))
            return false;

        // #2358: the function is sampled on a grid over /Domain in shading
        // space, not once per device pixel (#2176 sized that per-pixel grid in
        // device pixels, so its cost grew with zoom). Each axis gets at least
        // one sample per device pixel the domain spans, rounded up to a power
        // of two so nearby zooms share a grid, and at most MuPDF's 256
        // segments (pdf-shade.c FUNSEGS), which is what mutool samples at
        // every zoom.
        var toDevice = _canvas.TotalMatrix.PreConcat(matrix);
        var columns = GridSegments(Math.Sqrt(toDevice.ScaleX * (double)toDevice.ScaleX + toDevice.SkewY * (double)toDevice.SkewY) * (xMax - xMin));
        var rows = GridSegments(Math.Sqrt(toDevice.SkewX * (double)toDevice.SkewX + toDevice.ScaleY * (double)toDevice.ScaleY) * (yMax - yMin));

        // A long formula gets a coarser grid, so that its length does not multiply with the points (#2744).
        var points = MaxSteps / Math.Max(1, PdfFunctions.EvaluationCost(funcObj, _document));
        while ((columns + 1L) * (rows + 1L) > points && (columns > 2 || rows > 2))
        {
            columns = Math.Max(2, columns / 2);
            rows = Math.Max(2, rows / 2);
        }

        var cacheKey = CacheKey(shading, funcObj, xMin, xMax, yMin, yMax, columns, rows);
        var grid = cacheKey is { } lookup ? FunctionShadingRasterCache.TryGet(shading, lookup) : null;
        if (grid == null)
        {
            grid = SampleGrid(funcObj, colorSpace, xMin, xMax, yMin, yMax, columns, rows);
            if (cacheKey is { } key)
                FunctionShadingRasterCache.Store(shading, key, grid);
        }

        DrawGrid(grid, bounds, matrix, state);
        return true;
    }

    /// <summary>
    /// Segments for a grid axis whose domain spans <paramref name="devicePixels"/>:
    /// the next power of two at or above it, from 2 to <see cref="MaxGridSegments"/>.
    /// </summary>
    internal static int GridSegments(double devicePixels)
    {
        if (!(devicePixels > 2))
            return 2;
        if (devicePixels >= MaxGridSegments)
            return MaxGridSegments;
        return (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)Math.Ceiling(devicePixels));
    }

    /// <summary>
    /// The function sampled at the (columns + 1) × (rows + 1) grid points over
    /// the domain, one opaque pixel per point. A point whose evaluation fails
    /// stays transparent, as its pixel did when the function was evaluated per
    /// device pixel.
    /// </summary>
    private MeshShadingRaster SampleGrid(
        PdfObject? function,
        PdfColorSpace colorSpace,
        double xMin,
        double xMax,
        double yMin,
        double yMax,
        int columns,
        int rows)
    {
        var width = columns + 1;
        var height = rows + 1;
        var pixels = new byte[width * height * 4];
        var target = new MeshRasterTarget(pixels, width, height);
        var inputs = new double[2];
        var prepared = PdfFunctions.Prepare(function, _document);
        for (var row = 0; row < height; row++)
        {
            inputs[1] = yMin + (yMax - yMin) * row / rows;
            for (var column = 0; column < width; column++)
            {
                if (column % 16 == 0)
                    _cancellationToken.ThrowIfCancellationRequested();
                inputs[0] = xMin + (xMax - xMin) * column / columns;
                var components = prepared.Evaluate(inputs);
                if (components != null)
                    target.Store(column, row, ShadingColorSpaces.ToColor(components, colorSpace));
            }
        }

        return new MeshShadingRaster(pixels, width, height, xMin, yMin, xMax, yMax);
    }

    /// <summary>
    /// Draws a function shading grid over its domain under /Matrix, clipped to
    /// <paramref name="bounds"/> (the clip and /BBox). Grid point i sits at
    /// pixel centre i + 0.5, so the image shader maps pixels to the domain with
    /// half a cell of overhang, and bilinear filtering between pixel centres is
    /// bilinear interpolation between the samples, as MuPDF's Gouraud-shaded
    /// grid quads are. The domain rectangle is the shading's edge.
    /// </summary>
    private void DrawGrid(MeshShadingRaster grid, SKRect bounds, SKMatrix matrix, ShadingPaintState state)
    {
        var cellX = (grid.MaxX - grid.MinX) / (grid.Width - 1);
        var cellY = (grid.MaxY - grid.MinY) / (grid.Height - 1);
        using var image = grid.ToImage();
        using var shader = image.ToShader(
            SKShaderTileMode.Clamp,
            SKShaderTileMode.Clamp,
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None),
            SKMatrix.CreateScaleTranslation(
                (float)cellX,
                (float)cellY,
                (float)(grid.MinX - cellX / 2),
                (float)(grid.MinY - cellY / 2)));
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
            _canvas.ClipRect(bounds, SKClipOperation.Intersect, _options.AntiAlias);
            _canvas.Concat(in matrix);
            _canvas.DrawRect(new SKRect((float)grid.MinX, (float)grid.MinY, (float)grid.MaxX, (float)grid.MaxY), paint);
        }
        finally
        {
            _canvas.Restore();
        }
    }

    /// <summary>
    /// The key a function shading grid is kept under, or null when this render
    /// must not keep one: a render that releases samples (CLI, thumbnails,
    /// print), or a /ColorSpace name whose lookup fails. See
    /// <see cref="ShadingColorSpaces.TryGetSource"/>.
    /// </summary>
    private FunctionShadingRasterCache.Key? CacheKey(
        PdfDictionary shading,
        PdfObject? function,
        double xMin,
        double xMax,
        double yMin,
        double yMax,
        int columns,
        int rows)
    {
        if (_options.ReleaseDecodedImageSamples || !_colorSpaces.TryGetSource(shading, out var colorSpaceSource))
            return null;

        var colorSpace = shading.GetOptional("ColorSpace") is { } value ? _document.Resolve(value) : null;
        return new FunctionShadingRasterCache.Key(
            function, colorSpace, colorSpaceSource, xMin, xMax, yMin, yMax, columns, rows);
    }
}
