using Excise.Core.Document;
using Excise.Core.Graphics;

namespace Excise.Core.Text;

/// <summary>
/// Reading order for pages set in columns of running text (#2619). A gutter here is a strip that
/// stays free of ink down many lines with running text on both sides, and it has a top and a
/// bottom: a page header, a footer or a wide heading ends it instead of hiding it. That finds
/// the narrow gutters of newspaper-style pages (12 points on the IRS instructions, less than
/// <see cref="TextSelectionEngine.EstimateColumnGap"/> asks for), because the word gaps of
/// justified text can be that wide on one line but never line up down a column.
/// Used for selection and copy only; <c>PdfPage.Text</c>, which redaction searches, does not
/// come through here.
/// </summary>
internal static class ProseColumns
{
    /// <summary>Lines of text a gutter needs on each side.</summary>
    private const int MinimumLines = 6;

    /// <summary>Letters a line needs, at the median, for its side to be running text and not table cells.</summary>
    private const int MinimumProseLetters = 12;

    /// <summary>How much of its column a line must fill to count as a full line of running text.</summary>
    private const double FullLineShare = 0.7;

    /// <summary>A stretch of one line with no gap as wide as a gutter.</summary>
    private readonly record struct Fragment(double Left, double Right, double Bottom, double Top, int Letters)
    {
        public double CentreY => (Bottom + Top) * 0.5;
    }

    private readonly record struct Gutter(double X, double Bottom, double Top)
    {
        public double Height => Top - Bottom;
    }

    /// <summary>
    /// <paramref name="letters"/> column by column, or null when the page has no such gutter
    /// and the caller's own ordering stands.
    /// </summary>
    public static List<Letter>? TrySort(IReadOnlyList<Letter> letters)
    {
        // Copy puts right-to-left lines back in order by their height on the page, so column
        // order would not survive it.
        if (letters.Any(l => TextSelectionEngine.ContainsStrongRtl(l.Value)))
            return null;

        var minimumWidth = MinimumGutterWidth(letters);
        if (minimumWidth <= 0 || FindTallestGutter(letters, minimumWidth) is not { } gutter)
            return null;

        var result = new List<Letter>(letters.Count);
        Append(letters, gutter, minimumWidth, result);
        return result;
    }

    /// <summary>Above the gutter, left of it, right of it, then below it.</summary>
    private static void Append(
        IReadOnlyList<Letter> letters, Gutter gutter, double minimumWidth, List<Letter> result)
    {
        var parts = new[] { new List<Letter>(), new List<Letter>(), new List<Letter>(), new List<Letter>() };
        foreach (var letter in letters)
        {
            var r = letter.GlyphRectangle;
            var y = (r.Bottom + r.Top) * 0.5;
            var part = y > gutter.Top ? 0 : y < gutter.Bottom ? 3 : (r.Left + r.Right) * 0.5 < gutter.X ? 1 : 2;
            parts[part].Add(letter);
        }

        foreach (var part in parts)
        {
            // Both sides of a gutter hold text, so every part is smaller than the whole.
            if (FindTallestGutter(part, minimumWidth) is { } inner)
                Append(part, inner, minimumWidth, result);
            else
                result.AddRange(TextSelectionEngine.SortSimple(part));
        }
    }

    private static double MinimumGutterWidth(IReadOnlyList<Letter> letters) =>
        // Half of what a gutter needs when its width is the only evidence.
        TextSelectionEngine.EstimateColumnGap(letters) is var gap && double.IsFinite(gap) ? gap * 0.5 : 0;

    private static Gutter? FindTallestGutter(IReadOnlyList<Letter> letters, double minimumWidth)
    {
        var fragments = Fragments(letters, minimumWidth);
        if (fragments.Count < MinimumLines * 2)
            return null;

        Gutter? best = null;
        foreach (var x in ColumnLeftEdges(fragments))
        {
            foreach (var gutter in ClearStrips(fragments, x, minimumWidth))
            {
                if ((best is null || gutter.Height > best.Value.Height) && HasProseOnBothSides(fragments, gutter))
                    best = gutter;
            }
        }
        return best;
    }

    private static List<Fragment> Fragments(IReadOnlyList<Letter> letters, double minimumWidth)
    {
        var result = new List<Fragment>();
        // A space at the end of a line reaches into the gutter but leaves no ink there.
        var ink = letters.Where(l => !string.IsNullOrWhiteSpace(l.Value)).ToList();
        foreach (var line in TextSelectionEngine.GroupIntoLines(ink))
        {
            line.Sort(static (a, b) => a.GlyphRectangle.Left.CompareTo(b.GlyphRectangle.Left));
            Fragment? open = null;
            foreach (var letter in line)
            {
                var r = letter.GlyphRectangle;
                if (open is { } f && r.Left - f.Right < minimumWidth)
                {
                    open = new Fragment(f.Left, Math.Max(f.Right, r.Right),
                        Math.Min(f.Bottom, r.Bottom), Math.Max(f.Top, r.Top), f.Letters + 1);
                    continue;
                }
                if (open is { } done) result.Add(done);
                open = new Fragment(r.Left, r.Right, r.Bottom, r.Top, 1);
            }
            if (open is { } last) result.Add(last);
        }
        return result;
    }

    /// <summary>X positions where enough fragments start to be the left edge of a column.</summary>
    private static List<double> ColumnLeftEdges(List<Fragment> fragments)
    {
        var lefts = fragments.Select(f => f.Left).OrderBy(x => x).ToList();
        var result = new List<double>();
        for (var i = 0; i < lefts.Count;)
        {
            var end = i;
            while (end < lefts.Count && lefts[end] - lefts[i] <= 1.0) end++;
            if (end - i >= MinimumLines / 2) result.Add(lefts[i]);
            i = end;
        }
        return result;
    }

    /// <summary>The stretches of the strip left of <paramref name="x"/> that no fragment crosses.</summary>
    private static IEnumerable<Gutter> ClearStrips(List<Fragment> fragments, double x, double width)
    {
        var centre = x - width * 0.5;
        var top = double.PositiveInfinity;
        foreach (var f in fragments
                     .Where(f => f.Left < x - 0.01 && f.Right > x - width + 0.01)
                     .OrderByDescending(f => f.CentreY))
        {
            if (Trim(fragments, centre, f.Top, top) is { } strip) yield return strip;
            top = Math.Min(top, f.Bottom);
        }
        if (Trim(fragments, centre, double.NegativeInfinity, top) is { } lowest) yield return lowest;
    }

    /// <summary>
    /// The strip cut down to the text beside it. A line or two standing well apart at either end is
    /// a page header or footer whose own gap happens to fall here, not part of the columns.
    /// </summary>
    private static Gutter? Trim(List<Fragment> fragments, double x, double bottom, double top)
    {
        var beside = fragments
            .Where(f => f.CentreY > bottom && f.CentreY < top)
            .OrderByDescending(f => f.CentreY).ToList();
        if (beside.Count < MinimumLines * 2) return null;

        var height = beside.Select(f => f.Top - f.Bottom).OrderBy(h => h).ElementAt(beside.Count / 2);
        int first = 0, last = beside.Count - 1;
        for (var i = 1; i < beside.Count && beside[0].CentreY - beside[i - 1].CentreY <= height * 3; i++)
        {
            if (beside[i - 1].CentreY - beside[i].CentreY > height * 3) { first = i; break; }
        }
        for (var i = beside.Count - 2; i >= first && beside[i + 1].CentreY - beside[^1].CentreY <= height * 3; i--)
        {
            if (beside[i].CentreY - beside[i + 1].CentreY > height * 3) { last = i; break; }
        }
        return new Gutter(x, beside[last].CentreY - 0.5, beside[first].CentreY + 0.5);
    }

    private static bool HasProseOnBothSides(List<Fragment> fragments, Gutter gutter)
    {
        var beside = fragments.Where(f => f.CentreY >= gutter.Bottom && f.CentreY <= gutter.Top).ToList();
        var left = beside.Where(f => f.Right <= gutter.X).ToList();
        var right = beside.Where(f => f.Left >= gutter.X).ToList();
        // Of several columns on a side, the one against the gutter decides.
        return IsProse(left.Where(l => !left.Any(o => o.Left >= l.Right && SameLine(o, l))).ToList()) &&
               IsProse(right.Where(r => !right.Any(o => o.Right <= r.Left && SameLine(o, r))).ToList());
    }

    private static bool SameLine(Fragment a, Fragment b) =>
        Math.Abs(a.CentreY - b.CentreY) <= 0.5 * Math.Min(a.Top - a.Bottom, b.Top - b.Bottom);

    private static bool IsProse(List<Fragment> column)
    {
        if (column.Count < MinimumLines) return false;
        var counts = column.Select(f => f.Letters).OrderBy(n => n).ToList();
        if (counts[counts.Count / 2] < MinimumProseLetters) return false;

        // The ninth-tenth widest line stands for the column width, so one odd line does not.
        var widths = column.Select(f => f.Right - f.Left).OrderBy(w => w).ToList();
        var columnWidth = widths[(int)((widths.Count - 1) * 0.9)];
        return widths.Count(w => w >= columnWidth * FullLineShare) * 2 >= widths.Count;
    }
}
