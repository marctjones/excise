using Excise.Objects.Primitives;

namespace Excise.Content.Text.Search;

/// <summary>Where a match is on its page, to tell whether two matches are the same word.</summary>
internal static class MatchPlace
{
    /// <summary>Two matches whose centres are this close are one word drawn twice (#1101).</summary>
    internal const double OverprintTolerance = 2.0;

    internal static (double X, double Y) CentreOf(PdfRectangle box) =>
        ((box.Left + box.Right) / 2, (box.Bottom + box.Top) / 2);

    internal static bool Near((double X, double Y) a, (double X, double Y) b, double tolerance) =>
        Math.Abs(a.X - b.X) <= tolerance && Math.Abs(a.Y - b.Y) <= tolerance;
}
