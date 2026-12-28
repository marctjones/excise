using SkiaSharp;

namespace Excise.Rendering.Images;

/// <summary>Rectangles and points through a canvas matrix.</summary>
internal static class DeviceMapping
{
    internal static SKRect MapAxisAlignedRect(SKMatrix matrix, SKRect rect)
    {
        var x0 = matrix.ScaleX * rect.Left + matrix.TransX;
        var x1 = matrix.ScaleX * rect.Right + matrix.TransX;
        var y0 = matrix.ScaleY * rect.Top + matrix.TransY;
        var y1 = matrix.ScaleY * rect.Bottom + matrix.TransY;
        return new SKRect(
            Math.Min(x0, x1),
            Math.Min(y0, y1),
            Math.Max(x0, x1),
            Math.Max(y0, y1));
    }

    internal static SKRect MapRect(SKMatrix matrix, SKRect rect)
    {
        var p0 = MapPoint(matrix, rect.Left, rect.Top);
        var p1 = MapPoint(matrix, rect.Right, rect.Top);
        var p2 = MapPoint(matrix, rect.Right, rect.Bottom);
        var p3 = MapPoint(matrix, rect.Left, rect.Bottom);
        return new SKRect(
            Math.Min(Math.Min(p0.X, p1.X), Math.Min(p2.X, p3.X)),
            Math.Min(Math.Min(p0.Y, p1.Y), Math.Min(p2.Y, p3.Y)),
            Math.Max(Math.Max(p0.X, p1.X), Math.Max(p2.X, p3.X)),
            Math.Max(Math.Max(p0.Y, p1.Y), Math.Max(p2.Y, p3.Y)));
    }

    internal static SKPoint MapPoint(SKMatrix matrix, float x, float y)
        => new(
            (matrix.ScaleX * x) + (matrix.SkewX * y) + matrix.TransX,
            (matrix.SkewY * x) + (matrix.ScaleY * y) + matrix.TransY);

    internal static bool TryInvertAffine(SKMatrix matrix, out SKMatrix inverse)
    {
        var determinant = (matrix.ScaleX * matrix.ScaleY) - (matrix.SkewX * matrix.SkewY);
        if (Math.Abs(determinant) <= 1e-6f)
        {
            inverse = SKMatrix.Identity;
            return false;
        }

        var invDet = 1f / determinant;
        inverse = new SKMatrix(
            matrix.ScaleY * invDet,
            -matrix.SkewX * invDet,
            ((matrix.SkewX * matrix.TransY) - (matrix.ScaleY * matrix.TransX)) * invDet,
            -matrix.SkewY * invDet,
            matrix.ScaleX * invDet,
            ((matrix.SkewY * matrix.TransX) - (matrix.ScaleX * matrix.TransY)) * invDet,
            0,
            0,
            1);
        return true;
    }
}
