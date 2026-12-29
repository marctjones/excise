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
        /// <summary>Read from the page, not from tags.</summary>
        public bool IsDrawn { get; init; }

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
        var cells = PlacesInTaggedTables(page, text, owners) ?? PlacesInDrawnTables(page, text, owners);
        if (cells == null) return null;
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

    private static GridCell?[]? PlacesInTaggedTables(PdfPage page, string text, Letter?[] owners)
    {
        if (!owners.Any(l => l?.MarkedContentId != null)) return null;
        var byMcid = new TaggedCells(page).Read();
        if (byMcid.Count == 0) return null;
        var cells = PlaceOf(text, owners, letter => letter.MarkedContentId is { } mcid ? byMcid.GetValueOrDefault(mcid) : null);
        // An untagged letter belongs to the word that goes on after it (#2928).
        for (var i = text.Length - 2; i >= 0; i--)
            if (cells[i] == null && owners[i] is { MarkedContentId: null } && !char.IsWhiteSpace(text[i])) cells[i] = cells[i + 1];
        return cells;
    }

    /// <summary>For a page without tagged tables: those that <see cref="RuledTables"/> and <see cref="LeaderTables"/> find.</summary>
    private static GridCell?[]? PlacesInDrawnTables(PdfPage page, string text, Letter?[] owners)
    {
        var rules = PageRules.On(page);
        if (!RuledTables.MayHaveTables(rules) && !LeaderTables.MayHaveTables(page.Letters)) return null;
        var places = new Dictionary<(double X, double Y), GridCell>();
        var glyphs = Glyph.Of(page.Letters);
        foreach (var table in RuledTables.Find(rules, glyphs)) AddTable(table);
        // Lines tell more than dots.
        if (places.Count > 0) glyphs.RemoveAll(g => places.ContainsKey((g.Letter.StartX, g.Letter.StartY)));
        foreach (var table in LeaderTables.Find(glyphs)) AddTable(table);
        return places.Count == 0 ? null
            : PlaceOf(text, owners, letter => places.GetValueOrDefault((letter.StartX, letter.StartY)));

        void AddTable(List<(Glyph Glyph, TablePlace Place)> table)
        {
            var grid = new TableGrid { IsDrawn = true };
            foreach (var cell in table.GroupBy(letter => letter.Place))
            {
                var place = new GridCell(grid, cell.Key.Row, cell.Key.Column, cell.Key.RowSpan, cell.Key.ColumnSpan);
                grid.Cells.Add(place);
                foreach (var (glyph, _) in cell) places.TryAdd((glyph.Letter.StartX, glyph.Letter.StartY), place);
            }
        }
    }

    private static GridCell?[] PlaceOf(string text, Letter?[] owners, Func<Letter, GridCell?> cellOf)
    {
        var cells = new GridCell?[text.Length];
        for (var i = 0; i < text.Length; i++)
            if (owners[i] is { } letter && !char.IsWhiteSpace(text[i])) cells[i] = cellOf(letter);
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
        if (grid.IsDrawn)
            foreach (var cell in characters.Keys.ToList()) characters[cell] = WithoutLeader(AsOnPage(characters[cell], owners), text);
        var rows = characters.Keys.Select(c => c.Row).Distinct().Order().ToList();
        var firstColumn = characters.Keys.Min(c => c.Column);
        var columns = characters.Keys.Max(c => c.Column + c.ColumnSpan) - firstColumn;

        var columnRights = grid.IsDrawn ? ColumnRights(characters, owners) : null;
        var places = rows.Select(_ => new Cell?[columns]).ToList();
        foreach (var cell in grid.Cells)
        {
            var top = rows.FindIndex(r => r >= cell.Row);
            var left = Math.Max(cell.Column - firstColumn, 0);
            var span = Math.Min(cell.Column + cell.ColumnSpan - firstColumn, columns) - left;
            if (top < 0 || rows[top] >= cell.Row + cell.RowSpan || span < 1) continue;
            var height = rows.Skip(top).TakeWhile(r => r < cell.Row + cell.RowSpan).Count();
            var runs = characters.TryGetValue(cell, out var own) ? CellRuns(own, text, owners, styles, columnRights?[cell.Column + cell.ColumnSpan]) : [];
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

    /// <summary>How far the text of the cells reaches that end with each column, by the column after it.</summary>
    private static Dictionary<int, double> ColumnRights(Dictionary<GridCell, List<int>> characters, Letter?[] owners)
    {
        var rights = new Dictionary<int, double>();
        foreach (var (cell, own) in characters)
        {
            var right = own.Count == 0 ? 0 : double.MinValue;
            foreach (var c in own) right = Math.Max(right, (owners[c]?.GlyphRectangle ?? default).Normalize().Right);
            var end = cell.Column + cell.ColumnSpan;
            rights[end] = rights.TryGetValue(end, out var other) ? Math.Max(other, right) : right;
        }
        return rights;
    }

    /// <summary>
    /// The characters of a cell from left to right. The order for reading a page can cut a word in two where a
    /// column of text above the table ends.
    /// </summary>
    private static List<int> AsOnPage(List<int> characters, Letter?[] owners)
    {
        var isCut = false;
        for (var i = 1; i < characters.Count; i++)
            isCut |= owners[characters[i - 1]] is { } a && owners[characters[i]] is { } b && b.StartX < a.StartX && Math.Abs(a.StartY - b.StartY) < 0.1;
        if (!isCut || characters.Exists(c => TextSelectionEngine.ContainsStrongRtl(owners[c]?.Value))) return characters;
        return characters.OrderByDescending(c => Math.Round(owners[c]?.StartY ?? 0, 1)).ThenBy(c => owners[c]?.StartX ?? 0).ToList();
    }

    /// <summary>Leaves out the dots that lead to the next column.</summary>
    private static List<int> WithoutLeader(List<int> characters, string text)
    {
        var end = characters.Count;
        while (end > 0 && LeaderTables.IsDot(text[characters[end - 1]])) end--;
        var isLeader = characters.Count - end > 3 || (end > 0 && end < characters.Count && characters[end] > characters[end - 1] + 1);
        return isLeader ? characters.GetRange(0, end) : characters;
    }

    /// <summary>
    /// A cell's text. Its lines are joined where the next word had no room left in the column; the
    /// other cells of the row stand between them in the selected text.
    /// </summary>
    /// <param name="columnRight">How far the column's text reaches; null in a tagged table, where only the cell's own text counts.</param>
    private static List<Run> CellRuns(List<int> characters, string text, Letter?[] owners, Style[] styles, double? columnRight) =>
        characters.Count == 0 ? [] : new CellText(characters, text, owners, styles, columnRight).Read();

    private sealed class CellText(List<int> characters, string text, Letter?[] owners, Style[] styles, double? columnRight)
    {
        private readonly List<PdfRectangle> _boxes = characters.Select(c => (owners[c]?.GlyphRectangle ?? default).Normalize()).ToList();
        private readonly List<Run> _runs = [];

        public List<Run> Read()
        {
            var right = columnRight ?? _boxes.Max(b => b.Right);
            var lines = Lines();
            for (var n = 0; n < lines.Count; n++)
            {
                var (first, last) = lines[n];
                if (n > 0) JoinLine(first, last, right);
                for (var i = first; i <= last; i++)
                {
                    if (i > first) AppendSpaces(characters[i - 1], characters[i], Between(i));
                    Append(_runs, text[characters[i]], styles[characters[i]]);
                }
            }
            return _runs;
        }

        /// <returns>The lines, as indexes into the characters.</returns>
        private List<(int First, int Last)> Lines()
        {
            var lines = new List<(int First, int Last)>();
            for (var i = 0; i < characters.Count; i++)
            {
                var between = i == 0 ? "\n" : Between(i);
                if (string.IsNullOrWhiteSpace(between) && !between.Contains('\n')) lines[^1] = (lines[^1].First, i);
                else lines.Add((i, i));
            }
            return lines;
        }

        private void JoinLine(int first, int last, double right)
        {
            var word = first;
            while (word < last && characters[word + 1] == characters[word] + 1) word++;
            var room = right - _boxes[first - 1].Right;
            if (room >= _boxes[word].Right - _boxes[first].Left + 0.3 * _boxes[first].Height)
                _runs.Add(LineBreak);
            else if (IsBrokenWord(first, word))
                _runs[^1].Text.Length--;
            else
                AppendJoin(_runs, text, styles, characters[first - 1], characters[first]);
        }

        private void AppendSpaces(int before, int after, string between)
        {
            if (after - before - 1 != between.Length)
            {
                foreach (var space in between) Append(_runs, space, styles[after]);
                return;
            }
            for (var c = before + 1; c < after; c++) Append(_runs, text[c], styles[c]);
        }

        /// <summary>
        /// What the selected text has between a character and the one before it; characters that were put in
        /// order go by the space between them on the page.
        /// </summary>
        private string Between(int i)
        {
            var (before, after) = (characters[i - 1], characters[i]);
            if (columnRight != null && IsOnOneLine(before, after)
                && (after < before || text.AsSpan(before + 1, after - before - 1).ContainsAnyExcept(" \t\u00A0")))
                return _boxes[i].Left - _boxes[i - 1].Right > 0.15 * _boxes[i - 1].Height ? " " : "";
            return after < before ? "\n" : text[(before + 1)..after];
        }

        private bool IsOnOneLine(int before, int after) =>
            owners[before] is { } a && owners[after] is { } b && Math.Abs(a.StartY - b.StartY) < 0.1;

        /// <summary>The selected text had the other cells between the halves, so it kept the hyphen.</summary>
        private bool IsBrokenWord(int first, int word)
        {
            var (start, end) = (characters[first - 1], characters[word] + 1);
            if (text[start] is not ('-' or SoftHyphen)) return false;
            while (start > 0 && !char.IsWhiteSpace(text[start - 1])) start--;
            var (before, after) = (text[start..(characters[first - 1] + 1)], text[characters[first]..end]);
            if (before[^1] == SoftHyphen) return IsAddedSoftHyphen(before, after, text);
            var others = text.Remove(characters[first], after.Length).Remove(start, before.Length);
            if (IsInCapitals(before) && IsInCapitals(after)) (before, after) = (before.ToLowerInvariant(), after.ToLowerInvariant());
            return !LineEndHyphens.Join(before + "\n" + after, () => others).Contains('-');
        }

        /// <summary>Laws set the names of acts in capitals: "TOXIC SUBSTANCES CON-/TROL ACT".</summary>
        private static bool IsInCapitals(string part) => part.Count(char.IsLetter) > 1 && !part.Any(char.IsLower);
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
        if (FindColumns(rows) is not { } columns
            || IsContents(rows, text, lines.Exists(line => Leader().IsMatch(text[line.Start..line.End])))) return null;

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
                place.Add(new Cell(first, 1, span, Covered: false, CellRuns(cell.Characters, text, owners, styles, columns[last].Right)));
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

    /// <summary>The cells of a line, between wide spaces or the dots that lead from one to the next.</summary>
    private static List<(double Left, double Right, List<int> Characters)> SplitCells(
        Line line, string text, Letter?[] owners, double cellGap)
    {
        var gap = cellGap > 0 ? cellGap : 2.5 * line.Size;
        var cells = new List<(double Left, double Right, List<int> Characters)>();
        var afterLeader = false;
        for (var i = line.Start; i < line.End; i++)
        {
            if (LeaderEnd(text, i, line.End) is var end && end > i)
            {
                (i, afterLeader) = (end - 1, true);
                continue;
            }
            if (char.IsWhiteSpace(text[i]) || owners[i] is not { } letter) continue;
            var box = letter.GlyphRectangle.Normalize();
            if (cells.Count > 0 && box.Left - cells[^1].Right <= gap && !afterLeader)
            {
                var open = cells[^1];
                open.Characters.Add(i);
                cells[^1] = (open.Left, Math.Max(open.Right, box.Right), open.Characters);
            }
            else cells.Add((box.Left, box.Right, [i]));
            afterLeader = false;
        }
        return cells;
    }

    /// <returns>The end of the dots that start here, or <paramref name="start"/> when they are no leader.</returns>
    private static int LeaderEnd(string text, int start, int end)
    {
        var (dots, last) = (0, start);
        for (var i = start; i < end && (LeaderTables.IsDot(text[i]) || (dots > 0 && text[i] == ' ')); i++)
            if (text[i] != ' ') (dots, last) = (dots + 1, i + 1);
        return dots > 4 ? last : start;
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
    private static bool IsContents(List<List<(double Left, double Right, List<int> Characters)>> rows, string text, bool hasLeaders)
    {
        // A selection can take a line or two of it, or leave out a page number.
        if (hasLeaders && rows.Count < 3) return true;
        var pages = new List<int>();
        foreach (var row in rows.Where(row => row.Count > 1))
        {
            if (int.TryParse(string.Concat(row[^1].Characters.Select(c => text[c])), System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var page) && row.Count <= (hasLeaders ? 3 : 2)) pages.Add(page);
            else if (!hasLeaders || row.Count > 3) return false;
        }
        return pages.Count > (hasLeaders ? rows.Count / 2 : 2) && pages.Zip(pages.Skip(1)).All(pair => pair.First <= pair.Second);
    }
}
