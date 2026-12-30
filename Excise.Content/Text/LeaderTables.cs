using System.Globalization;
using Excise.Core.Graphics;

namespace Excise.Core.Text;

/// <summary>
/// Finds tables of two columns that rows of dots lead across, without lines, as the tax tables of the US Code
/// are (#2621): "Not over $36,900 ........ 15% of taxable income." The dots all end at one place, which is where the
/// second column starts. Tables of contents are not tables.
/// </summary>
internal static class LeaderTables
{
    private const int MinimumDots = 4;
    private const double LargestSpace = 2.5; // between words, in letter heights
    private const double WordSpace = 0.5; // the widest usual one; the gutter of a law's page can be narrower than a letter is high
    private const int MostLinesApart = 16; // rows without dots can stand between those that have them

    /// <summary>A line with dots that lead to more text: where the row starts, and where the dots end.</summary>
    private sealed record LeaderLine(int Line, double Left, double End);

    /// <param name="Text">The letters of one line across the page, from left to right.</param>
    private sealed record PageLine(double Y, List<Glyph> Text);

    /// <returns>The cells of each table, by letter.</returns>
    public static List<List<(Glyph Glyph, TablePlace Place)>> Find(List<Glyph> glyphs)
    {
        var tables = new List<List<(Glyph Glyph, TablePlace Place)>>();
        if (glyphs.Count == 0) return tables;
        var size = Glyph.SizeOf(glyphs);
        if (!HasLeaders(glyphs, size)) return tables;
        var lines = Lines(glyphs, size);
        var leaders = lines.SelectMany((line, i) => LeadersIn(line, i, size)).ToList();
        foreach (var group in Groups(leaders))
            if (new Reader(lines, group, size).Read() is { } table) tables.Add(table);
        return tables;
    }

    /// <summary>A dot, or the sign that stands for one where a font doesn't say what it draws.</summary>
    public static bool IsDot(char character) => character is '.' or '…' or '\uFFFD';

    private static bool IsDot(Glyph glyph) => IsDot(glyph.Letter);

    private static bool IsDot(Letter letter) => letter.Value.Length == 1 && IsDot(letter.Value[0]);

    /// <summary>Whether a page has enough dots for a table. Most don't, and need no closer look.</summary>
    public static bool MayHaveTables(IReadOnlyList<Letter> letters)
    {
        var dots = 0;
        foreach (var letter in letters)
            if (IsDot(letter) && ++dots == 2 * MinimumDots) return true;
        return false;
    }

    /// <summary>Whether enough dots stand on one line, two times. The dots of sentences are spread over the page.</summary>
    private static bool HasLeaders(List<Glyph> glyphs, double size)
    {
        var heights = glyphs.FindAll(g => IsDot(g)).ConvertAll(g => g.Letter.StartY);
        heights.Sort();
        var rows = 0;
        for (var i = MinimumDots - 1; i < heights.Count; i++)
        {
            if (heights[i] - heights[i - MinimumDots + 1] > 0.3 * size + 0.001) continue;
            if (++rows == 2) return true;
            i += MinimumDots - 1;
        }
        return false;
    }

    private static List<PageLine> Lines(List<Glyph> glyphs, double size)
    {
        var lines = new List<PageLine>();
        foreach (var glyph in glyphs.OrderByDescending(g => g.Letter.StartY))
        {
            if (lines.Count == 0 || lines[^1].Y - glyph.Letter.StartY > 0.3 * size) lines.Add(new PageLine(glyph.Letter.StartY, []));
            lines[^1].Text.Add(glyph);
        }
        foreach (var line in lines) line.Text.Sort((a, b) => a.Box.Left.CompareTo(b.Box.Left));
        return lines;
    }

    private static IEnumerable<LeaderLine> LeadersIn(PageLine line, int index, double size)
    {
        var text = line.Text;
        for (var i = 0; i < text.Count; i++)
        {
            var first = i;
            while (i < text.Count && IsDot(text[i]) && (i == first || text[i].Box.Left - text[i - 1].Box.Right < size)) i++;
            if (i - first < MinimumDots || first == 0 || i == text.Count) continue;
            var start = first;
            while (start > 0 && text[start].Box.Left - text[start - 1].Box.Right <= LargestSpace * size) start--;
            if (start < first && text[i].Box.Left - text[i - 1].Box.Right <= 2 * LargestSpace * size)
                yield return new LeaderLine(index, text[start].Box.Left, text[i - 1].Box.Right);
        }
    }

    /// <summary>Lines near each other whose dots end at the same place.</summary>
    private static List<List<LeaderLine>> Groups(List<LeaderLine> leaders)
    {
        var groups = new List<List<LeaderLine>>();
        foreach (var leader in leaders)
        {
            var group = groups.Find(g => Math.Abs(g[0].End - leader.End) <= 3 && leader.Line - g[^1].Line <= MostLinesApart);
            if (group == null) groups.Add([leader]);
            else group.Add(leader);
        }
        return groups.FindAll(group => group.Count > 1);
    }

    /// <summary>Reads the table that a group of lines with dots stands in.</summary>
    private sealed class Reader(List<PageLine> lines, List<LeaderLine> leaders, double size)
    {
        private readonly double _left = leaders.Min(l => l.Left) - 1;
        private readonly double _middle = leaders.Max(l => l.End);
        private readonly List<(Glyph Glyph, int Column)> _table = [];
        private double _right = double.PositiveInfinity; // where a second column of figures ends

        public List<(Glyph Glyph, TablePlace Place)>? Read()
        {
            var figures = leaders.Select(leader => FigureEnd(Parts(leader.Line).Value)).OfType<double>().ToList();
            if (2 * figures.Count > leaders.Count) _right = figures.Max();
            var (first, last) = (leaders[0].Line, leaders[^1].Line);
            for (var i = first; i <= last; i++)
                if (!Add(i)) return null;
            if (IsContents() || HasMoreColumns()) return null;
            AddEnd(last);
            AddHeadings(first);

            var rows = new TextRows(_table).Read();
            var table = _table.Select((cell, i) => (cell.Glyph, new TablePlace(rows[i], cell.Column))).ToList();
            return IsTable(table) ? table : null;
        }

        /// <summary>The two parts of a line that stand in the table.</summary>
        /// <returns>False when a word runs over the place between the columns.</returns>
        private bool Add(int line)
        {
            var (label, value) = Parts(line);
            if (label.Exists(g => g.Box.Right > _middle + 1)) return false;
            _table.AddRange(label.Select(g => (g, 0)));
            _table.AddRange(value.Select(g => (g, 1)));
            return true;
        }

        private (List<Glyph> Label, List<Glyph> Value) Parts(int line)
        {
            var text = lines[line].Text;
            var label = text.FindAll(g => g.Box.Left >= _left && g.Box.Left < _middle);
            // The first line of an entry can start further left than the lines with dots: "(e) For filing".
            for (var g = label.Count == 0 ? -1 : text.IndexOf(label[0]) - 1; g >= 0 && label[0].Box.Left - text[g].Box.Right <= size; g--) label.Insert(0, text[g]);
            var value = new List<Glyph>();
            foreach (var glyph in text.Where(g => g.Box.Left >= _middle))
            {
                // Another column of the page can stand right behind the figures.
                if (glyph.Box.Left >= _right && (value.Count == 0 || glyph.Box.Left - value[^1].Box.Right > WordSpace * size)) break;
                if (glyph.Box.Left - (value.Count == 0 ? _middle + 2 * size : value[^1].Box.Right) > LargestSpace * size) break;
                value.Add(glyph);
            }
            return (label, value);
        }

        /// <returns>Where a cell that starts with an amount or a number, and no words after it, ends.</returns>
        private double? FigureEnd(List<Glyph> value)
        {
            if (value.Count == 0) return null;
            var end = 1;
            while (end < value.Count && value[end].Box.Left - value[end - 1].Box.Right <= WordSpace * size) end++;
            var figure = value.GetRange(0, end);
            return figure.Exists(g => char.IsDigit(g.Letter.Value[0])) && !figure.Exists(g => char.IsLetter(g.Letter.Value[0])) ? figure[^1].Box.Right : null;
        }

        /// <summary>The rest of the last cell.</summary>
        private void AddEnd(int last)
        {
            for (var i = last + 1; i < lines.Count && lines[i - 1].Y - lines[i].Y <= 1.6 * size; i++)
            {
                var (label, value) = Parts(i);
                if (label.Count > 0 || value.Count == 0) return;
                Add(i);
            }
        }

        /// <summary>The headings right above, one over each column.</summary>
        private void AddHeadings(int first)
        {
            for (var i = first - 1; i >= 0 && lines[i].Y - lines[i + 1].Y <= 2 * size; i--)
            {
                var (label, value) = Parts(i);
                if (label.Count == 0 && value.Count == 0) continue;
                if (label.Count == 0 || value.Count == 0 || value[0].Box.Left - label[^1].Box.Right < size) return;
                Add(i);
            }
        }

        /// <summary>The dots lead to page numbers. Another column of the page can stand right behind those.</summary>
        private bool IsContents() => leaders.TrueForAll(leader =>
        {
            var page = FirstWord(Parts(leader.Line).Value);
            return int.TryParse(page, NumberStyles.None, CultureInfo.InvariantCulture, out _) || page.All(c => "ivxlcIVXLC".Contains(c));
        });

        private string FirstWord(List<Glyph> text)
        {
            var end = 1;
            while (end < text.Count && text[end].Box.Left - text[end - 1].Box.Right < 0.15 * size) end++;
            return string.Concat(text.Take(end).Select(g => g.Letter.Value));
        }

        /// <summary>Several figures stand behind the dots.</summary>
        private bool HasMoreColumns() => 2 * leaders.Count(leader =>
        {
            var value = Parts(leader.Line).Value;
            var next = lines[leader.Line].Text.FindAll(g => value.Count > 0 && g.Box.Left > value[^1].Box.Left);
            var hasGap = value.Zip(value.Skip(1)).Any(pair => pair.Second.Box.Left - pair.First.Box.Right > size);
            return !value.Exists(g => char.IsLetter(g.Letter.Value[0])) && (hasGap || (next.Count > 0 && !FirstWord(next).Any(char.IsLetter)));
        }) > leaders.Count;

        private static bool IsTable(List<(Glyph Glyph, TablePlace Place)> table)
        {
            var cells = table.Select(cell => cell.Place).Distinct().ToList();
            var rows = cells.Select(cell => cell.Row).Distinct().Count();
            return rows > 2 && cells.Count >= 1.6 * rows;
        }
    }
}
