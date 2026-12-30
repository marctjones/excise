using Excise.Core.Graphics;
using Excise.Core.Primitives;

namespace Excise.Core.Text;

/// <summary>A letter that leaves ink and is set from left to right, and the box it stands in.</summary>
internal readonly record struct Glyph(Letter Letter, PdfRectangle Box)
{
    public double X => (Box.Left + Box.Right) / 2;
    public double Y => (Box.Bottom + Box.Top) / 2;

    public static List<Glyph> Of(IReadOnlyList<Letter> letters)
    {
        var glyphs = new List<Glyph>(letters.Count);
        foreach (var letter in letters)
            if (!string.IsNullOrWhiteSpace(letter.Value) && CopiedFormatting.IsUpright(letter)) glyphs.Add(new Glyph(letter, letter.GlyphRectangle.Normalize()));
        return glyphs;
    }

    /// <summary>How high the letters are: the middle of their heights.</summary>
    public static double SizeOf(List<Glyph> glyphs)
    {
        var heights = glyphs.ConvertAll(g => g.Box.Height);
        heights.Sort();
        return heights[glyphs.Count / 2];
    }
}

/// <summary>
/// Finds the rows in a stretch of a table without lines between them. A line of text starts a row, unless
/// it only goes on with cells whose last line had no room for its first word.
/// </summary>
internal sealed class TextRows
{
    private readonly List<(Glyph Glyph, int Column)> _letters;
    private readonly double _size; // how high the letters are
    private sealed record Piece(double Left, double Right, double FirstWord, double WidestGap, string Text)
    {
        /// <summary>A row of dots, or of another sign that some fonts have in their place.</summary>
        public bool EndsWithLeader { get; } = Text.Length > 3 && !char.IsLetterOrDigit(Text[^1]) && Text[^1] == Text[^2] && Text[^2] == Text[^3];

        /// <summary>Such as an amount. One that is broken over two lines ends with a sign that says so.</summary>
        public bool IsWholeFigure { get; } = !Text.Any(char.IsLetter) && Text[^1] is not ('/' or '-' or '–' or ',');
    }

    private sealed class TextLine
    {
        public double Y { get; init; }
        public List<int> Letters { get; } = [];
        public Dictionary<int, Piece> Pieces { get; set; } = [];
    }

    private readonly Dictionary<int, double> _rights;
    private readonly List<TextLine> _lines;
    private readonly Dictionary<int, double> _starts = []; // where the cells of the open row start

    public TextRows(List<(Glyph Glyph, int Column)> letters)
    {
        _letters = letters;
        _size = Glyph.SizeOf(letters.ConvertAll(l => l.Glyph));
        _lines = Lines();
        _rights = _lines.SelectMany(line => line.Pieces).GroupBy(p => p.Key).ToDictionary(p => p.Key, p => p.Max(piece => piece.Value.Right));
    }

    /// <summary>At least three lines, each with several cells, and none that goes on with the one before.</summary>
    public bool EveryLineIsRow() =>
        _lines.Count > 2 && _lines.TrueForAll(line => line.Pieces.Count > 1)
        && _lines.Zip(_lines.Skip(1)).All(pair => !GoesOn(pair.First.Pieces, pair.Second, pair.First)
            && !pair.Second.Pieces.Any(p => pair.First.Pieces.TryGetValue(p.Key, out var above) && IsFull(above, p.Value, _rights[p.Key])));

    /// <summary>A column holds several that have no line between them, so the lines don't tell the cells.</summary>
    public bool HasUnmarkedColumns() =>
        _lines.SelectMany(line => line.Pieces).GroupBy(piece => piece.Key)
            .Any(column => column.Count() > 2 && column.Count(piece => piece.Value.WidestGap > (piece.Value.Text.Any(char.IsLetter) ? 2 : 0.8) * _size) > column.Count() / 2);

    /// <returns>The row of each letter, from 0.</returns>
    public int[] Read()
    {
        var lines = _lines;
        var rows = new int[_letters.Count];
        var row = 0;
        var open = new Dictionary<int, Piece>(); // the last line of each cell of the row
        for (var i = 0; i < lines.Count; i++)
        {
            if (i > 0 && !GoesOn(open, lines[i], lines[i - 1]))
            {
                row++;
                open.Clear();
                _starts.Clear();
            }
            foreach (var (column, piece) in lines[i].Pieces)
            {
                open[column] = piece;
                _starts.TryAdd(column, piece.Left);
            }
            foreach (var letter in lines[i].Letters) rows[letter] = row;
        }
        return rows;
    }

    private bool GoesOn(Dictionary<int, Piece> open, TextLine line, TextLine previous)
    {
        if (previous.Y - line.Y > 2 * _size) return false;
        if (previous.Y - line.Y < 0.6 * _size) return true; // a raised or lowered part of the line
        var again = line.Pieces.Where(piece => open.ContainsKey(piece.Key)).ToList();
        if (again.Count == 0) return !line.Pieces.ContainsKey(line.Pieces.Keys.Concat(open.Keys).Min());
        // Lines set in under the start of their cell, in the middle of a sentence.
        if (again.TrueForAll(piece => piece.Value.Left > _starts.GetValueOrDefault(piece.Key, double.MaxValue) + 0.4 * _size && char.IsLower(piece.Value.Text[0]))) return true;
        if (LabelGoesOn(open, line)) return true;
        var full = again.Count(piece => IsFull(open[piece.Key], piece.Value, _rights[piece.Key]));
        return full == again.Count || (full > 0 && 2 * line.Pieces.Count <= open.Count);
    }

    /// <summary>The first column says which entry a line belongs to: "Cost saving to industry (2019 dol-/lars)".</summary>
    private bool LabelGoesOn(Dictionary<int, Piece> open, TextLine line)
    {
        var first = Math.Min(open.Keys.Min(), line.Pieces.Keys.Min());
        return open.TryGetValue(first, out var label) && line.Pieces.TryGetValue(first, out var rest) && IsFull(label, rest, _rights[first])
            && (label.Text[^1] == '-' || char.IsLower(rest.Text[0]) || label.Text.Count(c => c == '(') > label.Text.Count(c => c == ')'));
    }

    private bool IsFull(Piece last, Piece next, double right) =>
        !last.EndsWithLeader && !(last.IsWholeFigure && next.IsWholeFigure) && last.Right + 0.25 * _size + next.FirstWord > right;

    private List<TextLine> Lines()
    {
        var lines = new List<TextLine>();
        foreach (var i in Enumerable.Range(0, _letters.Count).OrderByDescending(i => _letters[i].Glyph.Letter.StartY))
        {
            var letter = _letters[i].Glyph.Letter;
            if (lines.Count == 0 || lines[^1].Y - letter.StartY > 0.3 * _size)
                lines.Add(new TextLine { Y = letter.StartY });
            lines[^1].Letters.Add(i);
        }
        foreach (var line in lines)
            line.Pieces = line.Letters.GroupBy(i => _letters[i].Column).ToDictionary(own => own.Key, own => Measure(own));
        return lines;
    }

    private Piece Measure(IEnumerable<int> own)
    {
        var boxes = own.Select(i => (_letters[i].Glyph.Box, _letters[i].Glyph.Letter.Value)).OrderBy(b => b.Box.Left).ToList();
        var gaps = boxes.Zip(boxes.Skip(1), (a, b) => b.Box.Left - a.Box.Right).ToList();
        var word = gaps.FindIndex(gap => gap >= 0.15 * _size);
        return new Piece(boxes[0].Box.Left, boxes[^1].Box.Right, boxes[word < 0 ? ^1 : word].Box.Right - boxes[0].Box.Left,
            gaps.DefaultIfEmpty().Max(), string.Concat(boxes.Select(b => b.Value)));
    }
}
