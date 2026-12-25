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
/// Failing that, a short bulleted list beside running text or another list is told apart from it
/// too (#2675), but only over the lines beside the list.
/// Used for selection, copy and the text a drawn redaction mark lists
/// (<see cref="TextSelectionEngine.SelectInRectangle"/>); <c>PdfPage.Text</c>, which search and
/// redaction by term read, does not come through here.
/// </summary>
internal static class ProseColumns
{
    /// <summary>Lines of text a gutter needs on each side.</summary>
    private const int MinimumLines = 6;

    /// <summary>
    /// Bulleted lines that make a list, which may be shorter than running text. Only a bullet
    /// counts: numbers and dashes also start table cells, and forms use a black square as a tick box.
    /// </summary>
    private const int MinimumBullets = 3;

    // The last two are the private codes of Word's bullets from the Symbol and Wingdings fonts.
    private const string Bullets = "•‣◦⁃∙▪●◆►\uF0B7\uF0A7";

    /// <summary>The widest space between a bullet and its text, in letter heights.</summary>
    private const double MaximumBulletIndent = 4;

    /// <summary>Letters a line needs, at the median, for its side to be running text and not table cells.</summary>
    private const int MinimumProseLetters = 12;

    /// <summary>How much of its column a line must fill to count as a full line of running text.</summary>
    private const double FullLineShare = 0.7;

    /// <summary>
    /// A stretch of one line with no gap as wide as a gutter, except the one after its bullet.
    /// </summary>
    private readonly record struct Fragment(
        double Left, double Right, double Bottom, double Top, int Letters, bool StartsWithBullet)
    {
        public double CentreY => (Bottom + Top) * 0.5;

        public bool IsBulletedLine => StartsWithBullet && Letters > 1;
    }

    private readonly record struct Gutter(double X, double Bottom, double Top)
    {
        public double Height => Top - Bottom;
    }

    /// <summary>
    /// <paramref name="letters"/> column by column, or null when the page has no such gutter
    /// and the caller's own ordering stands.
    /// </summary>
    /// <param name="letters">The page's letters.</param>
    /// <param name="byLists">
    /// Whether a bulleted list is enough where no gutter has running text on both sides.
    /// </param>
    public static List<Letter>? TrySort(IReadOnlyList<Letter> letters, bool byLists)
    {
        // Copy puts right-to-left lines back in order by their height on the page, so column
        // order would not survive it.
        if (letters.Any(l => TextSelectionEngine.ContainsStrongRtl(l.Value)))
            return null;

        var minimumWidth = MinimumGutterWidth(letters);
        if (minimumWidth <= 0 || FindTallestGutter(letters, minimumWidth, byLists) is not { } gutter)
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
            if (FindTallestGutter(part, minimumWidth, byLists: true) is { } inner)
                Append(part, inner, minimumWidth, result);
            else
                result.AddRange(TextSelectionEngine.SortSimple(part));
        }
    }

    private static double MinimumGutterWidth(IReadOnlyList<Letter> letters) =>
        // Half of what a gutter needs when its width is the only evidence.
        TextSelectionEngine.EstimateColumnGap(letters) is var gap && double.IsFinite(gap) ? gap * 0.5 : 0;

    private static Gutter? FindTallestGutter(IReadOnlyList<Letter> letters, double minimumWidth, bool byLists)
    {
        var fragments = Fragments(letters, minimumWidth);
        if (fragments.Count < MinimumBullets * 2)
            return null;

        var strips = ColumnLeftEdges(fragments)
            .Concat(ColumnRightEdges(fragments).Select(x => x + minimumWidth))
            .SelectMany(x => ClearStrips(fragments, x, minimumWidth))
            .OrderByDescending(strip => strip.Height)
            .ToList();
        foreach (var strip in strips)
        {
            var (left, right) = SidesOf(fragments, strip);
            if (IsProse(left) && IsProse(right)) return strip;
        }
        if (!byLists) return null;
        return strips.SelectMany(strip => BesideLists(fragments, strip))
            .OrderByDescending(gutter => gutter.Height)
            .Cast<Gutter?>()
            .FirstOrDefault();
    }

    /// <summary>
    /// The parts of <paramref name="strip"/> beside a bulleted list with running text or another
    /// list across from it. Each part goes on over the lines that have nothing across from them, so
    /// a column does not stop where the list beside it starts.
    /// </summary>
    private static IEnumerable<Gutter> BesideLists(List<Fragment> fragments, Gutter strip)
    {
        var (left, right) = SidesOf(fragments, strip);
        foreach (var (side, across) in new[] { (left, right), (right, left) })
        {
            foreach (var (first, last) in ListsIn(side))
            {
                // Lines across from the first and last may sit a little higher or lower.
                var ends = across.Where(f => SameLine(f, first) || SameLine(f, last))
                    .Append(first).Append(last).Select(f => f.CentreY).ToList();
                var list = strip with { Bottom = ends.Min() - 0.5, Top = ends.Max() + 0.5 };
                var facing = Within(across, list);
                if (!IsMostlyBulleted(Within(side, list)) ||
                    !(IsMostlyBulleted(facing) || (IsProse(across) && IsProse(facing, MinimumBullets))))
                    continue;

                var paired = left.Where(l => right.Any(r => SameLine(l, r))).ToList();
                var above = paired.Where(f => f.CentreY > list.Top).Select(f => f.Bottom);
                var below = paired.Where(f => f.CentreY < list.Bottom).Select(f => f.Top);
                yield return strip with
                {
                    Bottom = below.Append(strip.Bottom).Max(),
                    Top = above.Append(strip.Top).Min(),
                };
            }
        }
    }

    /// <summary>
    /// The first and last line of each list in a column: bulleted lines and the lines between or
    /// after them that start further right, with no wide space between two lines.
    /// </summary>
    private static IEnumerable<(Fragment First, Fragment Last)> ListsIn(List<Fragment> column)
    {
        Fragment? first = null;
        Fragment last = default;
        foreach (var line in column.OrderByDescending(f => f.CentreY))
        {
            if (first is { } start && line.Left > start.Left - 1 &&
                (line.IsBulletedLine || line.Left > start.Left + 1) &&
                last.CentreY - line.CentreY <= 3 * (last.Top - last.Bottom))
            {
                last = line;
                continue;
            }
            if (first is { } done) yield return (done, last);
            first = line.IsBulletedLine ? line : null;
            last = line;
        }
        if (first is { } open) yield return (open, last);
    }

    private static List<Fragment> Within(List<Fragment> column, Gutter part) =>
        column.Where(f => f.CentreY >= part.Bottom && f.CentreY <= part.Top).ToList();

    private static List<Fragment> Fragments(IReadOnlyList<Letter> letters, double minimumWidth)
    {
        var result = new List<Fragment>();
        // A space at the end of a line reaches into the gutter but leaves no ink there.
        var ink = letters.Where(l => !string.IsNullOrWhiteSpace(l.Value)).ToList();
        foreach (var line in TextSelectionEngine.GroupIntoLines(ink, byDrawnSize: true))
        {
            line.Sort(static (a, b) => a.GlyphRectangle.Left.CompareTo(b.GlyphRectangle.Left));
            Fragment? open = null;
            foreach (var letter in line)
            {
                var r = letter.GlyphRectangle;
                var isBullet = IsBullet(letter);
                if (open is { } f && (r.Left - f.Right < minimumWidth || IsTextOfBullet(f, letter, isBullet)))
                {
                    open = new Fragment(f.Left, Math.Max(f.Right, r.Right),
                        Math.Min(f.Bottom, r.Bottom), Math.Max(f.Top, r.Top), f.Letters + 1, f.StartsWithBullet);
                    continue;
                }
                if (open is { } done) result.Add(done);
                open = new Fragment(r.Left, r.Right, r.Bottom, r.Top, 1, isBullet);
            }
            if (open is { } last) result.Add(last);
        }
        return result;
    }

    /// <summary>
    /// One side of a gutter with the pieces of each justified line put together again (#2784). A wide
    /// space is one between words when more lines of that side run across it than break there; the
    /// spaces between columns and between cells stand under each other instead.
    /// </summary>
    private static List<Fragment> WholeLines(List<Fragment> side)
    {
        var result = new List<Fragment>();
        // The number of a footnote, or a mark drawn over a line, is no line of its own.
        foreach (var f in side.Where(f => !side.Any(o => o.Letters > f.Letters && o.Left <= f.Left && o.Right >= f.Right && SameLine(o, f))))
        {
            if (result.Count > 0 && result[^1] is var open && f.Left > open.Right && SameLine(open, f) && IsWordSpace(open.Right, f.Left))
                result[^1] = new Fragment(open.Left, f.Right, Math.Min(open.Bottom, f.Bottom), Math.Max(open.Top, f.Top),
                    open.Letters + f.Letters, open.StartsWithBullet);
            else
                result.Add(f);
        }
        return result;

        bool IsWordSpace(double from, double to)
        {
            var (across, breaks) = (0, 0);
            for (var i = 0; i < side.Count; i++)
            {
                if (side[i].Left <= from && side[i].Right >= to) across++;
                else if (i > 0 && side[i - 1].Right < to && side[i].Left > from && SameLine(side[i - 1], side[i])) breaks++;
            }
            return across > breaks;
        }
    }

    private static bool IsBullet(Letter letter) =>
        letter.Value.Length == 1 && Bullets.Contains(letter.Value[0], StringComparison.Ordinal);

    /// <summary>
    /// Whether <paramref name="letter"/> begins the text of the lone bullet <paramref name="open"/>.
    /// The space between them can be as wide as a gutter and lines up down a list just as one does.
    /// </summary>
    private static bool IsTextOfBullet(Fragment open, Letter letter, bool isBullet) =>
        open.StartsWithBullet && open.Letters == 1 && !isBullet &&
        letter.GlyphRectangle.Left - open.Right < MaximumBulletIndent * letter.GlyphRectangle.Height;

    /// <summary>
    /// X positions where enough fragments start to be the left edge of a column. One bullet is
    /// enough: a list of a few long items has more lines starting at its text than at its bullets.
    /// </summary>
    private static List<double> ColumnLeftEdges(List<Fragment> fragments)
    {
        var starts = fragments.OrderBy(f => f.Left).ToList();
        var result = new List<double>();
        for (var i = 0; i < starts.Count;)
        {
            var end = i;
            var hasBullet = false;
            while (end < starts.Count && starts[end].Left - starts[i].Left <= 1.0)
                hasBullet |= starts[end++].IsBulletedLine;
            if (hasBullet || end - i >= MinimumLines / 2) result.Add(starts[i].Left);
            i = end;
        }
        return result;
    }

    /// <summary>
    /// X positions where enough fragments end to be the right edge of a justified column. In a statute the
    /// column to the right of it may have no line at its own left edge but a heading, because every
    /// clause is set in (#2789).
    /// </summary>
    private static List<double> ColumnRightEdges(List<Fragment> fragments)
    {
        var ends = fragments.Select(f => f.Right).OrderDescending().ToList();
        var result = new List<double>();
        for (var i = 0; i < ends.Count;)
        {
            var count = ends.Skip(i).TakeWhile(right => ends[i] - right <= 1.0).Count();
            if (count >= MinimumLines) result.Add(ends[i]);
            i += count;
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
        if (beside.Count < MinimumBullets * 2) return null;

        var height = beside.Select(f => f.Top - f.Bottom).OrderBy(h => h).ElementAt(beside.Count / 2);
        var edge = height * 1.5; // two lines; three or more are a paragraph of the columns (#2784)
        int first = 0, last = beside.Count - 1;
        for (var i = 1; i < beside.Count && beside[0].CentreY - beside[i - 1].CentreY <= edge; i++)
        {
            if (beside[i - 1].CentreY - beside[i].CentreY > height * 3) { first = i; break; }
        }
        for (var i = beside.Count - 2; i >= first && beside[i + 1].CentreY - beside[^1].CentreY <= edge; i--)
        {
            if (beside[i].CentreY - beside[i + 1].CentreY > height * 3) { last = i; break; }
        }
        // From the top of its first line to the foot of its last: the smaller capitals of a heading have
        // their middle lower than the line they stand in (#2785).
        return new Gutter(x, beside[last].Bottom, beside[first].Top);
    }

    /// <summary>What stands on each side of a gutter; of several columns, the one against it.</summary>
    private static (List<Fragment> Left, List<Fragment> Right) SidesOf(List<Fragment> fragments, Gutter gutter)
    {
        var beside = Within(fragments, gutter);
        var left = WholeLines(beside.Where(f => f.Right <= gutter.X).ToList());
        var right = WholeLines(beside.Where(f => f.Left >= gutter.X).ToList());
        return (left.Where(l => !left.Any(o => o.Left >= l.Right && SameLine(o, l))).ToList(),
            right.Where(r => !right.Any(o => o.Right <= r.Left && SameLine(o, r))).ToList());
    }

    private static bool IsMostlyBulleted(List<Fragment> lines) =>
        lines.Count(f => f.IsBulletedLine) is var bulleted &&
        bulleted >= MinimumBullets && bulleted * 2 >= lines.Count;

    private static bool SameLine(Fragment a, Fragment b) =>
        Math.Abs(a.CentreY - b.CentreY) <= 0.5 * Math.Min(a.Top - a.Bottom, b.Top - b.Bottom);

    private static bool IsProse(List<Fragment> column, int minimumLines = MinimumLines)
    {
        if (column.Count < minimumLines) return false;
        var counts = column.Select(f => f.Letters).OrderBy(n => n).ToList();
        if (counts[counts.Count / 2] < MinimumProseLetters) return false;

        // The ninth-tenth widest line stands for the column width, so one odd line does not.
        var widths = column.Select(f => f.Right - f.Left).OrderBy(w => w).ToList();
        var columnWidth = widths[(int)((widths.Count - 1) * 0.9)];
        return widths.Count(w => w >= columnWidth * FullLineShare) * 2 >= widths.Count;
    }
}
