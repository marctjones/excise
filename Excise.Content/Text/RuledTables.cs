using Excise.Core.Graphics;
using Excise.Core.Primitives;

namespace Excise.Core.Text;

/// <summary>The place of a cell in a table that was read from the page.</summary>
internal readonly record struct TablePlace(int Row, int Column, int RowSpan = 1, int ColumnSpan = 1);

/// <summary>
/// Finds tables by the lines drawn around and between their cells, for copying from a PDF without tags (#2621).
/// A missing line between two places joins them, as in a heading over several columns. Where a table draws
/// no lines between its rows, as laws print them, the lines of text tell the rows apart. What isn't
/// clearly a table gives nothing: a wrong table is worse than lines of text.
/// </summary>
internal static class RuledTables
{
    private const double Touch = 4; // points between lines that belong together, double lines among them
    private const int MaxRules = 2_000; // a chart or a map
    private const int MaxPlaces = 20_000;

    public static bool MayHaveTables(PageRules rules) =>
        rules.Across.Count > 1 && rules.Down.Count + rules.Across.Count <= MaxRules && (rules.Down.Count > 0 || rules.Across.Count > 2);

    /// <returns>The letters of each table, with the cells they stand in.</returns>
    public static List<List<(Glyph Glyph, TablePlace Place)>> Find(PageRules rules, List<Glyph> glyphs)
    {
        if (!MayHaveTables(rules)) return [];
        var across = rules.Across.ToList();
        return Groups(across, rules.Down.ToList())
            .Concat(ColumnGaps.Find(across, glyphs))
            .Select(lines => Grid.From(lines.Across, lines.Down)?.Read(glyphs)).OfType<List<(Glyph Glyph, TablePlace Place)>>().ToList();
    }

    /// <summary>The lines that touch each other, table by table. Leaves the others in the lists.</summary>
    private static List<(List<Rule> Across, List<Rule> Down)> Groups(List<Rule> across, List<Rule> down)
    {
        var groups = new List<(List<Rule> Across, List<Rule> Down)>();
        while (down.Count > 0)
        {
            var (ownAcross, ownDown) = (new List<Rule>(), new List<Rule> { down[^1] });
            down.RemoveAt(down.Count - 1);
            for (int a = 0, d = 0; a < ownAcross.Count || d < ownDown.Count;)
            {
                if (d < ownDown.Count) Move(ownDown[d++], across, ownAcross);
                else Move(ownAcross[a++], down, ownDown);
            }
            groups.Add((ownAcross, ownDown));
        }
        return groups;

        static void Move(Rule rule, List<Rule> from, List<Rule> to)
        {
            to.AddRange(from.Where(other => Crosses(rule, other)));
            from.RemoveAll(other => Crosses(rule, other));
        }

        static bool Crosses(Rule a, Rule b) =>
            a.At >= b.From - Touch && a.At <= b.To + Touch && b.At >= a.From - Touch && b.At <= a.To + Touch;
    }

    /// <summary>The places between the lines of one table. Rows count from the top.</summary>
    private sealed class Grid
    {
        private readonly List<Rule> _across;
        private readonly List<Rule> _down;
        private readonly double[] _x; // left to right
        private readonly double[] _y; // top to bottom
        private readonly bool _isOpen; // no line at the left and right side

        private int Columns => _x.Length - 1;
        private int Bands => _y.Length - 1;

        private Grid(List<Rule> across, List<Rule> down, double[] x, double[] y)
        {
            (_across, _down, _x, _y) = (across, down, x, y);
            _isOpen = !down.Exists(rule => rule.At - x[0] <= Touch) && !down.Exists(rule => x[^1] - rule.At <= Touch);
        }

        public static Grid? From(List<Rule> across, List<Rule> down)
        {
            if (across.Count < 2) return null;
            var x = Distinct(down.Select(r => r.At).Append(across.Min(r => r.From)).Append(across.Max(r => r.To)));
            var y = Distinct(across.Select(r => r.At).Append(down.Min(r => r.From)).Append(down.Max(r => r.To)));
            Array.Reverse(y);
            return x.Length > 2 && y.Length > 1 && x.Length * y.Length <= MaxPlaces ? new Grid(across, down, x, y) : null;
        }

        private static double[] Distinct(IEnumerable<double> values)
        {
            var distinct = new List<double>();
            foreach (var value in values.Order())
                if (distinct.Count == 0 || value - distinct[^1] > Touch) distinct.Add(value);
            return [.. distinct];
        }

        /// <returns>The place of each letter in the table, or null when it isn't one.</returns>
        public List<(Glyph Glyph, TablePlace Place)>? Read(List<Glyph> glyphs)
        {
            if (Places() is not { } places) return null;
            var inside = glyphs.Where(g => g.X > _x[0] && g.X < _x[^1] && g.Y < _y[0] && g.Y > _y[^1]).ToList();
            var placed = inside.Select(g => (Glyph: g, Place: places[IndexIn(_y, -g.Y, -1), IndexIn(_x, g.X, 1)])).ToList();
            if (placed.Count == 0 || placed.Count(p => Straddles(p.Glyph, p.Place)) > 0.01 * placed.Count) return null;
            if (new TextRows(InColumns(placed)).HasUnmarkedColumns()) return null;
            placed = SplitBands(placed);
            return IsTable(placed) ? placed : null;
        }

        private static int IndexIn(double[] edges, double value, int sign)
        {
            var i = 0;
            while (i + 2 < edges.Length && sign * edges[i + 1] <= value) i++;
            return i;
        }

        private bool Straddles(Glyph glyph, TablePlace place)
        {
            const double over = 2;
            return glyph.Box.Left < _x[place.Column] - over || glyph.Box.Right > _x[place.Column + place.ColumnSpan] + over;
        }

        /// <summary>The cell that each place between the lines belongs to. Null when one isn't a rectangle.</summary>
        private TablePlace[,]? Places()
        {
            var places = new TablePlace[Bands, Columns];
            var isTaken = new bool[Bands, Columns];
            for (var row = 0; row < Bands; row++)
            {
                for (var column = 0; column < Columns; column++)
                {
                    if (isTaken[row, column]) continue;
                    var (right, bottom) = (column + 1, row + 1);
                    while (right < Columns && !HasLineDown(right, row)) right++;
                    while (bottom < Bands && !HasLineAcross(bottom, column)) bottom++;
                    for (var r = row; r < bottom; r++)
                    {
                        for (var c = column; c < right; c++)
                        {
                            var isInside = !isTaken[r, c] && (c == column || !HasLineDown(c, r)) && (r == row || !HasLineAcross(r, c));
                            if (!isInside) return null;
                            isTaken[r, c] = true;
                            places[r, c] = new TablePlace(row, column, bottom - row, right - column);
                        }
                    }
                }
            }
            return places;
        }

        private bool HasLineDown(int x, int band) => Covers(_down, _x[x], (_y[band] + _y[band + 1]) / 2);

        private bool HasLineAcross(int y, int column) => Covers(_across, _y[y], (_x[column] + _x[column + 1]) / 2);

        private static bool Covers(List<Rule> rules, double at, double middle) =>
            rules.Exists(rule => Math.Abs(rule.At - at) <= Touch && rule.From <= middle && rule.To >= middle);

        /// <summary>Tells rows apart by their text where no lines do.</summary>
        private List<(Glyph Glyph, TablePlace Place)> SplitBands(List<(Glyph Glyph, TablePlace Place)> placed)
        {
            if (_isOpen) placed = WithoutSumLines(placed);
            var added = 0;
            var split = new List<(Glyph Glyph, TablePlace Place)>();
            for (var band = 0; band < Bands; band++)
            {
                var own = placed.Where(p => p.Place.Row == band).ToList();
                var rows = RowsWithin(own, band);
                split.AddRange(own.Select((p, i) => (p.Glyph, p.Place with { Row = band + added + (rows?[i] ?? 0) })));
                if (rows != null) added += rows.Max();
            }
            return split;
        }

        /// <summary>
        /// A line over the sums of some columns, below the headings, parts no rows of its own: the text tells those.
        /// </summary>
        private static List<(Glyph Glyph, TablePlace Place)> WithoutSumLines(List<(Glyph Glyph, TablePlace Place)> placed)
        {
            var headings = placed.Where(p => p.Place.Row == 0).Select(p => p.Place.RowSpan).DefaultIfEmpty(1).Max();
            foreach (var (row, end) in placed.Where(p => p.Place.Row >= headings && p.Place.RowSpan > 1)
                         .Select(p => (p.Place.Row, p.Place.Row + p.Place.RowSpan)).Distinct().Order().ToList())
                placed = placed.ConvertAll(p => p.Place.Row >= row && p.Place.Row < end ? (p.Glyph, p.Place with { Row = row, RowSpan = 1 }) : p);
            return placed;
        }

        /// <returns>The row of each letter within the band, or null when the band is one row.</returns>
        private int[]? RowsWithin(List<(Glyph Glyph, TablePlace Place)> own, int band)
        {
            if (own.Count == 0 || own.Exists(p => p.Place.RowSpan > 1)) return null;
            var columns = own.Select(p => p.Place.Column).Distinct().Count();
            if (columns < 2) return null;
            var text = new TextRows(InColumns(own));
            // Where lines are drawn between the rows of other bands, only a list of short lines side by side is rows.
            if (_isOpen ? band > 0 || Bands == 1 : columns > 2 && text.EveryLineIsRow()) return text.Read();
            return null;
        }

        private static List<(Glyph Glyph, int Column)> InColumns(List<(Glyph Glyph, TablePlace Place)> placed) =>
            placed.ConvertAll(p => (p.Glyph, p.Place.Column));

        private bool IsTable(List<(Glyph Glyph, TablePlace Place)> placed)
        {
            const int runningText = 500; // letters
            var cells = placed.GroupBy(p => p.Place).ToList();
            var rows = cells.Select(c => c.Key.Row).Distinct().Count();
            if (rows < 2 || cells.Select(c => c.Key.Column).Distinct().Count() < 2) return false;
            var filled = cells.Sum(c => c.Key.ColumnSpan * c.Key.RowSpan);
            var all = (cells.Max(c => c.Key.Row + c.Key.RowSpan) - cells.Min(c => c.Key.Row)) * Columns;
            return filled > 0.5 * all && cells.Select(c => c.Count()).Order().ElementAt(cells.Count / 2) < runningText;
        }
    }
}
