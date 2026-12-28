using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;

namespace Excise.Core.Text;

/// <summary>
/// Tables in copied text (#2621, #2776). A table that the PDF's own tags mark is one
/// (ISO 32000-2 §14.8.4.8.3). Without tags, the same rows that selection already reads as a
/// table (<see cref="TableRows"/>) are copied as a table too, so cells stay in their columns.
/// Two columns of short words stay a page in columns, as they do for selection.
/// </summary>
internal static partial class CopiedFormatting
{
    private const int MaxSpan = 100;
    private const int CellMargin = 60; // twentieths of a point, on each side of a cell

    /// <summary>A cell's place in the whole table, before the selection cuts it.</summary>
    private sealed record GridCell(TableGrid Grid, int Row, int Column, int RowSpan, int ColumnSpan);

    /// <summary>A tagged table: every cell it has, selected or not.</summary>
    private sealed class TableGrid
    {
        public List<GridCell> Cells { get; } = [];
    }

    /// <param name="Column">The first of the table's columns that the cell takes.</param>
    /// <param name="Covered">The cell above reaches down into this place.</param>
    private sealed record Cell(int Column, int RowSpan, int ColumnSpan, bool Covered, List<Run> Runs);

    /// <param name="ColumnEnds">Where each column ends, in points from the table's left edge.</param>
    private sealed record Table(List<List<Cell>> Rows, double[] ColumnEnds, bool RightToLeft, bool AfterGap) : Block(AfterGap);

    /// <summary>The table cell each character stands in; null when the selection holds no table.</summary>
    private static GridCell?[]? TableCells(PdfPage page, string text, Letter?[] owners)
    {
        if (!owners.Any(l => l?.MarkedContentId != null)) return null;
        var byMcid = new TaggedCells(page).Read();
        if (byMcid.Count == 0) return null;

        var cells = new GridCell?[text.Length];
        for (var i = 0; i < text.Length; i++)
            if (owners[i]?.MarkedContentId is { } mcid && !char.IsWhiteSpace(text[i])) cells[i] = byMcid.GetValueOrDefault(mcid);
        // One cell, or a page laid out in one, is text.
        var tables = cells.OfType<GridCell>().Distinct().GroupBy(c => c.Grid).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        if (tables.Count == 0) return null;
        for (var i = 0; i < text.Length; i++)
        {
            if (cells[i] is { } cell && !tables.Contains(cell.Grid)) cells[i] = null;
            // White space inside a table belongs to it.
            else if (cells[i] == null && i > 0 && text[i] != '\n' && char.IsWhiteSpace(text[i])) cells[i] = cells[i - 1];
        }
        return cells;
    }

    /// <summary>Reads the cells of a page's tagged tables, also of the tables inside their cells and captions.</summary>
    private sealed class TaggedCells(PdfPage page)
    {
        private readonly Dictionary<int, GridCell> _byMcid = [];

        /// <returns>The innermost cell of each marked-content sequence that is in one.</returns>
        public Dictionary<int, GridCell> Read()
        {
            foreach (var table in FromTags(() => PdfStructTreeParser.TablesOn(page), [])) Read(table, null);
            return _byMcid;
        }

        /// <param name="cell">The cell that <paramref name="element"/> is in, or is.</param>
        private void Read(PdfStructElement element, GridCell? cell)
        {
            if (cell != null)
                foreach (var content in element.MarkedContent)
                    if ((content.PageNumber ?? element.PageNumber) == page.PageNumber) _byMcid.TryAdd(content.Mcid, cell);
            if (element.RoleMappedType == "/Table") ReadRows(element, new GridBuilder(), cell);
            else foreach (var child in element.Children) Read(child, cell);
        }

        /// <param name="outer">The cell that the whole table is in.</param>
        private void ReadRows(PdfStructElement parent, GridBuilder grid, GridCell? outer)
        {
            foreach (var child in parent.Children)
            {
                if (child.RoleMappedType is "/THead" or "/TBody" or "/TFoot") ReadRows(child, grid, outer);
                else if (child.RoleMappedType == "/TR") ReadRow(child, grid);
                else Read(child, outer); // a caption
            }
        }

        private void ReadRow(PdfStructElement row, GridBuilder grid)
        {
            foreach (var cell in row.Children)
                if (cell.RoleMappedType is "/TD" or "/TH") Read(cell, grid.Add(Span(cell, "RowSpan"), Span(cell, "ColSpan")));
            grid.EndRow();
        }

        // ISO 32000-2 Table 384: in the element's /A, a dictionary or an array of them. The default is 1.
        private int Span(PdfStructElement element, string key)
        {
            var document = page.Document;
            var attributes = document.Resolve(element.RawDictionary.GetOptional("A") ?? PdfNull.Instance);
            foreach (var entry in attributes is PdfArray array ? array : (IEnumerable<PdfObject>)[attributes])
                if (document.Resolve(entry) is PdfDictionary dictionary
                    && document.Resolve(dictionary.GetOptional(key) ?? PdfNull.Instance) is PdfInteger { Value: var span })
                    return (int)Math.Clamp(span, 1, MaxSpan);
            return 1;
        }
    }

    /// <summary>Gives the cells of a table their places, row by row, around those that reach down from above.</summary>
    private sealed class GridBuilder
    {
        private readonly TableGrid _grid = new();
        private readonly Dictionary<int, int> _busyUntil = []; // column → the first row below the cell that fills it
        private int _row;
        private int _column;

        public GridCell Add(int rowSpan, int columnSpan)
        {
            while (_busyUntil.GetValueOrDefault(_column) > _row) _column++;
            var cell = new GridCell(_grid, _row, _column, rowSpan, columnSpan);
            _grid.Cells.Add(cell);
            for (var c = 0; c < columnSpan; c++) _busyUntil[_column++] = _row + rowSpan;
            return cell;
        }

        public void EndRow() => (_row, _column) = (_row + 1, 0);
    }

    /// <summary>The selected part of a table: the rows that hold selected text, and the columns from the first to the last of them.</summary>
    private static Table ReadTable(TableGrid grid, string text, Letter?[] owners, Style[] styles, GridCell?[] cells, bool afterGap)
    {
        var characters = new Dictionary<GridCell, List<int>>();
        for (var i = 0; i < text.Length; i++)
        {
            if (cells[i] is not { } cell || cell.Grid != grid || char.IsWhiteSpace(text[i])) continue;
            if (!characters.TryGetValue(cell, out var own)) characters[cell] = own = [];
            own.Add(i);
        }
        var rows = characters.Keys.Select(c => c.Row).Distinct().Order().ToList();
        var firstColumn = characters.Keys.Min(c => c.Column);
        var columns = characters.Keys.Max(c => c.Column + c.ColumnSpan) - firstColumn;

        var places = rows.Select(_ => new Cell?[columns]).ToList();
        foreach (var cell in grid.Cells)
        {
            var top = rows.FindIndex(r => r >= cell.Row);
            var left = Math.Max(cell.Column - firstColumn, 0);
            var span = Math.Min(cell.Column + cell.ColumnSpan - firstColumn, columns) - left;
            if (top < 0 || rows[top] >= cell.Row + cell.RowSpan || span < 1) continue;
            var height = rows.Skip(top).TakeWhile(r => r < cell.Row + cell.RowSpan).Count();
            var runs = characters.TryGetValue(cell, out var own) ? CellRuns(own, text, owners, styles) : [];
            for (var r = 0; r < height; r++)
                places[top + r][left] ??= new Cell(left, height, span, Covered: r > 0, r > 0 ? [] : runs);
        }

        var (ends, rightToLeft) = Columns(characters, owners, firstColumn, columns);
        return new Table(places.Select(Row).ToList(), ends, rightToLeft, afterGap);

        // Every place is filled, by a cell of its own where the tags leave one out.
        List<Cell> Row(Cell?[] place)
        {
            var row = new List<Cell>();
            for (var column = 0; column < columns;)
            {
                var cell = place[column] ?? new Cell(column, 1, 1, Covered: false, []);
                row.Add(cell);
                column += cell.ColumnSpan;
            }
            return row;
        }
    }

    /// <summary>
    /// A cell's text. Its lines are joined where the next word had no room left in the column; the
    /// other cells of the row stand between them in the selected text.
    /// </summary>
    private static List<Run> CellRuns(List<int> characters, string text, Letter?[] owners, Style[] styles)
    {
        var lines = new List<(int First, int Last)>(); // indexes into characters
        for (var i = 0; i < characters.Count; i++)
        {
            var between = i == 0 ? "\n" : text[(characters[i - 1] + 1)..characters[i]];
            if (string.IsNullOrWhiteSpace(between) && !between.Contains('\n')) lines[^1] = (lines[^1].First, i);
            else lines.Add((i, i));
        }
        var boxes = characters.Select(c => (owners[c]?.GlyphRectangle ?? default).Normalize()).ToList();
        var right = boxes.Max(b => b.Right);
        var runs = new List<Run>();
        for (var n = 0; n < lines.Count; n++)
        {
            var (first, last) = lines[n];
            if (n > 0)
            {
                var word = first;
                while (word < last && characters[word + 1] == characters[word] + 1) word++;
                var room = right - boxes[first - 1].Right;
                if (room >= boxes[word].Right - boxes[first].Left + 0.3 * boxes[first].Height)
                    runs.Add(LineBreak);
                else if (IsBrokenWord(first, word))
                    runs[^1].Text.Length--;
                else
                    AppendJoin(runs, text, styles, characters[first - 1], characters[first]);
            }
            for (var c = characters[first]; c <= characters[last]; c++) Append(runs, text[c], styles[c]);
        }
        return runs;

        // The selected text had the other cells between the halves, so it kept the hyphen.
        bool IsBrokenWord(int first, int word)
        {
            var (start, end) = (characters[first - 1], characters[word] + 1);
            if (text[start] is not ('-' or SoftHyphen)) return false;
            while (start > 0 && !char.IsWhiteSpace(text[start - 1])) start--;
            var (before, after) = (text[start..(characters[first - 1] + 1)], text[characters[first]..end]);
            if (before[^1] == SoftHyphen) return IsAddedSoftHyphen(before, after, text);
            var others = text.Remove(characters[first], after.Length).Remove(start, before.Length);
            return !LineEndHyphens.Join(before + "\n" + after, () => others).Contains('-');
        }
    }

    /// <summary>
    /// Columns as wide as on the page. A table too wide for a page is narrowed where its text can
    /// wrap, never below a column's longest word with some room for another font.
    /// </summary>
    private static (double[] Ends, bool RightToLeft) Columns(
        Dictionary<GridCell, List<int>> characters, Letter?[] owners, int firstColumn, int columns)
    {
        const double pageWidth = 468, margins = 2 * CellMargin / 20.0 + 1; // points: US Letter between one-inch margins
        var lefts = new double?[columns];
        var widths = Enumerable.Repeat(20.0, columns).ToArray();
        var longestWords = widths.ToArray();
        foreach (var (cell, own) in characters)
        {
            var column = cell.Column - firstColumn;
            double left = double.MaxValue, right = double.MinValue, wordLeft = 0;
            for (var i = 0; i < own.Count; i++)
            {
                if (owners[own[i]] is not { } letter) continue;
                var box = letter.GlyphRectangle.Normalize();
                if (i == 0 || own[i] != own[i - 1] + 1) wordLeft = box.Left;
                (left, right) = (Math.Min(left, box.Left), Math.Max(right, box.Right));
                if (cell.ColumnSpan == 1) longestWords[column] = Math.Max(longestWords[column], 1.15 * (box.Right - wordLeft) + margins);
            }
            if (left > right) continue;
            lefts[column] = Math.Min(lefts[column] ?? double.MaxValue, left);
            if (cell.ColumnSpan == 1) widths[column] = Math.Max(widths[column], right - left + margins);
        }
        for (var i = 0; i + 1 < columns; i++)
            if (lefts[i] is { } from && lefts[i + 1] is { } to) widths[i] = Math.Max(widths[i], Math.Abs(to - from));
        for (var i = 0; i < columns; i++) widths[i] = Math.Max(widths[i], longestWords[i]);

        var spare = widths.Sum() - longestWords.Sum();
        var cut = spare > 0 ? Math.Clamp((widths.Sum() - pageWidth) / spare, 0, 1) : 0;
        var end = 0.0;
        var ends = widths.Select((width, i) => end += width - cut * (width - longestWords[i])).ToArray();
        var known = lefts.OfType<double>().ToList();
        return (ends, known.Count > 1 && known.Zip(known.Skip(1)).All(pair => pair.Second < pair.First));
    }

    /// <summary>
    /// Consecutive untagged table lines become one table (#2776). A selection of a single cell
    /// stays text, as a tagged table of one cell does.
    /// </summary>
    private static void LiftUntaggedTables(List<object> content, string text, Letter?[] owners, Style[] styles, double cellGap)
    {
        for (var i = 0; i < content.Count;)
        {
            if (content[i] is not Line { UntaggedTable: { } table }) { i++; continue; }
            var end = i + 1;
            while (end < content.Count && content[end] is Line { UntaggedTable: { } next } && next == table) end++;
            var lines = content.GetRange(i, end - i).Cast<Line>().ToList();
            if (ReadUntaggedTable(lines, text, owners, styles, cellGap) is { } built)
            {
                content.RemoveRange(i, end - i);
                content.Insert(i, built);
                i++;
            }
            else i = end;
        }
    }

    private static Table? ReadUntaggedTable(List<Line> lines, string text, Letter?[] owners, Style[] styles, double cellGap)
    {
        var rows = new List<List<(double Left, double Right, List<int> Characters)>>();
        foreach (var line in lines)
        {
            var cells = SplitCells(line, text, owners, cellGap);
            if (cells.Count == 0) continue;
            if (cells.Count == 1 && rows.Count > 0 && Continues(rows[^1], cells[0], line, lines))
            {
                var row = rows[^1];
                var at = ColumnOf(row, cells[0].Left, cells[0].Right);
                if (at >= 0)
                {
                    var open = row[at];
                    open.Characters.AddRange(cells[0].Characters);
                    row[at] = (Math.Min(open.Left, cells[0].Left), Math.Max(open.Right, cells[0].Right), open.Characters);
                    continue;
                }
            }
            rows.Add(cells);
        }
        if (FindColumns(rows) is not { } columns || lines.Exists(line => Leader().IsMatch(text[line.Start..line.End]))
            || IsContents(rows, text)) return null;

        var places = new List<List<Cell>>();
        var characters = new Dictionary<GridCell, List<int>>();
        var grid = new TableGrid();
        var filled = 0;
        foreach (var row in rows)
        {
            var place = new List<Cell>();
            var next = 0; // the first column that is still free
            foreach (var cell in row)
            {
                var (first, last) = ColumnsUnder(cell.Left, cell.Right);
                if (first < next) return null; // two cells in one place
                for (; next < first; next++) place.Add(new Cell(next, 1, 1, Covered: false, []));
                var span = last - first + 1;
                place.Add(new Cell(first, 1, span, Covered: false, CellRuns(cell.Characters, text, owners, styles)));
                var gridCell = new GridCell(grid, places.Count, first, 1, span);
                grid.Cells.Add(gridCell);
                characters[gridCell] = cell.Characters;
                next = last + 1;
                filled += span;
            }
            for (; next < columns.Count; next++) place.Add(new Cell(next, 1, 1, Covered: false, []));
            places.Add(place);
        }
        // Chart labels and addresses beside each other leave most places empty.
        if (filled < 0.6 * rows.Count * columns.Count) return null;
        var (ends, rightToLeft) = Columns(characters, owners, 0, columns.Count);
        return new Table(places, ends, rightToLeft, lines[0].AfterGap);

        // The columns a cell stands over: more than one for a heading, the nearest for one beside them all.
        (int First, int Last) ColumnsUnder(double left, double right)
        {
            var first = columns.FindIndex(column => column.Right > left);
            if (first < 0) return (columns.Count - 1, columns.Count - 1);
            var last = columns.FindLastIndex(column => column.Left < right);
            if (last >= first) return (first, last);
            if (last < 0) return (0, 0);
            var nearest = columns[first].Left - right < left - columns[last].Right ? first : last;
            return (nearest, nearest);
        }

        static bool Continues(List<(double Left, double Right, List<int> Characters)> row,
            (double Left, double Right, List<int> Characters) cell, Line line, List<Line> all)
        {
            var previous = all[all.IndexOf(line) - 1];
            if (previous.Baseline - line.Baseline > 1.8 * line.Size) return false;
            return ColumnOf(row, cell.Left, cell.Right) >= 0
                && row.Count(open => open.Left < cell.Right && cell.Left < open.Right) == 1;
        }

        static int ColumnOf(List<(double Left, double Right, List<int> Characters)> row, double left, double right)
        {
            var hits = row.Select((open, i) => (i, overlap: open.Left < right && left < open.Right)).Where(x => x.overlap).Select(x => x.i).ToList();
            return hits.Count == 1 ? hits[0] : -1;
        }
    }

    private static List<(double Left, double Right, List<int> Characters)> SplitCells(
        Line line, string text, Letter?[] owners, double cellGap)
    {
        var gap = cellGap > 0 ? cellGap : 2.5 * line.Size;
        var cells = new List<(double Left, double Right, List<int> Characters)>();
        for (var i = line.Start; i < line.End; i++)
        {
            if (char.IsWhiteSpace(text[i]) || owners[i] is not { } letter) continue;
            var box = letter.GlyphRectangle.Normalize();
            if (cells.Count > 0 && box.Left - cells[^1].Right <= gap)
            {
                var open = cells[^1];
                open.Characters.Add(i);
                cells[^1] = (open.Left, Math.Max(open.Right, box.Right), open.Characters);
            }
            else cells.Add((box.Left, box.Right, [i]));
        }
        return cells;
    }

    /// <summary>
    /// Where the columns stand, from the rows that have a cell in each. Such rows must agree, however
    /// their cells are aligned or indented, so that no two columns share a place. Null when they
    /// don't, or when too few rows are whole to be sure: a wrong table is worse than lines of text.
    /// </summary>
    private static List<(double Left, double Right)>? FindColumns(List<List<(double Left, double Right, List<int> Characters)>> rows)
    {
        const int enough = 3;
        var count = rows.Where(row => row.Count > 1).GroupBy(row => row.Count)
            .OrderByDescending(group => group.Count()).ThenByDescending(group => group.Key).FirstOrDefault()?.Key ?? 0;
        if (count < 2 || rows.Exists(row => row.Count > count)) return null;
        var whole = rows.Where(row => row.Count == count).ToList();
        // A selection can take one or two rows of a table.
        if (whole.Count < enough && whole.Count < rows.Count) return null;

        var columns = Enumerable.Range(0, count).Select(c => (Left: whole.Min(row => row[c].Left), Right: whole.Max(row => row[c].Right))).ToList();
        // Text set in columns, such as a list of references, can stand on shared lines too.
        const int prose = 30;
        var isText = Enumerable.Range(0, count).All(c => whole.Select(row => row[c].Characters.Count).Order().ElementAt(whole.Count / 2) >= prose);
        return !isText && columns.Zip(columns.Skip(1)).All(pair => pair.First.Right < pair.Second.Left) ? columns : null;
    }

    /// <summary>A table of contents: titles, and page numbers that never go down.</summary>
    private static bool IsContents(List<List<(double Left, double Right, List<int> Characters)>> rows, string text)
    {
        var pages = new List<int>();
        foreach (var row in rows.Where(row => row.Count > 1))
        {
            if (row.Count > 2 || !int.TryParse(string.Concat(row[1].Characters.Select(c => text[c])),
                    System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var page)) return false;
            pages.Add(page);
        }
        return pages.Count > 2 && pages.Zip(pages.Skip(1)).All(pair => pair.First <= pair.Second);
    }
}
