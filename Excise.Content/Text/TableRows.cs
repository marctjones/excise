using Excise.Objects.Primitives;

namespace Excise.Content.Text;

/// <summary>
/// Finds the rows of tables by where their cells stand (#2750, #2770), so that a selection reads a
/// table row by row. The wide space between two columns of a table looks like the gutter of a page
/// set in columns; what tells them apart is what stands beside it: figures or short cells on shared
/// lines, not running text.
/// Two columns of short words stay a page in columns, because signature blocks and lists set side
/// by side look the same. Used for selection and copied text only: <c>PdfPage.Text</c>, which search and redaction by
/// term read, and the text a drawn redaction mark lists do not come through here.
/// </summary>
internal static class TableRows
{
    /// <summary>Rows with at least two cells that make a table.</summary>
    private const int MinimumRows = 3;

    /// <summary>From this many letters, at the median, cells are running text.</summary>
    private const int ProseLetters = 12;

    /// <summary>The widest space between two lines of a table, in line heights.</summary>
    private const double MaximumRowSpace = 4;

    /// <summary>The widest space between two lines of one cell, in line heights.</summary>
    private const double MaximumLineSpace = 1.8;

    private readonly record struct Cell(double Left, double Right, string Text);

    private readonly record struct Line(List<Letter> Letters, List<Cell> Cells, double CentreY, double Height);

    /// <summary>
    /// The letters that stand in tables, each with the number of its table. Empty when there are none.
    /// </summary>
    /// <param name="letters">The page's letters. Turned text is left out, and a page with vertical writing has no tables.</param>
    /// <param name="cellGap">The space that separates two cells: <see cref="TextSelectionEngine.EstimateColumnGap"/>.</param>
    public static Dictionary<Letter, int> Find(IReadOnlyList<Letter> letters, double cellGap)
    {
        var result = new Dictionary<Letter, int>(ReferenceEqualityComparer.Instance);
        if (cellGap <= 0 || !double.IsFinite(cellGap) || letters.Any(l => l.IsVerticalWriting)) return result;

        var lines = TextSelectionEngine.GroupIntoLines(letters.Where(l => !TextSelectionEngine.IsTurned(l)).ToList(), byDrawnSize: true)
            .Select(line => ToLine(line, cellGap))
            .Where(line => line.Cells.Count > 0)
            .OrderByDescending(line => line.CentreY)
            .ToList();

        var tables = 0;
        for (var i = 0; i < lines.Count;)
        {
            if (lines[i].Cells.Count < 2) { i++; continue; }

            var end = EndOfBlock(lines, i);
            var block = lines.GetRange(i, end - i);
            if (IsTable(block))
            {
                foreach (var letter in block.SelectMany(line => line.Letters)) result[letter] = tables;
                tables++;
            }
            i = end;
        }
        return result;
    }

    private static Line ToLine(List<Letter> letters, double cellGap)
    {
        var cells = new List<Cell>();
        foreach (var letter in letters.Where(l => !string.IsNullOrWhiteSpace(l.Value))
                     .OrderBy(l => l.GlyphRectangle.Left))
        {
            var r = letter.GlyphRectangle;
            // The number or bullet of a list item is part of its text, however wide the space after it.
            if (cells.Count > 0 && cells[^1] is var open &&
                (r.Left - open.Right <= cellGap || TextSelectionEngine.TryGetListMarker(open.Text, out var marker) && marker == open.Text))
                cells[^1] = new Cell(open.Left, Math.Max(open.Right, r.Right), open.Text + letter.Value);
            else
                cells.Add(new Cell(r.Left, r.Right, letter.Value));
        }
        var box = letters[0].GlyphRectangle;
        return new Line(letters, cells, (box.Bottom + box.Top) * 0.5, box.Top - box.Bottom);
    }

    /// <summary>
    /// The end of the block of rows that starts at <paramref name="first"/>. A line with one cell belongs
    /// to it when it is the next line of a cell, so it stands under one cell only and rows follow it.
    /// </summary>
    private static int EndOfBlock(List<Line> lines, int first)
    {
        var row = first; // the last line with more than one cell
        for (var i = first + 1; i < lines.Count; i++)
        {
            if (lines[i - 1].CentreY - lines[i].CentreY > MaximumRowSpace * lines[i].Height) break;
            if (lines[i].Cells.Count > 1) row = i;
            else if (lines[row].Cells.Count(cell => Overlap(cell, lines[i].Cells[0])) > 1) break;
        }

        // The last row's cells can go on too. Under its first cell that may as well be the text after the table.
        var end = row + 1;
        while (end < lines.Count && lines[end].Cells.Count == 1 &&
               lines[end].Cells[0].Left > lines[row].Cells[0].Right &&
               lines[end - 1].CentreY - lines[end].CentreY <= MaximumLineSpace * lines[end].Height)
            end++;
        return end;
    }

    private static bool Overlap(Cell a, Cell b) => a.Left < b.Right && b.Left < a.Right;

    private static bool IsTable(List<Line> block)
    {
        var rows = block.Where(line => line.Cells.Count > 1).ToList();
        if (rows.Count < MinimumRows) return false;

        // The first cell names the row, at any length. A dash for "nothing" says nothing about the column.
        var values = rows.SelectMany(row => row.Cells.Skip(1)).Select(cell => cell.Text)
            .Where(text => text.Any(char.IsLetterOrDigit)).ToList();
        if (values.Count == 0) return false;
        if (values.Count(IsFigure) * 2 > values.Count) return true;

        return Median(rows.Select(row => row.Cells.Count)) >= 3 &&
            Median(values.Select(text => text.Length)) < ProseLetters &&
            values.Count(StartsWithBullet) * 2 < values.Count;
    }

    private static bool IsFigure(string text) =>
        text.Count(char.IsDigit) * 2 >= text.Count(char.IsLetterOrDigit);

    private static bool StartsWithBullet(string text) =>
        TextSelectionEngine.TryGetListMarker(text[..1], out _);

    private static int Median(IEnumerable<int> values)
    {
        var sorted = values.OrderBy(v => v).ToList();
        return sorted[sorted.Count / 2];
    }
}
