using System;
using System.Collections.Generic;
using System.Linq;
using Excise.Core.Primitives;
using Excise.Core.Text;

namespace Excise.Core.Redaction.Recovery;

/// <summary>
/// Where a place on one scan of a page is on another scan of it. Paper lies a little turned on the glass, so this is the
/// best fit of x' = Ax + By + C and y' = Dx + Ey + F through the words that each page has once.
/// </summary>
internal readonly record struct ScanAlignment(double A, double B, double C, double D, double E, double F)
{
    private const int FewestWords = 6;
    private const double SmallestShareInPlace = 0.6;

    /// <summary>How far a word may be off, in points: at first for a page turned by 2 degrees, at last for an inexact scan.</summary>
    private static readonly double[] Tolerances = [30, 10, 4];

    public (double X, double Y) Apply(double x, double y) => (A * x + B * y + C, D * x + E * y + F);

    public PdfRectangle Apply(PdfRectangle rect)
    {
        var (x, y) = Apply((rect.Left + rect.Right) / 2, (rect.Bottom + rect.Top) / 2);
        var (width, height) = (rect.Width * Math.Abs(A) / 2, rect.Height * Math.Abs(E) / 2);
        return new PdfRectangle(x - width, y - height, x + width, y + height);
    }

    /// <summary>Null when the words of the two pages don't move together, or too few are the same.</summary>
    public static ScanAlignment? Find(IReadOnlyList<Word> from, IReadOnlyList<Word> to)
    {
        var pairs = PageAlignment.WordsOnBoth(from, to);
        if (pairs.Count < FewestWords) return null;

        var rough = PageAlignment.Roughly(pairs);
        var alignment = new ScanAlignment(rough.ScaleX, 0, rough.ShiftX, 0, rough.ScaleY, rough.ShiftY);
        foreach (var tolerance in Tolerances)
        {
            var near = pairs.Where(pair => alignment.IsInPlace(pair, tolerance)).ToList();
            if (near.Count < FewestWords
                || Fit(near, pair => pair.To.X) is not { } x || Fit(near, pair => pair.To.Y) is not { } y)
                return null;
            alignment = new ScanAlignment(x.A, x.B, x.C, y.A, y.B, y.C);
        }

        // A mirrored or squeezed page is no scan of the same paper: the words only happen to be the same.
        if (alignment.A is < 0.5 or > 2 || alignment.E is < 0.5 or > 2) return null;
        return pairs.Count(pair => alignment.IsInPlace(pair, Tolerances[^1])) >= pairs.Count * SmallestShareInPlace ? alignment : null;
    }

    private bool IsInPlace(((double X, double Y) From, (double X, double Y) To) pair, double tolerance)
    {
        var (x, y) = Apply(pair.From.X, pair.From.Y);
        return Math.Abs(x - pair.To.X) <= tolerance && Math.Abs(y - pair.To.Y) <= tolerance;
    }

    /// <summary>Least squares for value = Ax + By + C. Null when the words stand on one line, which leaves the turn open.</summary>
    private static (double A, double B, double C)? Fit(
        List<((double X, double Y) From, (double X, double Y) To)> pairs,
        Func<((double X, double Y) From, (double X, double Y) To), double> value)
    {
        var meanX = pairs.Average(pair => pair.From.X);
        var meanY = pairs.Average(pair => pair.From.Y);
        var mean = pairs.Average(value);
        double xx = 0, xy = 0, yy = 0, xv = 0, yv = 0;
        foreach (var pair in pairs)
        {
            var (x, y, v) = (pair.From.X - meanX, pair.From.Y - meanY, value(pair) - mean);
            xx += x * x;
            xy += x * y;
            yy += y * y;
            xv += x * v;
            yv += y * v;
        }
        var determinant = xx * yy - xy * xy;
        if (determinant < 1e-3 * xx * yy || determinant <= 0) return null;
        var a = (xv * yy - yv * xy) / determinant;
        var b = (yv * xx - xv * xy) / determinant;
        return (a, b, mean - a * meanX - b * meanY);
    }
}
