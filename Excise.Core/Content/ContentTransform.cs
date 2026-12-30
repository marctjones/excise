using Excise.Core.Primitives;

namespace Excise.Core.Graphics;

/// <summary>
/// A PDF transformation matrix [A B C D E F] (§8.3.4), page-space CTM shape:
/// (x', y') = (A·x + C·y + E, B·x + D·y + F).
/// </summary>
public readonly record struct ContentTransform(
    double A, double B, double C, double D, double E, double F)
{
    /// <summary>The identity matrix. <c>default</c> is the ZERO matrix.</summary>
    internal static ContentTransform Identity => new(1, 0, 0, 1, 0, 0);

    /// <summary>
    /// A six-number <c>/Matrix</c> array; identity when absent or short. A number may be an indirect object
    /// of <paramref name="document"/>, and a non-number reads as the identity's. Drawing, text extraction
    /// and redaction must place a form alike, or a mark over its text misses it.
    /// </summary>
    internal static ContentTransform FromArray(PdfArray? array, Document.PdfDocument? document)
    {
        if (array == null || array.Count < 6) return Identity;
        double At(int i, double fallback = 0) => array.NumberAt(i, document, fallback);
        return new(At(0, 1), At(1), At(2), At(3, 1), At(4), At(5));
    }

    /// <summary>
    /// This matrix followed by <paramref name="other"/>: applying the result maps
    /// a point through this and then through <paramref name="other"/>. A
    /// <c>cm</c> folds in as <c>local.Multiply(ctm)</c> (§8.3.4).
    /// </summary>
    internal ContentTransform Multiply(ContentTransform other) => new(
        A * other.A + B * other.C,
        A * other.B + B * other.D,
        C * other.A + D * other.C,
        C * other.B + D * other.D,
        E * other.A + F * other.C + other.E,
        E * other.B + F * other.D + other.F);

    /// <summary>Axis-aligned extent of the four corners of <paramref name="rect"/> mapped through this matrix.</summary>
    internal PdfRectangle TransformBounds(PdfRectangle rect)
    {
        var (x0, y0) = TransformPoint(rect.Left, rect.Bottom);
        var (x1, y1) = TransformPoint(rect.Right, rect.Bottom);
        var (x2, y2) = TransformPoint(rect.Left, rect.Top);
        var (x3, y3) = TransformPoint(rect.Right, rect.Top);
        return new PdfRectangle(
            Math.Min(Math.Min(x0, x1), Math.Min(x2, x3)),
            Math.Min(Math.Min(y0, y1), Math.Min(y2, y3)),
            Math.Max(Math.Max(x0, x1), Math.Max(x2, x3)),
            Math.Max(Math.Max(y0, y1), Math.Max(y2, y3)));
    }

    /// <summary>Where an image lands: §8.9.5 maps every image onto the unit square.</summary>
    internal PdfRectangle UnitSquareBounds() => TransformBounds(new PdfRectangle(0, 0, 1, 1));

    internal bool TryInvert(out ContentTransform inverse)
    {
        var determinant = A * D - B * C;
        if (Math.Abs(determinant) < 1e-12)
        {
            inverse = default;
            return false;
        }

        inverse = new ContentTransform(
            D / determinant,
            -B / determinant,
            -C / determinant,
            A / determinant,
            (C * F - D * E) / determinant,
            (B * E - A * F) / determinant);
        return true;
    }

    /// <summary>
    /// Applies this matrix to a point: (x', y') = (A·x + C·y + E, B·x + D·y + F).
    /// Public so callers resolving page-space coordinates from
    /// <see cref="ContentOperator.GraphicsTransform"/> use the library's
    /// implementation instead of re-deriving it (issue #1436).
    /// </summary>
    public (double X, double Y) TransformPoint(double x, double y) =>
        (x * A + y * C + E, x * B + y * D + F);
}
