using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Excise.RenderTools.CopyBench;

/// <summary>The marker of a list item: its level, from 0, and its number as written, or a bullet.</summary>
internal sealed record ListMark(int Level, string Number)
{
    public const string Bullet = "•";
}

/// <summary>A table cell in its place on the grid. Compared by reference: two cells can look the same.</summary>
internal sealed class TableCell(int table, int row, int column, int rowSpan, int columnSpan)
{
    public int Table { get; } = table;
    public int Row { get; } = row;
    public int Column { get; } = column;
    public int RowSpan { get; } = rowSpan;
    public int ColumnSpan { get; } = columnSpan;
}

/// <summary>A word with what the benchmark scores about it.</summary>
internal sealed record CopiedWord(string Text)
{
    /// <summary>The word with the number of its footnote, as a page shows it; just as right as <see cref="Text"/>.</summary>
    public string? WithNoteNumber { get; init; }

    /// <summary>Words with the same number stand on one line: there is no paragraph end or line break between them.</summary>
    public int Line { get; init; }

    public bool Bold { get; init; }
    public bool Italic { get; init; }
    public string? Link { get; init; }

    /// <summary>In a heading or a caption, whose style makes it bold or italic without the text saying so.</summary>
    public bool LooksFromStyle { get; init; }

    public bool InNote { get; init; }
    public TableCell? Cell { get; init; }

    /// <summary>Set on the first word of a list item.</summary>
    public ListMark? ItemStart { get; init; }

    /// <summary>Stands for a formula. What a copy has in its place is not scored.</summary>
    public bool IsFormula { get; init; }

    public bool Matches(CopiedWord copy) => !IsFormula && (Text == copy.Text || WithNoteNumber == copy.Text);
}

/// <summary>
/// A document, or a part of one, as a row of words (#2767). The source and every pasted copy are read
/// into this same form, so they can be compared word by word.
/// </summary>
internal sealed record CopiedDocument(IReadOnlyList<CopiedWord> Words, IReadOnlyList<TableCell> Cells)
{
    /// <summary>Reads pandoc's JSON.</summary>
    public static CopiedDocument FromPandoc(string json)
    {
        using var parsed = JsonDocument.Parse(json);
        return new PandocReader().Read(parsed.RootElement);
    }

    /// <summary>Reads plain text, where only the words and the ends of lines are known.</summary>
    public static CopiedDocument FromPlainText(string text)
    {
        var words = new List<CopiedWord>();
        foreach (var (line, number) in text.ReplaceLineEndings("\n").Split('\n').Select((line, number) => (line, number)))
            words.AddRange(line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Select(Clean).Where(word => word.Length > 0).Select(word => new CopiedWord(word) { Line = number }));
        return new CopiedDocument(words, []);
    }

    /// <summary>
    /// The part from the first letter of <paramref name="from"/> to the last of <paramref name="to"/>.
    /// Of a table it keeps the cells that have a selected word, and the empty ones between them.
    /// </summary>
    public CopiedDocument Part(string from, string to)
    {
        var text = string.Concat(Words.Select(word => word.Text));
        var (first, last) = PhraseSpan.Find(text, from, to);
        var part = new List<CopiedWord>();
        var at = 0;
        foreach (var word in Words)
        {
            var end = at + word.Text.Length;
            if (at < first && end > first || at <= last && end > last + 1)
                throw new InvalidDataException($"\"{from}\" or \"{to}\" starts or ends inside the word \"{word.Text}\".");
            if (at >= first && at <= last) part.Add(word);
            at = end;
        }

        var kept = part.Select(word => word.Cell).OfType<TableCell>().ToHashSet();
        var filled = Words.Select(word => word.Cell).OfType<TableCell>().ToHashSet();
        var cells = Cells.Where(cell => kept.Contains(cell) || !filled.Contains(cell)
            && kept.Any(k => k.Table == cell.Table && k.Row <= cell.Row)
            && kept.Any(k => k.Table == cell.Table && k.Row >= cell.Row));
        return new CopiedDocument(part, cells.ToList());
    }

    /// <summary>Drops the characters nobody sees: a soft hyphen, a zero-width space and the like.</summary>
    internal static string Clean(string text) =>
        string.Concat(text.Normalize(NormalizationForm.FormC).Where(c => char.GetUnicodeCategory(c) != UnicodeCategory.Format));

    private sealed class PandocReader
    {
        private readonly List<CopiedWord> _words = [];
        private readonly List<TableCell> _cells = [];
        private readonly List<JsonElement> _notes = [];
        private readonly StringBuilder _word = new();
        private CopiedWord _look = new(""); // how the word being read looks
        private bool _bold, _italic, _styled, _note;
        private string? _link;
        private TableCell? _cell;
        private ListMark? _item; // waits for the first word of its item
        private int _line, _level = -1, _tables;
        private string _numberBefore = "", _numberAfter = "";

        public CopiedDocument Read(JsonElement document)
        {
            Blocks(document.GetProperty("blocks"));
            _note = true;
            for (var i = 0; i < _notes.Count; i++)
            {
                _numberBefore = (i + 1).ToString(CultureInfo.InvariantCulture);
                Blocks(_notes[i]);
            }
            return new CopiedDocument(_words, _cells);
        }

        private void Blocks(JsonElement blocks)
        {
            foreach (var block in blocks.EnumerateArray()) Block(block);
        }

        private void Block(JsonElement block)
        {
            var type = block.GetProperty("t").GetString();
            var content = block.TryGetProperty("c", out var c) ? c : default;
            switch (type)
            {
                case "Para" or "Plain":
                    Paragraph(content);
                    break;
                case "Header":
                    _styled = true;
                    Paragraph(content[2]);
                    _styled = false;
                    break;
                case "LineBlock":
                    foreach (var line in content.EnumerateArray()) Paragraph(line);
                    break;
                case "CodeBlock":
                    Text(content[1].GetString()!);
                    EndLine();
                    break;
                case "BlockQuote":
                    Blocks(content);
                    break;
                case "Div":
                    var styled = _styled;
                    _styled |= content[0][2].EnumerateArray().Any(attribute =>
                        attribute[0].GetString() == "custom-style" && attribute[1].GetString()!.Contains("Caption", StringComparison.Ordinal));
                    var (note, number) = (_note, _numberBefore);
                    if (HasClass(content[0], "footnote"))
                    {
                        _note = true;
                        _numberBefore = content[0][2].EnumerateArray().First(a => a[0].GetString() is "number" or "data-number")[1].GetString()!;
                    }
                    Blocks(content[1]);
                    (_note, _numberBefore) = (note, number);
                    _styled = styled;
                    break;
                case "Figure":
                    Blocks(content[2]);
                    break;
                case "BulletList":
                    List(content, _ => ListMark.Bullet);
                    break;
                case "OrderedList":
                    var start = content[0][0].GetInt32();
                    var style = content[0][1].GetProperty("t").GetString()!;
                    List(content[1], index => Number(style, start + index));
                    break;
                case "Table":
                    Table(content);
                    break;
                case "HorizontalRule" or "RawBlock":
                    break;
                default:
                    throw new InvalidDataException($"The benchmark does not know pandoc's block \"{type}\".");
            }
        }

        /// <summary>
        /// HTML has no footnotes of its own. An answer written as HTML marks a note's number with the class "note-number" and
        /// the note itself, which stands after the paragraph that has the number, with "footnote" and data-number.
        /// </summary>
        private static bool HasClass(JsonElement attributes, string name) =>
            attributes[1].EnumerateArray().Any(c => c.GetString() == name);

        private void Paragraph(JsonElement inlines)
        {
            Inlines(inlines);
            EndLine();
        }

        private void List(JsonElement items, Func<int, string> number)
        {
            _level++;
            var index = 0;
            foreach (var item in items.EnumerateArray())
            {
                _item = new ListMark(_level, number(index++));
                Blocks(item);
                _item = null;
            }
            _level--;
        }

        private static string Number(string style, int number) => style switch
        {
            "LowerAlpha" => Letters(number).ToLowerInvariant(),
            "UpperAlpha" => Letters(number),
            "LowerRoman" => Roman(number).ToLowerInvariant(),
            "UpperRoman" => Roman(number),
            _ => number.ToString(CultureInfo.InvariantCulture),
        };

        /// <summary>A to Z, then AA, BB and so on, as Word and LibreOffice count.</summary>
        private static string Letters(int number) => new((char)('A' + (number - 1) % 26), (number - 1) / 26 + 1);

        private static string Roman(int number)
        {
            var roman = new StringBuilder();
            foreach (var (value, digits) in new[]
                     {
                         (1000, "M"), (900, "CM"), (500, "D"), (400, "CD"), (100, "C"), (90, "XC"),
                         (50, "L"), (40, "XL"), (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I"),
                     })
                for (; number >= value; number -= value) roman.Append(digits);
            return roman.ToString();
        }

        /// <summary>
        /// Table: attributes, caption, columns, head, bodies, foot. A row holds only the cells that start in it.
        /// The caption is left out: in a .docx file it is a property nobody sees, and the caption on the page is
        /// a paragraph of its own.
        /// </summary>
        private void Table(JsonElement content)
        {
            var rows = content[3][1].EnumerateArray().ToList();
            foreach (var body in content[4].EnumerateArray())
            {
                rows.AddRange(body[2].EnumerateArray());
                rows.AddRange(body[3].EnumerateArray());
            }
            rows.AddRange(content[5][1].EnumerateArray());

            var (outerCell, table) = (_cell, _tables++);
            var taken = new HashSet<(int Row, int Column)>();
            for (var row = 0; row < rows.Count; row++)
            {
                var column = 0;
                foreach (var cell in rows[row][1].EnumerateArray())
                {
                    while (taken.Contains((row, column))) column++;
                    _cell = new TableCell(table, row, column, cell[2].GetInt32(), cell[3].GetInt32());
                    for (var r = 0; r < _cell.RowSpan; r++)
                        for (var c = 0; c < _cell.ColumnSpan; c++) taken.Add((row + r, column + c));
                    _cells.Add(_cell);
                    Blocks(cell[4]);
                }
            }
            _cell = outerCell;
            EndLine();
        }

        private void Inlines(JsonElement inlines)
        {
            foreach (var inline in inlines.EnumerateArray()) Inline(inline);
        }

        private void Inline(JsonElement inline)
        {
            var type = inline.GetProperty("t").GetString();
            var content = inline.TryGetProperty("c", out var c) ? c : default;
            switch (type)
            {
                case "Str":
                    Text(content.GetString()!);
                    break;
                case "Space" or "SoftBreak":
                    EndWord();
                    break;
                case "LineBreak":
                    EndLine();
                    break;
                case "Strong":
                    var bold = _bold;
                    _bold = true;
                    Inlines(content);
                    _bold = bold;
                    break;
                case "Emph":
                    var italic = _italic;
                    _italic = true;
                    Inlines(content);
                    _italic = italic;
                    break;
                case "Underline" or "Strikeout" or "Superscript" or "Subscript" or "SmallCaps":
                    Inlines(content);
                    break;
                case "Span" when HasClass(content[0], "note-number"):
                    _numberAfter = string.Concat(content[1].EnumerateArray().Select(text => text.GetProperty("c").GetString()));
                    break;
                case "Span" or "Cite" or "Quoted":
                    Inlines(content[1]);
                    break;
                case "Code":
                    Text(content[1].GetString()!);
                    break;
                case "Link":
                    var link = _link;
                    _link = content[2][0].GetString();
                    Inlines(content[1]);
                    _link = link;
                    break;
                case "Note":
                    _notes.Add(content);
                    _numberAfter = _notes.Count.ToString(CultureInfo.InvariantCulture);
                    break;
                case "Math":
                    EndWord();
                    _words.Add(new CopiedWord("") { IsFormula = true, Line = _line, Cell = _cell, InNote = _note });
                    break;
                case "Image" or "RawInline":
                    break;
                default:
                    throw new InvalidDataException($"The benchmark does not know pandoc's text \"{type}\".");
            }
        }

        private void Text(string text)
        {
            foreach (var c in text)
            {
                if (c == '\n') EndLine();
                else if (char.IsWhiteSpace(c)) EndWord();
                else
                {
                    _word.Append(c);
                    // "(the Consultant)": the brackets need not look like the word in them.
                    if (char.IsLetterOrDigit(c))
                        _look = _look with { Bold = _look.Bold || _bold, Italic = _look.Italic || _italic, Link = _look.Link ?? _link };
                }
            }
        }

        private void EndWord()
        {
            var text = Clean(_word.ToString());
            if (text.Length > 0)
            {
                _words.Add(_look with
                {
                    Text = text,
                    WithNoteNumber = _numberBefore.Length + _numberAfter.Length > 0 ? _numberBefore + text + _numberAfter : null,
                    Line = _line,
                    LooksFromStyle = _styled,
                    InNote = _note,
                    Cell = _cell,
                    ItemStart = _item,
                });
                _item = null;
                _numberBefore = _numberAfter = "";
            }
            _word.Clear();
            _look = new CopiedWord("");
        }

        private void EndLine()
        {
            EndWord();
            _line++;
        }
    }
}

/// <summary>Where a selection starts and ends in a text without spaces.</summary>
internal static class PhraseSpan
{
    /// <returns>The index of the first letter of <paramref name="from"/> and of the last letter of <paramref name="to"/>.</returns>
    /// <exception cref="InvalidDataException">One of them is missing, occurs twice, or they are in the wrong order.</exception>
    public static (int First, int Last) Find(string textWithoutSpaces, string from, string to)
    {
        // A word that a line end divides has a hyphen in some copies and not in others, so hyphens don't count.
        var letters = Enumerable.Range(0, textWithoutSpaces.Length).Where(i => !IsHyphen(textWithoutSpaces[i])).ToList();
        var text = string.Concat(letters.Select(i => textWithoutSpaces[i]));
        var first = letters[Only(text, from)];
        var last = letters[Only(text, to) + Letters(to).Length - 1];
        return last >= first ? (first, last) : throw new InvalidDataException($"\"{to}\" comes before \"{from}\".");
    }

    public static string WithoutSpaces(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c)));

    /// <summary>A hyphen, a soft one, or what PDFium has in place of one at a line end.</summary>
    private static bool IsHyphen(char c) => c is '-' or '\u00AD' or '\u2010' or '\u0002' or '\uFFFE';

    private static string Letters(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c) && !IsHyphen(c)));

    private static int Only(string text, string phrase)
    {
        var wanted = Letters(phrase);
        var at = text.IndexOf(wanted, StringComparison.Ordinal);
        if (at < 0) throw new InvalidDataException($"\"{phrase}\" was not found.");
        return text.IndexOf(wanted, at + 1, StringComparison.Ordinal) < 0
            ? at
            : throw new InvalidDataException($"\"{phrase}\" occurs more than once.");
    }
}
