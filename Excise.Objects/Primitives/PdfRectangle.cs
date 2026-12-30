namespace Excise.Objects.Primitives;

/// <summary>
/// A rectangle in PDF coordinates (bottom-left origin).
/// </summary>
public readonly record struct PdfRectangle(double Left, double Bottom, double Right, double Top)
{
    /// <summary>
    /// Width of the rectangle.
    /// </summary>
    public double Width => Math.Abs(Right - Left);

    /// <summary>
    /// Height of the rectangle.
    /// </summary>
    public double Height => Math.Abs(Top - Bottom);

    /// <summary>
    /// Create a rectangle from an array.
    /// </summary>
    public static PdfRectangle FromArray(PdfArray arr)
    {
        if (arr.Count != 4)
            throw new ArgumentException("Rectangle array must have 4 elements");

        return new PdfRectangle(
            arr.GetDirectNumber(0),
            arr.GetDirectNumber(1),
            arr.GetDirectNumber(2),
            arr.GetDirectNumber(3)
        );
    }

    /// <summary>
    /// Normalize the rectangle (ensure Left &lt; Right and Bottom &lt; Top).
    /// </summary>
    public PdfRectangle Normalize()
    {
        return new PdfRectangle(
            Math.Min(Left, Right),
            Math.Min(Bottom, Top),
            Math.Max(Left, Right),
            Math.Max(Bottom, Top)
        );
    }

    /// <summary>
    /// Check if this rectangle intersects with another rectangle.
    /// </summary>
    public bool IntersectsWith(PdfRectangle other)
    {
        var a = Normalize();
        var b = other.Normalize();
        return a.Left < b.Right && a.Right > b.Left &&
               a.Bottom < b.Top && a.Top > b.Bottom;
    }

    /// <summary>True when <paramref name="other"/> lies within this rectangle, edges included.</summary>
    internal bool Contains(PdfRectangle other)
    {
        var a = Normalize();
        var b = other.Normalize();
        return b.Left >= a.Left && b.Right <= a.Right && b.Bottom >= a.Bottom && b.Top <= a.Top;
    }

    /// <summary>
    /// Check if a point is contained within this rectangle.
    /// </summary>
    public bool Contains(double x, double y)
    {
        var norm = Normalize();
        return x >= norm.Left && x <= norm.Right &&
               y >= norm.Bottom && y <= norm.Top;
    }

    /// <inheritdoc />
    public override string ToString() => $"[{Left:F2}, {Bottom:F2}, {Right:F2}, {Top:F2}]";
}
