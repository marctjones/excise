using Excise.Core.Graphics;

namespace Excise.Formats.Shared;

/// <summary>A rectangle in the coordinates of a document, y down. Empty until a point is added.</summary>
internal readonly record struct PageBounds(double Left, double Top, double Right, double Bottom)
{
    public static PageBounds Empty { get; } = new(double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity);

    public bool IsEmpty => !(Left <= Right && Top <= Bottom);
    public double Width => Right - Left;
    public double Height => Bottom - Top;

    public PageBounds Add(double x, double y) =>
        new(Math.Min(Left, x), Math.Min(Top, y), Math.Max(Right, x), Math.Max(Bottom, y));

    public PageBounds Union(PageBounds other) =>
        new(Math.Min(Left, other.Left), Math.Min(Top, other.Top), Math.Max(Right, other.Right), Math.Max(Bottom, other.Bottom));

    public PageBounds Intersect(PageBounds other) =>
        new(Math.Max(Left, other.Left), Math.Max(Top, other.Top), Math.Min(Right, other.Right), Math.Min(Bottom, other.Bottom));

    public PageBounds Grow(double by) => IsEmpty ? this : new(Left - by, Top - by, Right + by, Bottom + by);

    public bool Contains(PageBounds other) =>
        other.IsEmpty || (other.Left >= Left && other.Top >= Top && other.Right <= Right && other.Bottom <= Bottom);

    public (double X, double Y)[] Corners => [(Left, Top), (Right, Top), (Right, Bottom), (Left, Bottom)];

    /// <summary>The box around the four corners mapped through <paramref name="matrix"/>.</summary>
    public PageBounds Through(ContentTransform matrix)
    {
        if (IsEmpty)
            return this;
        var result = Empty;
        foreach (var (x, y) in Corners)
        {
            var (tx, ty) = matrix.TransformPoint(x, y);
            result = result.Add(tx, ty);
        }
        return result;
    }
}
