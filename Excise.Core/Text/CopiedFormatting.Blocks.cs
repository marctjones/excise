using Excise.Core.Graphics;

namespace Excise.Core.Text;

/// <summary>The two steps from the selected text of a page to its blocks: finding the lines, and joining them.</summary>
internal static partial class CopiedFormatting
{
    /// <summary>Cuts the selected text of a page into lines, with each tagged table in its place among them.</summary>
    private sealed class SelectedLines
    {
        private readonly string _text;
        private readonly Letter?[] _owners;
        private readonly Style[] _styles;
        private readonly bool _readLayout;
        private readonly GridCell?[]? _cells;
        private readonly HashSet<(double X, double Y)> _lineNumbers = [];
        /// <summary>The table without tags that the letter at a place belongs to.</summary>
        private readonly Dictionary<(double X, double Y), int> _untaggedTables = [];

        private readonly List<object> _content = [];
        private readonly HashSet<TableGrid> _written = [];
        private bool _afterGap;
        private bool _afterTable;

        public SelectedLines(CopiedPart part, Letter?[] owners, Style[] styles, bool readLayout)
        {
            (_text, _owners, _styles, _readLayout) = (part.Text, owners, styles, readLayout);
            if (!readLayout) return;
            var letters = part.Page.Letters;
            _cells = TableCells(part.Page, _text, owners);
            _lineNumbers = LineNumbers.Find(letters);
            foreach (var (letter, table) in TableRows.Find(letters, TextSelectionEngine.EstimateColumnGap(letters)))
                _untaggedTables.TryAdd((letter.StartX, letter.StartY), table);
        }

        /// <returns>Each a <see cref="Line"/> or a <see cref="Table"/>.</returns>
        public List<object> Read(Body body, Func<string, bool>? keepsRunningLine)
        {
            var start = 0;
            for (var i = 0; i <= _text.Length; i++)
            {
                if (!EndsStretch(start, i)) continue;
                if (string.IsNullOrWhiteSpace(_text[start..i])) AddGap(start, i);
                else if (_cells?[start] is { } cell) AddTable(cell.Grid);
                else AddLine(start, i, body, keepsRunningLine);
                start = i < _text.Length && _text[i] == '\n' ? i + 1 : i;
            }
            return _content;
        }

        /// <summary>At a line end, or where a table starts or ends.</summary>
        private bool EndsStretch(int start, int i) =>
            i == _text.Length || _text[i] == '\n' || _cells?[i]?.Grid != _cells?[start]?.Grid;

        /// <summary>An empty line is a gap; blanks between a line and a table are not.</summary>
        private void AddGap(int start, int end)
        {
            var isLine = end > start || (end > 0 && _text[end - 1] == '\n');
            if (isLine && (end == _text.Length || _text[end] == '\n')) _afterGap = true;
        }

        /// <summary>A table is written once, whole, where its first cell stands.</summary>
        private void AddTable(TableGrid grid)
        {
            if (_written.Add(grid)) _content.Add(ReadTable(grid, _text, _owners, _styles, _cells!, _afterGap));
            (_afterGap, _afterTable) = (false, true);
        }

        private void AddLine(int start, int end, Body body, Func<string, bool>? keepsRunningLine)
        {
            var from = AfterLineNumber(start, end);
            if (from == end || (_cells != null && IsUnreadable(start, end))) return;
            var table = UntaggedTableOf(start, end);
            var line = Measure(_text, _owners, from, end) with
            {
                AfterGap = _afterGap, AfterTable = _afterTable, InTable = table != null, UntaggedTable = table,
            };
            // Words taken from inside a line keep the spaces that were selected with them.
            if (from == 0 && end == _text.Length) line = line with { Start = 0, End = end };
            if (body.Holds(line)) _content.AddRange(_readLayout ? Rows(_text, _owners, line) : [line]);
            else if (keepsRunningLine?.Invoke(_text[line.Start..line.End]) == true) _content.Add(line with { IsRunning = true });
            (_afterGap, _afterTable) = (false, false);
        }

        /// <summary>Dots that lead to the next cell, outside the tags, with signs in their place that stand for no character.</summary>
        private bool IsUnreadable(int start, int end) => !_text.AsSpan(start, end - start).ContainsAnyExcept("\uFFFD \t\r");

        /// <summary>Where the words start behind the number of the line, as bills print it.</summary>
        private int AfterLineNumber(int start, int end)
        {
            if (_lineNumbers.Count == 0) return start;
            var c = start;
            while (c < end && (char.IsWhiteSpace(_text[c]) || (_owners[c] is { } letter && _lineNumbers.Contains((letter.StartX, letter.StartY))))) c++;
            return _text.AsSpan(start, c - start).ContainsAnyInRange('0', '9') ? c : start;
        }

        private int? UntaggedTableOf(int start, int end) =>
            _untaggedTables.Count > 0 && _owners[start..end].FirstOrDefault(l => l != null) is { } letter
            && _untaggedTables.TryGetValue((letter.StartX, letter.StartY), out var table) ? table : null;
    }

    /// <summary>Joins the lines of a page into paragraphs, the first of which may carry on the page before.</summary>
    private sealed class BlockWriter(string text, Style[] styles, List<Line> lines, Hyphens hyphens, bool readLayout, OpenEnd? end)
    {
        private readonly List<Block> _blocks = [];
        private OpenEnd? _end = end;
        private int _headers; // how many blocks are headers or footers
        private bool _inNotes; // a note can have several paragraphs

        public (List<Block> Blocks, OpenEnd? End) Write(List<object> content)
        {
            var (first, at) = (0, 0); // the lines from first up to at make the open block
            for (var i = 0; i < content.Count; i++)
            {
                if (content[i] is Table table)
                {
                    _blocks.Add(table);
                    _end = null;
                    continue;
                }
                at++;
                if (i + 1 < content.Count && content[i + 1] is Line && !StartsBlock(first, at)) continue;
                AddBlock(first, at - first);
                first = at;
            }
            // The page end is no gap of its own.
            if (_blocks.Count > 0) _blocks[0] = _blocks[0] with { AfterGap = false };
            return (_blocks, _end);
        }

        private bool StartsBlock(int first, int at) =>
            readLayout ? new BlockStart(text, styles, lines, first, at).Decide() : lines[at].AfterGap;

        /// <summary>Writes a block: one paragraph, or several where some of its lines were not wrapped.</summary>
        private void AddBlock(int from, int count)
        {
            var first = lines[from];
            var carriesOn = _end != null && (_blocks.Count == _headers || IsTopOfColumn(_end.Last, first))
                && Continues(_end, text, styles, lines, from);
            var wrapped = readLayout && !first.InTable ? WrappedLines(text, lines, from, count) : null;
            if (carriesOn) wrapped ??= new bool[count - 1];

            var open = new Paragraph([], RightToLeft: false, first.AfterGap, first.Item);
            AppendLine(open.Runs, first, first.Item?.TextStart ?? first.Start);
            for (var i = 1; i < count; i++)
            {
                var line = lines[from + i];
                if (wrapped == null && !line.IsMidWord)
                {
                    open.Runs.Add(LineBreak);
                }
                else if (wrapped?[i - 1] == false)
                {
                    AddParagraph(open, carriesOn, from, count);
                    carriesOn = false;
                    open = new Paragraph([], RightToLeft: false, AfterGap: false);
                }
                else
                {
                    JoinLines(open.Runs, new(text, styles, lines[from + i - 1]), new(text, styles, line), hyphens);
                }
                AppendLine(open.Runs, line, line.Start);
            }
            AddParagraph(open, carriesOn, from, count);
        }

        private void AppendLine(List<Run> runs, Line line, int start)
        {
            for (var c = start; c < line.End; c++) Append(runs, text[c], styles[c]);
        }

        /// <param name="carriesOn">Add the words to the paragraph at the open end instead.</param>
        /// <param name="from">The first of the <paramref name="count"/> lines of its block.</param>
        private void AddParagraph(Paragraph paragraph, bool carriesOn, int from, int count)
        {
            var first = lines[from];
            if (carriesOn)
            {
                var words = paragraph.Runs;
                paragraph = _end!.Paragraph;
                JoinLines(paragraph.Runs, new(_end.Text, _end.Styles, _end.Last), new(text, styles, first), hyphens);
                paragraph.Runs.AddRange(words);
            }
            else
            {
                paragraph = paragraph with { RightToLeft = paragraph.Runs.Any(r => TextSelectionEngine.ContainsStrongRtl(r.Text.ToString())) };
                _blocks.Add(paragraph);
            }
            // The text goes on after a header or footer, and after the notes at the foot of the page.
            if (first.IsRunning)
            {
                _headers++;
                return;
            }
            _inNotes = _end != null && (IsNote(text, first, _end.Last) || (_inNotes && IsSmallerBelow(first, _end.Last)));
            if (!_inNotes)
                _end = readLayout ? new OpenEnd(paragraph, text, styles, lines[from + count - 1], lines, from, count) : null;
        }
    }
}
