using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;

namespace Excise.Core.Text;

/// <summary>One page's share of a selection: its plain text and the letters that text was joined from.</summary>
internal sealed record CopiedPart(PdfPage Page, string Text, IReadOnlyList<Letter> Letters);

/// <summary>
/// A selection as HTML and RTF, for Word, Pages, OneNote and other apps that keep formatting, and as
/// plain text with the same paragraphs, lists and tables (#2621). The words are the selected text's
/// own: letters are matched to that text to find each character's font, size and link, so all
/// versions say the same thing.
/// </summary>
internal static partial class CopiedFormatting
{
    private enum Family { Serif, Sans, Mono }

    private sealed record Font(string Name, Family Family, bool Bold, bool Italic);

    /// <summary>How a stretch of text looks. A null font or link means none is known.</summary>
    private sealed record Style(Font? Font, double Size, string? Link)
    {
        public static readonly Style None = new(null, 0, null);
    }

    /// <summary>Text in one style; <see cref="LineBreak"/> stands for a line end.</summary>
    private sealed record Run(StringBuilder Text, Style Style);

    private static readonly Run LineBreak = new(new StringBuilder(), Style.None);

    /// <summary>A paragraph or a table. <see cref="AfterGap"/>: the page leaves a gap above it.</summary>
    private abstract record Block(bool AfterGap);

    private sealed record Paragraph(List<Run> Runs, bool RightToLeft, bool AfterGap, ListItem? Item = null) : Block(AfterGap);

    /// <param name="readLayout">
    /// Read paragraphs, lists and tables, so that text wraps to the other app's page. False keeps
    /// every line as it is on the page.
    /// </param>
    public static (string Html, string Rtf, string Text) Build(IReadOnlyList<CopiedPart> parts, bool readLayout)
    {
        try
        {
            return BuildFormatted(parts, readLayout);
        }
        // Tags and layouts come from the file and can be anything. The words can still be copied (#2861).
        catch (Exception ex) when (readLayout && ExceptionPolicy.IsRecoverable(ex))
        {
            return BuildFormatted(parts, readLayout: false);
        }
    }

    /// <summary>What the PDF's tags say, or <paramref name="none"/> when they are too damaged to read.</summary>
    private static T FromTags<T>(Func<T> read, T none)
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            return none;
        }
    }

    private static (string Html, string Rtf, string Text) BuildFormatted(IReadOnlyList<CopiedPart> parts, bool readLayout)
    {
        var hyphens = new Hyphens(parts);
        if (!readLayout)
        {
            var asOnPage = parts.SelectMany(part => Blocks(part, Body.WholePage, null, readLayout: false, hyphens).Blocks).ToList();
            return (Html(asOnPage), Rtf(asOnPage), string.Join('\n', parts.Select(part => part.Text)));
        }
        // Headers and footers are copied once, where they first stand (#2795), and all of them when they are all there is.
        // One page keeps its own, but not in the middle of its text. A selection within a line has none to look for.
        var blocks = parts.Count > 1 || parts.Any(part => part.Text.Contains('\n', StringComparison.Ordinal))
            ? Read(new RunningLines(parts[0].Page.Document)) : [];
        if (blocks.Count == 0) blocks = Read(null);
        return (Html(blocks), Rtf(blocks), Plain(blocks));

        List<Block> Read(RunningLines? running)
        {
            var all = new List<Block>();
            OpenEnd? end = null;
            foreach (var part in parts)
            {
                var (own, last) = Blocks(part, running?.BodyOf(part.Page.PageNumber) ?? Body.WholePage, end, readLayout: true, hyphens,
                    words => parts.Count == 1 || running?.IsNew(part.Page.PageNumber, words) == true, isOnlyPage: parts.Count == 1);
                all.AddRange(own);
                // A page with nothing but its header does not come between two halves of a paragraph.
                if (own.Count > 0 || last != null) end = last;
            }
            return all;
        }
    }

    // ── From letters to paragraphs ──────────────────────────────────────────

    /// <summary>A line on the page: where it starts and ends in the selected text, and on the page.</summary>
    /// <param name="EndsHere">It is no running text, so the next line is another matter.</param>
    private sealed record Line(int Start, int End, double Left, double Right, double Baseline, double Size, double FirstWord, bool Upright, bool EndsHere)
    {
        public bool AfterGap { get; init; }

        /// <summary>Nothing before this line can run on into it: a table or its edge is between them.</summary>
        public bool AfterTable { get; init; }

        /// <summary>It starts with the second half of a word that the line before it breaks off.</summary>
        public bool IsMidWord { get; init; }

        /// <summary>It starts with a small raised number or sign, as a footnote does.</summary>
        public bool StartsWithNote { get; init; }

        /// <summary>The height of its tallest letter: a heading in small capitals has few full ones.</summary>
        public double Tallest { get; init; }

        /// <summary>It holds small raised signs, which push lines apart.</summary>
        public bool HasRaised { get; init; }

        /// <summary>A row of a table without tags, or a line of one of its cells. It ends where the row does.</summary>
        public bool InTable { get; init; }

        /// <summary>The table that <see cref="TableRows"/> found for this line, when the PDF has no tags for it.</summary>
        public int? UntaggedTable { get; init; }

        /// <summary>A header or footer that repeats from page to page.</summary>
        public bool IsRunning { get; init; }

        /// <summary>The selected text dropped a hyphen before this line that belongs to the word (#2790).</summary>
        public bool AfterLostHyphen { get; set; }

        public ListItem? Item { get; set; }

        /// <summary>The tagged paragraph of its first letter and of its last, when the page's tags can be trusted.</summary>
        public (PdfDictionary? First, PdfDictionary? Last) Tags { get; set; }
    }

    /// <param name="end">The end of the text before this page, which the page may carry on.</param>
    /// <param name="keepsRunningLine">Whether to copy a header or footer with these words. Null copies none.</param>
    /// <returns>The page's own blocks, and the end that the next page may carry on.</returns>
    private static (List<Block> Blocks, OpenEnd? End) Blocks(
        CopiedPart part, Body body, OpenEnd? end, bool readLayout, Hyphens hyphens, Func<string, bool>? keepsRunningLine = null, bool isOnlyPage = false)
    {
        var text = part.Text;
        var owners = Match(text, OverprintedGlyphs.Representatives(part.Letters));
        var styles = Styles(part.Page, text, owners);
        var cells = readLayout ? TableCells(part.Page, text, owners) : null;
        var foundTables = readLayout
            ? TableRows.Find(part.Page.Letters, TextSelectionEngine.EstimateColumnGap(part.Page.Letters))
            : [];
        var inRows = foundTables.Keys.Select(l => (l.StartX, l.StartY)).ToHashSet();
        var tableAt = new Dictionary<(double X, double Y), int>();
        foreach (var pair in foundTables) tableAt.TryAdd((pair.Key.StartX, pair.Key.StartY), pair.Value);
        var cellGap = readLayout ? TextSelectionEngine.EstimateColumnGap(part.Page.Letters) : 0;

        var lineNumbers = readLayout ? LineNumbers.Find(part.Page.Letters) : [];

        // The lines outside tables, with each table in its place among them.
        var content = new List<object>();
        var tables = new HashSet<TableGrid>();
        var (start, afterGap, afterTable) = (0, false, false);
        for (var i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && text[i] != '\n' && cells?[i]?.Grid == cells?[start]?.Grid) continue;
            var blank = string.IsNullOrWhiteSpace(text[start..i]);
            if (!blank && cells?[start] is { } cell)
            {
                if (tables.Add(cell.Grid)) content.Add(ReadTable(cell.Grid, text, owners, styles, cells, afterGap));
                (afterGap, afterTable) = (false, true);
            }
            else if (!blank && AfterLineNumber(start, i) is var from && from < i)
            {
                var table = TableOf(start, i);
                var line = Measure(text, owners, from, i) with { AfterGap = afterGap, AfterTable = afterTable, InTable = table != null, UntaggedTable = table };
                // Words taken from inside a line keep the spaces that were selected with them.
                if (start == 0 && from == 0 && i == text.Length) line = line with { Start = 0, End = i };
                if (body.Holds(line)) content.AddRange(readLayout ? Rows(text, owners, line) : [line]);
                else if (keepsRunningLine?.Invoke(text[line.Start..line.End]) == true) content.Add(line with { IsRunning = true });
                (afterGap, afterTable) = (false, false);
            }
            else if ((blank && i > start) || (i < text.Length && text[i] == '\n' && i > 0 && text[i - 1] == '\n'))
            {
                afterGap |= i == text.Length || text[i] == '\n';
            }
            start = i < text.Length && text[i] == '\n' ? i + 1 : i;
        }
        TakeRunningLinesOutOfText(content, body, isOnlyPage);
        if (readLayout) LiftUntaggedTables(content, text, owners, styles, cellGap);
        var lines = content.OfType<Line>().ToList();
        if (readLayout) FindLostHyphens(hyphens, text, lines);
        if (readLayout) FindParagraphTags(part.Page, lines, text, owners);
        if (readLayout) FindListItems(part.Page, lines, text, owners, styles);

        var blocks = new List<Block>();
        var running = 0; // blocks that are headers
        var inNotes = false; // a note can have several paragraphs
        var first = 0;
        for (var (i, at) = (0, 0); i < content.Count; i++)
        {
            if (content[i] is Table table)
            {
                blocks.Add(table);
                end = null;
                first = at;
                continue;
            }
            at++;
            if (i + 1 < content.Count && content[i + 1] is Line next
                && !(readLayout ? StartsBlock(text, styles, lines, first, at) : next.AfterGap)) continue;
            AddBlock(first, at - first);
            first = at;
        }
        // The page end is no gap of its own.
        if (blocks.Count > 0) blocks[0] = blocks[0] with { AfterGap = false };
        return (blocks, end);

        int AfterLineNumber(int first, int end)
        {
            if (lineNumbers.Count == 0) return first;
            var c = first;
            while (c < end && (char.IsWhiteSpace(text[c]) || (owners[c] is { } letter && lineNumbers.Contains((letter.StartX, letter.StartY))))) c++;
            return text.AsSpan(first, c - first).ContainsAnyInRange('0', '9') ? c : first;
        }

        int? TableOf(int first, int end) =>
            inRows.Count > 0 && owners[first..end].FirstOrDefault(l => l != null) is { } letter
            && tableAt.TryGetValue((letter.StartX, letter.StartY), out var table) ? table : null;

        void AddBlock(int from, int count)
        {
            var (runs, item, gap) = (new List<Run>(), lines[from].Item, lines[from].AfterGap);
            var carriesOn = end != null && (blocks.Count == running || IsTopOfColumn(end.Last, lines[from]))
                && Continues(end, text, styles, lines, from);
            var wrapped = readLayout && !lines[from].InTable ? WrappedLines(text, lines, from, count) : null;
            if (carriesOn) wrapped ??= new bool[count - 1];
            for (var i = 0; i < count; i++)
            {
                var line = lines[from + i];
                if (i > 0 && wrapped == null && !line.IsMidWord)
                {
                    runs.Add(LineBreak);
                }
                else if (i > 0 && wrapped?[i - 1] == false)
                {
                    Add();
                    (runs, item, gap) = (new List<Run>(), null, false);
                }
                else if (i > 0)
                {
                    JoinLines(runs, new(text, styles, lines[from + i - 1]), new(text, styles, line), hyphens);
                }
                for (var c = i == 0 && item != null ? item.TextStart : line.Start; c < line.End; c++)
                    Append(runs, text[c], styles[c]);
            }
            Add();

            void Add()
            {
                Paragraph paragraph;
                if (carriesOn)
                {
                    paragraph = end!.Paragraph;
                    JoinLines(paragraph.Runs, new(end.Text, end.Styles, end.Last), new(text, styles, lines[from]), hyphens);
                    paragraph.Runs.AddRange(runs);
                    carriesOn = false;
                }
                else
                {
                    paragraph = new Paragraph(runs, runs.Any(r => TextSelectionEngine.ContainsStrongRtl(r.Text.ToString())), gap, item);
                    blocks.Add(paragraph);
                }
                // The text goes on after a header or footer, and after the notes at the foot of the page.
                if (lines[from].IsRunning)
                {
                    running++;
                    return;
                }
                inNotes = end != null && (IsNote(text, lines[from], end.Last) || (inNotes && IsSmallerBelow(lines[from], end.Last)));
                if (!inNotes)
                    end = readLayout ? new OpenEnd(paragraph, text, styles, lines[from + count - 1], lines, from, count) : null;
            }
        }
    }

    /// <summary>The space, where one is needed, between a line's last character and the next line's first.</summary>
    private static void AppendJoin(List<Run> runs, string text, Style[] styles, int last, int first) =>
        AppendJoin(runs, text[last], styles[last], text[first], styles[first]);

    private static void AppendJoin(List<Run> runs, char last, Style before, char first, Style after)
    {
        if (!NeedsSpace(last, first)) return;
        Append(runs, ' ', before.Link == after.Link ? before : before with { Link = null });
    }

    /// <summary>
    /// The letter that wrote each character of <paramref name="text"/>. Copying only ever adds or
    /// drops white space and drops line-end hyphens, so both run in step; a character that cannot
    /// be matched has none.
    /// </summary>
    private static Letter?[] Match(string text, IReadOnlyList<Letter> letters)
    {
        var owners = new Letter?[text.Length];
        var at = 0;
        foreach (var letter in letters)
        {
            foreach (var c in LatinLigatures.Fold(letter.Value))
            {
                var next = at;
                while (next < text.Length && text[next] != c && char.IsWhiteSpace(text[next])) next++;
                if (next >= text.Length || text[next] != c) continue;
                owners[next] = letter;
                at = next + 1;
            }
        }
        return owners;
    }

    private static Line Measure(string text, Letter?[] owners, int start, int end)
    {
        while (start < end && char.IsWhiteSpace(text[start])) start++;
        while (end > start && char.IsWhiteSpace(text[end - 1])) end--;
        var letters = new List<Letter>();
        for (var i = start; i < end; i++)
            if (owners[i] is { } l && !char.IsWhiteSpace(text[i])) letters.Add(l);
        if (letters.Count == 0) return new Line(start, end, 0, 0, 0, 0, 0, Upright: false, EndsHere: false);

        var boxes = letters.Select(l => l.GlyphRectangle.Normalize()).ToList();
        var word = start;
        double wordRight = boxes[0].Right;
        // Chinese and Japanese lines can break after every character.
        for (; word < end && !char.IsWhiteSpace(text[word]) && (word == start || !IsEastAsian(text[word])); word++)
            if (owners[word] is { } l) wordRight = Math.Max(wordRight, l.GlyphRectangle.Normalize().Right);
        var size = Median(boxes.Select(b => b.Height));
        var baseline = Median(letters.Select(l => l.StartY));
        return new Line(start, end,
            boxes.Min(b => b.Left),
            boxes[^1].Right,
            baseline,
            size,
            wordRight - boxes[0].Left,
            letters.All(IsUpright),
            Leader().IsMatch(text[start..end]) || HasColumns())
        {
            StartsWithNote = IsRaised(letters[0]) && !char.IsLetter(text[start]),
            Tallest = boxes.Max(b => b.Height),
            HasRaised = letters.Any(IsRaised),
        };

        // Words side by side, as in the signature blocks of two parties. After its first word a line may have a tab.
        bool HasColumns() => letters.Zip(letters.Skip(1), (a, b) =>
            b.GlyphRectangle.Normalize().Left - Math.Max(a.GlyphRectangle.Normalize().Right, wordRight)).Any(gap => gap > 2.5 * size);

        bool IsRaised(Letter l) => l.GlyphRectangle.Normalize().Height < 0.9 * size && l.StartY > baseline + 0.1 * size;
    }

    /// <summary>The selected text joins a word broken at a line end, so one line of it can be several on the page.</summary>
    private static List<Line> Rows(string text, Letter?[] owners, Line line)
    {
        var rows = new List<Line>();
        var start = line.Start;
        Letter? previous = null;
        for (var i = line.Start; i < line.End && line.Upright; i++)
        {
            if (owners[i] is not { } letter || char.IsWhiteSpace(text[i])) continue;
            // Back to the left on a lower line, or up to the next column.
            var down = previous == null ? 0 : previous.StartY - letter.StartY;
            if ((down > 0.5 * line.Size && letter.StartX < previous!.StartX) || down < -line.Size)
            {
                rows.Add(Row(i));
                start = i;
            }
            previous = letter;
        }
        rows.Add(start == line.Start ? line : Row(line.End));
        return rows;

        Line Row(int end) => Measure(text, owners, start, end) with
        {
            AfterGap = start == line.Start && line.AfterGap, AfterTable = start == line.Start && line.AfterTable,
            InTable = line.InTable, UntaggedTable = line.UntaggedTable,
            IsMidWord = start != line.Start && !char.IsWhiteSpace(text[start - 1]),
        };
    }

    private static bool IsUpright(Letter l) =>
        !l.IsVerticalWriting && Math.Abs(l.BaselineAngle) < 0.001 && !TextSelectionEngine.ContainsStrongRtl(l.Value);

    private static bool NeedsSpace(char before, char after) =>
        before is not ('-' or SoftHyphen or '\u2010' or '\u2013' or '\u2014') && !(IsEastAsian(before) && IsEastAsian(after));

    private static bool IsEastAsian(char c) => c is (>= '\u2E80' and <= '\u9FFF') or (>= '\uF900' and <= '\uFAFF') or (>= '\uFF00' and <= '\uFFEF');

    private static void Append(List<Run> runs, char c, Style style)
    {
        if (runs.Count == 0 || runs[^1] == LineBreak || runs[^1].Style != style)
            runs.Add(new Run(new StringBuilder(), style));
        runs[^1].Text.Append(c);
    }

    // ── Fonts, sizes and links ──────────────────────────────────────────────

    private static Style[] Styles(PdfPage page, string text, Letter?[] owners)
    {
        var fontAt = new Dictionary<(double, double), PdfDictionary?>();
        new TextExtractor(page)
        {
            IncludeFormFieldValues = false,
            FontObserver = (x, y, font) => fontAt.TryAdd((x, y), font),
        }.ExtractLetters();
        var links = page.GetLinks().Where(l => l is { Kind: PdfLinkKind.ExternalUri, Uri: not null }).ToList();
        var fonts = new Dictionary<PdfDictionary, Font?>(ReferenceEqualityComparer.Instance);
        var byLetter = new Dictionary<Letter, Style>(ReferenceEqualityComparer.Instance);
        var styles = new Style[text.Length];
        for (var i = 0; i < text.Length; i++)
        {
            if (owners[i] is { } letter && !char.IsWhiteSpace(text[i]))
            {
                if (!byLetter.TryGetValue(letter, out var style))
                    byLetter[letter] = style = StyleOf(letter);
                styles[i] = style;
            }
        }
        // A space looks like the letter before it, and is part of a link only inside one.
        for (var i = 0; i < text.Length; i++)
        {
            if (styles[i] != null) continue;
            var before = i > 0 ? styles[i - 1] : Style.None;
            var next = i;
            while (next < text.Length && styles[next] == null) next++;
            var link = next < text.Length && styles[next].Link == before.Link ? before.Link : null;
            styles[i] = before with { Link = link };
        }
        return styles;

        Style StyleOf(Letter letter)
        {
            var box = letter.GlyphRectangle.Normalize();
            var (x, y) = ((box.Left + box.Right) / 2, (box.Bottom + box.Top) / 2);
            var link = links.FirstOrDefault(l => Contains(l.Rect.Normalize(), x, y))?.Uri;
            // The invisible text over a scan has a made-up font and size.
            if (letter.IsInvisible || !fontAt.TryGetValue((letter.StartX, letter.StartY), out var dictionary) || dictionary == null)
                return new Style(null, 0, link);
            if (!fonts.TryGetValue(dictionary, out var font))
                fonts[dictionary] = font = ReadFont(page.Document, dictionary);
            // The glyph box, not FontSize, which is 1 in files that put the size in the text matrix.
            var size = TextSelectionEngine.Frame(letter).Normalize().Height;
            return new Style(font, Math.Clamp(Math.Round(size * 2) / 2, 1, 400), link);
        }
    }

    private static bool Contains(PdfRectangle box, double x, double y) =>
        x >= box.Left && x <= box.Right && y >= box.Bottom && y <= box.Top;

    [GeneratedRegex("^[A-Z]{6}\\+")]
    private static partial Regex SubsetPrefix();

    [GeneratedRegex("(?<=[a-z])(?=[A-Z])")]
    private static partial Regex WordStart();

    [GeneratedRegex("Bold|Black|Heavy|Demi", RegexOptions.IgnoreCase)]
    private static partial Regex BoldName();

    [GeneratedRegex("Italic|Oblique", RegexOptions.IgnoreCase)]
    private static partial Regex ItalicName();

    /// <summary>What the font calls itself and how it describes itself (ISO 32000-2 §9.8); null for a Type 3 font.</summary>
    private static Font? ReadFont(PdfDocument document, PdfDictionary font)
    {
        if (font.GetNameOrNull("BaseFont") is not { Length: > 0 } baseFont) return null;
        var described = document.Resolve(font.GetOptional("DescendantFonts") ?? PdfNull.Instance) is PdfArray { Count: > 0 } inner
            && document.Resolve(inner[0]) is PdfDictionary descendant ? descendant : font;
        var descriptor = document.Resolve(described.GetOptional("FontDescriptor") ?? PdfNull.Instance) as PdfDictionary;

        var name = SubsetPrefix().Replace(baseFont, "");
        var flags = Number("Flags") is { } f ? (int)f : 0;
        var bold = BoldName().IsMatch(name) || (flags & (1 << 18)) != 0 || Number("FontWeight") >= 600;
        var italic = ItalicName().IsMatch(name) || (flags & (1 << 6)) != 0;

        var family = (document.Resolve(descriptor?.GetOptional("FontFamily") ?? PdfNull.Instance) as PdfString)?.Value;
        if (string.IsNullOrWhiteSpace(family))
        {
            family = name.Split('-', ',')[0];
            foreach (var ending in new[] { "MT", "PS" })
                if (family.Length > ending.Length + 2 && family.EndsWith(ending, StringComparison.Ordinal)) family = family[..^ending.Length];
            family = WordStart().Replace(family, " ");
        }
        // Only what a font name needs: this goes into CSS and RTF.
        family = string.Concat(family.Where(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '-')).Trim();
        family = family switch { "" => "Times New Roman", "Times" => "Times New Roman", "Courier" => "Courier New", _ => family };
        var kind = (flags & 1) != 0 || family.StartsWith("Courier", StringComparison.Ordinal) ? Family.Mono
            : (flags & 2) != 0 || family.StartsWith("Times", StringComparison.Ordinal) ? Family.Serif
            : Family.Sans;
        return new Font(family, kind, bold, italic);

        double? Number(string key) =>
            document.Resolve(descriptor?.GetOptional(key) ?? PdfNull.Instance).TryGetNumber(out var n) ? n : null;
    }
}
