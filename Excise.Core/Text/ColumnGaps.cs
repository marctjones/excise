namespace Excise.Core.Text;

/// <summary>
/// Finds the columns of tables that only have lines across: one above the headings, one below them and one at the foot,
/// as in the Federal Register and in many reports (#2621). A column ends where a strip stays free of ink down the whole
/// table.
/// </summary>
internal static class ColumnGaps
{
    private const int MostHeadingLines = 10;
    private const double SameEnd = 3;

    /// <returns>The lines across each table, with lines down put where its columns meet.</returns>
    public static List<(List<Rule> Across, List<Rule> Down)> Find(List<Rule> across, List<Glyph> glyphs)
    {
        var tables = new List<(List<Rule> Across, List<Rule> Down)>();
        if (across.Count < 3 || glyphs.Count == 0) return tables;
        var size = glyphs.Select(g => g.Box.Height).Order().ElementAt(glyphs.Count / 2);
        foreach (var rules in across.GroupBy(rule => across.First(other => HaveSameEnds(other, rule))))
        {
            var lines = rules.OrderByDescending(rule => rule.At).ToList();
            for (var i = 0; i + 2 < lines.Count; i++)
            {
                var (top, middle, foot) = (lines[i], lines[i + 1], lines[i + 2]);
                if (top.At - middle.At > MostHeadingLines * 1.5 * size) continue;
                var headings = Between(glyphs, top, middle);
                var gaps = GapsIn(Between(glyphs, middle, foot), headings, size);
                if (gaps.Count == 0 || headings.Select(g => ColumnOf(g, gaps)).Distinct().Count() < 2) continue;
                // Shorter lines stand below a heading over several columns.
                var own = across.FindAll(rule => rule.At <= top.At && rule.At >= foot.At && rule.From >= top.From - SameEnd && rule.To <= top.To + SameEnd);
                if (own.Count == 3 && LineBelowSharedHeading(headings, gaps, middle) is { } line) own.Add(line);
                tables.Add((own, LinesDown(gaps, own, glyphs)));
                i++;
            }
        }
        return tables;
    }

    private static bool HaveSameEnds(Rule a, Rule b) => Math.Abs(a.From - b.From) <= SameEnd && Math.Abs(a.To - b.To) <= SameEnd;

    private static List<Glyph> Between(List<Glyph> glyphs, Rule top, Rule foot) =>
        glyphs.FindAll(g => g.Y < top.At && g.Y > foot.At && g.X > top.From && g.X < top.To);

    private static int ColumnOf(Glyph glyph, List<double> gaps) => gaps.Count(gap => gap < glyph.X);

    private static IEnumerable<List<Glyph>> LinesOf(List<Glyph> glyphs) =>
        glyphs.GroupBy(g => Math.Round(g.Letter.StartY)).OrderByDescending(line => line.Key).Select(line => line.ToList());

    /// <summary>The middle of each strip without ink between two columns; none when what stands there is no table.</summary>
    private static List<double> GapsIn(List<Glyph> body, List<Glyph> headings, double size)
    {
        // Stars stand for rows that a law leaves out, at even distances over the whole width.
        var lines = LinesOf(body).Where(line => line.Exists(g => g.Letter.Value != "*")).ToList();
        var gaps = new List<double>();
        var right = double.PositiveInfinity;
        foreach (var glyph in lines.SelectMany(line => line).OrderBy(g => g.Box.Left))
        {
            if (glyph.Box.Left - right > 0.8 * size) gaps.Add(BesideHeadings(right, glyph.Box.Left, headings));
            right = right < double.PositiveInfinity ? Math.Max(right, glyph.Box.Right) : glyph.Box.Right;
        }
        // The cells of a row stand on one line.
        var shared = lines.Count(line => line.Select(g => ColumnOf(g, gaps)).Distinct().Count() > 1);
        var first = lines.Count(line => line.Exists(g => ColumnOf(g, gaps) == 0));
        return shared > 1 && 2 * shared >= first && !IsText(lines, gaps) ? gaps : [];
    }

    /// <summary>The middle of the widest free part of a gap. A heading can reach further than the figures below it.</summary>
    private static double BesideHeadings(double from, double to, List<Glyph> headings)
    {
        var (middle, widest, right) = ((from + to) / 2, 0.0, from);
        // The first of several lines can hold a heading over more columns.
        foreach (var box in LinesOf(headings).Reverse().SkipLast(1).DefaultIfEmpty(headings).SelectMany(line => line)
                     .Where(g => g.Box.Right > from && g.Box.Left < to).OrderBy(g => g.Box.Left).Select(g => g.Box).Append(new(to, 0, to, 0)))
        {
            if (box.Left - right > widest) (middle, widest) = ((box.Left + right) / 2, box.Left - right);
            right = Math.Max(right, box.Right);
        }
        return middle;
    }

    /// <summary>Text in columns fills each of them, line after line.</summary>
    private static bool IsText(List<List<Glyph>> lines, List<double> gaps)
    {
        var columns = lines.SelectMany(line => line.GroupBy(g => ColumnOf(g, gaps))).GroupBy(piece => piece.Key).ToList();
        return columns.TrueForAll(column => column.Count() > 5 && column.Select(piece => piece.Count()).Order().ElementAt(column.Count() / 2) > 25);
    }

    /// <summary>
    /// A heading over several columns, with one for each below it: "By fiscal year" over the years. No line is
    /// drawn between them, so this gives one.
    /// </summary>
    private static Rule? LineBelowSharedHeading(List<Glyph> headings, List<double> gaps, Rule middle)
    {
        var lines = LinesOf(headings).ToList();
        if (lines.Count < 2 || !gaps.Exists(gap => RunsOver(lines[0], gap)) || RunsOver(lines[0], gaps[0])
            || lines.Skip(1).Any(line => gaps.Exists(gap => RunsOver(line, gap)))) return null;
        return new Rule((lines[0].Min(g => g.Box.Bottom) + lines[1].Max(g => g.Box.Top)) / 2, gaps[0], middle.To);
    }

    /// <summary>A line down at each gap, except where a heading runs over it.</summary>
    private static List<Rule> LinesDown(List<double> gaps, List<Rule> across, List<Glyph> glyphs)
    {
        var levels = across.Select(rule => rule.At).OrderDescending().ToList();
        var down = new List<Rule>();
        foreach (var gap in gaps)
        {
            for (var i = 0; i + 1 < levels.Count; i++)
            {
                var (top, foot) = (levels[i], levels[i + 1]);
                var beside = glyphs.FindAll(g => g.Y < top && g.Y > foot);
                if (!RunsOver(beside, gap)) down.Add(new Rule(gap, foot, top));
            }
        }
        return down;
    }

    /// <summary>Whether a word, or two with only a space between them, stands over the gap.</summary>
    private static bool RunsOver(List<Glyph> glyphs, double gap)
    {
        foreach (var line in LinesOf(glyphs))
        {
            var left = line.Where(g => g.X < gap && g.Letter.Value != "*").Select(g => (double?)g.Box.Right).Max();
            var right = line.Where(g => g.X >= gap && g.Letter.Value != "*").Select(g => (double?)g.Box.Left).Min();
            if (left > gap || right < gap || right - left < 0.35 * line[0].Box.Height) return true;
        }
        return false;
    }
}
