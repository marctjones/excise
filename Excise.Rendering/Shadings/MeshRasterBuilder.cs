using SkiaSharp;

namespace Excise.Rendering.Shadings;

/// <summary>Turns a decoded mesh into the raster that is drawn, sized by the mesh's own bounds.</summary>
internal static class MeshRasterBuilder
{
    /// <summary>Null when the triangles' bounds have no area.</summary>
    internal static MeshShadingRaster? FromTriangles(IReadOnlyList<MeshTriangle> triangles)
    {
        var minX = triangles.Min(t => t.MinX);
        var minY = triangles.Min(t => t.MinY);
        var maxX = triangles.Max(t => t.MaxX);
        var maxY = triangles.Max(t => t.MaxY);
        if (maxX <= minX || maxY <= minY)
            return null;

        var width = Math.Clamp((int)Math.Ceiling(maxX - minX) * 2, 16, 1024);
        var height = Math.Clamp((int)Math.Ceiling(maxY - minY) * 2, 16, 1024);
        var pixels = new byte[width * height * 4];

        // #1386: span stores instead of a SetPixel P/Invoke per pixel.
        var target = new MeshRasterTarget(pixels, width, height);
        foreach (var triangle in triangles)
            RasterizeTriangle(target, triangle, minX, minY, maxX, maxY);

        return new MeshShadingRaster(pixels, width, height, minX, minY, maxX, maxY);
    }

    /// <summary>Null when the patches' bounds have no area.</summary>
    internal static MeshShadingRaster? FromPatches(IReadOnlyList<MeshPatch> patches, bool tensorPatch)
    {
        var minX = patches.Min(p => p.MinX);
        var minY = patches.Min(p => p.MinY);
        var maxX = patches.Max(p => p.MaxX);
        var maxY = patches.Max(p => p.MaxY);
        if (maxX <= minX || maxY <= minY)
            return null;

        var width = Math.Clamp((int)Math.Ceiling(maxX - minX) * 2, 16, 768);
        var height = Math.Clamp((int)Math.Ceiling(maxY - minY) * 2, 16, 768);
        // A new array is all zero: transparent, as SKBitmap.Erase left it.
        var pixels = new byte[width * height * 4];

        // #1386: span stores instead of a SetPixel P/Invoke per pixel.
        var target = new MeshRasterTarget(pixels, width, height);
        var work = 0.0;
        foreach (var patch in patches)
        {
            // Patches in heaps on top of each other: what is drawn by now stays.
            work += Work(target, patch, minX, minY, maxX, maxY);
            if (work > MaxWork)
                break;
            if (patch.Points.Count >= (tensorPatch ? 16 : 12))
                RasterizePatch(target, patch, minX, minY, maxX, maxY);
            else
                MeshRasterizer.RasterizeBoundingBoxPatch(target, patch, minX, minY, maxX, maxY);
        }

        return new MeshShadingRaster(pixels, width, height, minX, minY, maxX, maxY);
    }

    // Coons and tensor-product patches alike: PdfMeshPatchBuilder gives a Coons patch its inner points.
    private static void RasterizePatch(MeshRasterTarget target, MeshPatch patch, double minX, double minY, double maxX, double maxY)
    {
        var steps = SubdivisionSteps(target, patch, minX, minY, maxX, maxY);
        var vertices = new MeshVertex[steps + 1, steps + 1];

        for (var row = 0; row <= steps; row++)
        {
            var v = row / (double)steps;
            for (var col = 0; col <= steps; col++)
            {
                var u = col / (double)steps;
                vertices[row, col] = new MeshVertex(
                    0,
                    PatchPoint(patch.Points, u, v),
                    MeshRasterizer.Bilinear(patch.Colors, u, v));
            }
        }

        for (var row = 0; row < steps; row++)
        {
            for (var col = 0; col < steps; col++)
            {
                RasterizeTriangle(
                    target,
                    new MeshTriangle(vertices[row, col], vertices[row, col + 1], vertices[row + 1, col + 1]),
                    minX,
                    minY,
                    maxX,
                    maxY);
                RasterizeTriangle(
                    target,
                    new MeshTriangle(vertices[row, col], vertices[row + 1, col + 1], vertices[row + 1, col]),
                    minX,
                    minY,
                    maxX,
                    maxY);
            }
        }
    }

    /// <summary>
    /// What one mesh may cost, in pixels looked at; a few seconds. A mesh that covers its whole raster once
    /// costs 5 million, and 100,000 small patches a quarter of this.
    /// </summary>
    private const double MaxWork = 1e9;

    private static double Work(MeshRasterTarget target, MeshPatch patch, double minX, double minY, double maxX, double maxY)
    {
        var steps = SubdivisionSteps(target, patch, minX, minY, maxX, maxY);
        var width = (patch.MaxX - patch.MinX) / (maxX - minX) * target.Width;
        var height = (patch.MaxY - patch.MinY) / (maxY - minY) * target.Height;
        return 4.0 * steps * steps + 8 * width * height;
    }

    private static int SubdivisionSteps(
        MeshRasterTarget target,
        MeshPatch patch,
        double minX,
        double minY,
        double maxX,
        double maxY)
    {
        var patchPixelWidth = (patch.MaxX - patch.MinX) / Math.Max(maxX - minX, 1e-9) * target.Width;
        var patchPixelHeight = (patch.MaxY - patch.MinY) / Math.Max(maxY - minY, 1e-9) * target.Height;
        var visiblePixels = Math.Max(patchPixelWidth, patchPixelHeight);
        return Math.Clamp((int)Math.Ceiling(visiblePixels / 3), 24, 96);
    }

    private static SKPoint PatchPoint(IReadOnlyList<SKPoint> points, double u, double v)
    {
        Span<double> bu = stackalloc double[4];
        Span<double> bv = stackalloc double[4];
        CubicBernstein(u, bu);
        CubicBernstein(v, bv);

        double x = 0;
        double y = 0;
        for (var row = 0; row < 4; row++)
        {
            for (var col = 0; col < 4; col++)
            {
                var point = points[(row * 4) + col];
                var weight = bv[row] * bu[col];
                x += point.X * weight;
                y += point.Y * weight;
            }
        }

        return new SKPoint((float)x, (float)y);
    }

    private static void CubicBernstein(double t, Span<double> values)
    {
        var mt = 1 - t;
        values[0] = mt * mt * mt;
        values[1] = 3 * t * mt * mt;
        values[2] = 3 * t * t * mt;
        values[3] = t * t * t;
    }

    private static void RasterizeTriangle(
        MeshRasterTarget target,
        MeshTriangle triangle,
        double minX,
        double minY,
        double maxX,
        double maxY)
        => MeshRasterizer.RasterizeTriangle(
            target,
            triangle.A.Point,
            triangle.B.Point,
            triangle.C.Point,
            triangle.A.Color,
            triangle.B.Color,
            triangle.C.Color,
            triangle.MinX,
            triangle.MaxX,
            triangle.MinY,
            triangle.MaxY,
            minX,
            minY,
            maxX,
            maxY);
}
