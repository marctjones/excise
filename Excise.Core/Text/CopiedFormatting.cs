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
        var blocks = new List<Block>();
        var plain = new List<string>();
        foreach (var part in parts)
        {
            var own = Blocks(part, readLayout);
            blocks.AddRange(own);
            plain.Add(readLayout ? Plain(own) : part.Text);
        }
        return (Html(blocks), Rtf(blocks), string.Join('\n', plain));
    }

    // ── From letters to paragraphs ──────────────────────────────────────────

    /// <summary>A line of the selected text: where it starts and ends there, and on the page.</summary>
    private sealed record Line(int Start, int End, double Left, double Right, double CentreY, double Size, double FirstWord, bool Upright, bool HasLeader)
    {
        public bool AfterGap { get; init; }

        /// <summary>Nothing before this line can run on into it: a table or its edge is between them.</summary>
        public bool AfterTable { get; init; }

        /// <summary>A row of a table without tags, or a line of one of its cells. It ends where the row does.</summary>
        public bool InTable { get; init; }

        public ListItem? Item { get; set; }
    }

    private static List<Block> Blocks(CopiedPart part, bool readLayout)
    {
        var text = part.Text;
        var owners = Match(text, OverprintedGlyphs.Representatives(part.Letters));
        var styles = Styles(part.Page, text, owners);
        var cells = readLayout ? TableCells(part.Page, text, owners) : null;
        var inRows = readLayout
            ? TableRows.Find(part.Page.Letters, TextSelectionEngine.EstimateColumnGap(part.Page.Letters)).Keys
                .Select(l => (l.StartX, l.StartY)).ToHashSet()
            : [];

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
            else if (!blank)
            {
                var line = Measure(text, owners, start, i) with { AfterGap = afterGap, AfterTable = afterTable, InTable = InRow(start, i) };
                // Words taken from inside a line keep the spaces that were selected with them.
                if (start == 0 && i == text.Length) line = line with { Start = 0, End = i };
                content.Add(line);
                (afterGap, afterTable) = (false, false);
            }
            else if (i > start || (i < text.Length && text[i] == '\n' && i > 0 && text[i - 1] == '\n'))
            {
                afterGap |= i == text.Length || text[i] == '\n';
            }
            start = i < text.Length && text[i] == '\n' ? i + 1 : i;
        }
        if (readLayout) FindListItems(content.OfType<Line>().ToList(), text, owners, styles);

        var blocks = new List<Block>();
        var lines = new List<Line>();
        foreach (var piece in content)
        {
            if (piece is Line line)
            {
                if (lines.Count > 0 && (line.AfterGap || line.AfterTable || line.InTable != lines[^1].InTable || StartsBlock(text, lines, line))) EndBlock();
                lines.Add(line);
            }
            else
            {
                EndBlock();
                blocks.Add((Table)piece);
            }
        }
        EndBlock();
        return blocks;

        bool InRow(int first, int end) =>
            inRows.Count > 0 && owners[first..end].FirstOrDefault(l => l != null) is { } letter &&
            inRows.Contains((letter.StartX, letter.StartY));

        void EndBlock()
        {
            if (lines.Count == 0) return;
            var wrapped = readLayout && !lines[0].InTable ? WrappedLines(text, lines) : null;
            var (runs, item, gap) = (new List<Run>(), lines[0].Item, lines[0].AfterGap);
            for (var i = 0; i < lines.Count; i++)
            {
                if (i > 0 && wrapped == null)
                {
                    runs.Add(LineBreak);
                }
                else if (i > 0 && !wrapped![i - 1])
                {
                    Add();
                    (runs, item, gap) = (new List<Run>(), null, false);
                }
                else if (i > 0)
                {
                    AppendJoin(runs, text, styles, lines[i - 1].End - 1, lines[i].Start);
                }
                for (var c = i == 0 && item != null ? item.TextStart : lines[i].Start; c < lines[i].End; c++)
                    Append(runs, text[c], styles[c]);
            }
            Add();
            lines.Clear();

            void Add() => blocks.Add(new Paragraph(
                runs, runs.Any(r => TextSelectionEngine.ContainsStrongRtl(r.Text.ToString())), gap, item));
        }
    }

    /// <summary>The space, where one is needed, between a line's last character and the next line's first.</summary>
    private static void AppendJoin(List<Run> runs, string text, Style[] styles, int last, int first)
    {
        if (!NeedsSpace(text[last], text[first])) return;
        var (before, after) = (styles[last], styles[first]);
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
        if (letters.Count == 0) return new Line(start, end, 0, 0, 0, 0, 0, Upright: false, HasLeader: false);

        var boxes = letters.Select(l => l.GlyphRectangle.Normalize()).ToList();
        var word = start;
        double wordRight = boxes[0].Right;
        // Chinese and Japanese lines can break after every character.
        for (; word < end && !char.IsWhiteSpace(text[word]) && (word == start || !IsEastAsian(text[word])); word++)
            if (owners[word] is { } l) wordRight = Math.Max(wordRight, l.GlyphRectangle.Normalize().Right);
        return new Line(start, end,
            boxes.Min(b => b.Left),
            boxes[^1].Right, // a word joined over a line end: the second half is where the line now ends
            (boxes[0].Bottom + boxes[0].Top) / 2,
            boxes.Select(b => b.Height).Order().ElementAt(boxes.Count / 2),
            wordRight - boxes[0].Left,
            letters.All(l => !l.IsVerticalWriting && Math.Abs(l.BaselineAngle) < 0.001
                             && !TextSelectionEngine.ContainsStrongRtl(l.Value)),
            Leader().IsMatch(text[start..end]));
    }

    // The dots of a table of contents, up to the page number, or a blank to fill in that ends the
    // line: the next line is an entry of its own, or the label under the blank.
    [GeneratedRegex(@"(\.\s?){5}|_{3}$")]
    private static partial Regex Leader();

    /// <summary>A list item, a heading in another size, or the top of the next column.</summary>
    private static bool StartsBlock(string text, List<Line> block, Line line)
    {
        var (first, previous) = (block[0], block[^1]);
        return line.Item != null
            // Three digits are a page or section number that a wrapped line happens to start with ("at / 708. Because"),
            // and a letter that is not part of a list is a name ("Smith / v. Jones", "by / J. Smith").
            || (TextSelectionEngine.TryGetListMarker(text[line.Start..line.End], out var marker)
                && marker.Count(char.IsDigit) < 3 && !(marker.EndsWith('.') && char.IsLetter(marker[0])))
            || Math.Max(previous.Size, line.Size) > 1.15 * Math.Min(previous.Size, line.Size)
            || line.CentreY >= previous.CentreY
            // Text back at the margin after the indented lines of a list item.
            || (first.Item != null && line.Left < first.Left + (previous.Left > first.Left + 0.5 * first.Size ? 0.3 : -0.5) * first.Size);
    }

    /// <summary>
    /// Which lines carry on into the next one, or null when the block is not running text. A line
    /// was wrapped when the next word had no room left on it. Verse, addresses and forms break
    /// earlier than that or are narrow, and keep their line ends.
    /// </summary>
    private static bool[]? WrappedLines(string text, List<Line> block)
    {
        const double minimumWidthInEms = 18;
        var (left, right) = (block.Min(l => l.Left), block.Max(l => l.Right));
        if (block.Count < 2 || block.Any(l => !l.Upright) || right - left < minimumWidthInEms * block[0].Size)
            return null;
        var wrapped = new bool[block.Count - 1];
        for (var i = 0; i < wrapped.Length; i++)
            wrapped[i] = !block[i].HasLeader && right - block[i].Right < block[i + 1].FirstWord + 0.3 * block[i].Size
                && !MayBreakKoreanWord(text, block[i].End, block[i + 1].Start);
        return wrapped.Count(w => w) * 2 >= wrapped.Length ? wrapped : null;
    }

    /// <summary>
    /// Korean has spaces between words and also wraps inside them. Without a space at the line end
    /// the page does not say which it was.
    /// </summary>
    private static bool MayBreakKoreanWord(string text, int end, int next) =>
        IsHangul(text[end - 1]) && IsHangul(text[next]) && text[end] == '\n';

    private static bool IsHangul(char c) => c is >= '\uAC00' and <= '\uD7A3';

    private static bool NeedsSpace(char before, char after) =>
        before is not ('-' or '\u2010' or '\u2013' or '\u2014') && !(IsEastAsian(before) && IsEastAsian(after));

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
