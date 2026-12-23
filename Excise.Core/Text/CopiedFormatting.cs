using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;

namespace Excise.Core.Text;

/// <summary>One page's share of a selection: its plain text and the letters that text was joined from.</summary>
internal sealed record CopiedPart(PdfPage Page, string Text, IReadOnlyList<Letter> Letters);

/// <summary>
/// A selection as HTML and RTF, for Word, Pages, OneNote and other apps that keep formatting (#2621).
/// The words are the plain text's own: letters are matched to that text to find each character's
/// font, size and link, so both versions always say the same thing.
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

    private sealed record Paragraph(List<Run> Runs, bool RightToLeft);

    /// <param name="joinLines">
    /// Join the lines of a paragraph where it is clear that they are one, so that it wraps to the
    /// other app's page. False keeps every line end.
    /// </param>
    public static (string Html, string Rtf) Build(IReadOnlyList<CopiedPart> parts, bool joinLines)
    {
        var paragraphs = parts.SelectMany(part => Paragraphs(part, joinLines)).ToList();
        return (Html(paragraphs), Rtf(paragraphs));
    }

    // ── From letters to paragraphs ──────────────────────────────────────────

    /// <summary>A line of the plain text: where it starts and ends there, and on the page.</summary>
    private sealed record Line(int Start, int End, double Left, double Right, double CentreY, double Size, double FirstWord, bool Upright, bool HasLeader);

    private static List<Paragraph> Paragraphs(CopiedPart part, bool joinLines)
    {
        var text = part.Text;
        var owners = Match(text, OverprintedGlyphs.Representatives(part.Letters));
        var styles = Styles(part.Page, text, owners);
        var paragraphs = new List<Paragraph>();
        var block = new List<Line>();
        var start = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && text[i] != '\n') continue;
            if (string.IsNullOrWhiteSpace(text[start..i]))
            {
                EndBlock();
            }
            else
            {
                var line = Measure(text, owners, start, i);
                if (block.Count > 0 && StartsBlock(text, block[^1], line)) EndBlock();
                block.Add(line);
            }
            start = i + 1;
        }
        EndBlock();
        return paragraphs;

        void EndBlock()
        {
            if (block.Count == 0) return;
            var wrapped = joinLines ? WrappedLines(block) : null;
            var runs = new List<Run>();
            for (var i = 0; i < block.Count; i++)
            {
                if (i > 0 && wrapped == null)
                {
                    runs.Add(LineBreak);
                }
                else if (i > 0 && !wrapped![i - 1])
                {
                    Add(runs);
                    runs = new List<Run>();
                }
                else if (i > 0 && NeedsSpace(text[block[i - 1].End - 1], text[block[i].Start]))
                {
                    var (before, after) = (styles[block[i - 1].End - 1], styles[block[i].Start]);
                    Append(runs, ' ', before.Link == after.Link ? before : before with { Link = null });
                }
                for (var c = block[i].Start; c < block[i].End; c++)
                    Append(runs, text[c], styles[c]);
            }
            Add(runs);
            block.Clear();
        }

        void Add(List<Run> runs) => paragraphs.Add(new Paragraph(
            runs, runs.Any(r => TextSelectionEngine.ContainsStrongRtl(r.Text.ToString()))));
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
        for (; word < end && !char.IsWhiteSpace(text[word]); word++)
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

    // The dots of a table of contents, up to the page number: such a line is an entry of its own.
    [GeneratedRegex(@"(\.\s?){5}")]
    private static partial Regex Leader();

    /// <summary>A list item, a heading in another size, or the top of the next column.</summary>
    private static bool StartsBlock(string text, Line previous, Line line) =>
        // Three digits are a page or section number that a wrapped line happens to start with ("at / 708. Because").
        (TextSelectionEngine.TryGetListMarker(text[line.Start..line.End], out var marker) && marker.Count(char.IsDigit) < 3)
        || Math.Max(previous.Size, line.Size) > 1.15 * Math.Min(previous.Size, line.Size)
        || line.CentreY >= previous.CentreY;

    /// <summary>
    /// Which lines carry on into the next one, or null when the block is not running text. A line
    /// was wrapped when the next word had no room left on it. Verse, addresses and forms break
    /// earlier than that or are narrow, and keep their line ends.
    /// </summary>
    private static bool[]? WrappedLines(List<Line> block)
    {
        const double minimumWidthInEms = 18;
        var (left, right) = (block.Min(l => l.Left), block.Max(l => l.Right));
        if (block.Count < 2 || block.Any(l => !l.Upright) || right - left < minimumWidthInEms * block[0].Size)
            return null;
        var wrapped = new bool[block.Count - 1];
        for (var i = 0; i < wrapped.Length; i++)
            wrapped[i] = !block[i].HasLeader && right - block[i].Right < block[i + 1].FirstWord + 0.3 * block[i].Size;
        return wrapped.Count(w => w) * 2 >= wrapped.Length ? wrapped : null;
    }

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

    // ── Writing ─────────────────────────────────────────────────────────────

    private static string Html(List<Paragraph> paragraphs)
    {
        var sb = new StringBuilder("<html><head><meta charset=\"utf-8\"></head><body><!--StartFragment-->");
        foreach (var paragraph in paragraphs)
        {
            // Words from inside one paragraph go into the middle of another without starting a new one.
            if (paragraphs.Count > 1) sb.Append(paragraph.RightToLeft ? "<p dir=\"rtl\">" : "<p>");
            foreach (var run in paragraph.Runs)
            {
                var (text, style) = (run.Text.ToString(), run.Style);
                if (run == LineBreak) { sb.Append("<br>"); continue; }
                var font = style.Font;
                if (style.Link != null) sb.Append("<a href=\"").Append(WebUtility.HtmlEncode(style.Link)).Append("\">");
                if (font != null)
                    sb.Append("<span style=\"font-family:'").Append(font.Name).Append("',")
                      .Append(font.Family switch { Family.Serif => "serif", Family.Mono => "monospace", _ => "sans-serif" })
                      .Append(CultureInfo.InvariantCulture, $";font-size:{style.Size:0.#}pt\">");
                if (font is { Bold: true }) sb.Append("<b>");
                if (font is { Italic: true }) sb.Append("<i>");
                sb.Append(WebUtility.HtmlEncode(text));
                if (font is { Italic: true }) sb.Append("</i>");
                if (font is { Bold: true }) sb.Append("</b>");
                if (font != null) sb.Append("</span>");
                if (style.Link != null) sb.Append("</a>");
            }
            if (paragraphs.Count > 1) sb.Append("</p>");
        }
        return sb.Append("<!--EndFragment--></body></html>").ToString();
    }

    private static string Rtf(List<Paragraph> paragraphs)
    {
        var fonts = new List<(string Name, Family Family)> { ("Arial", Family.Sans) };
        var body = new StringBuilder();
        for (var i = 0; i < paragraphs.Count; i++)
        {
            if (i > 0) body.Append("\\par\n");
            body.Append(paragraphs[i].RightToLeft ? "\\pard\\rtlpar\\sa160 " : "\\pard\\sa160 ");
            foreach (var run in paragraphs[i].Runs)
            {
                var (text, style) = (run.Text.ToString(), run.Style);
                if (run == LineBreak) { body.Append("\\line "); continue; }
                if (style.Link != null)
                {
                    body.Append("{\\field{\\*\\fldinst{HYPERLINK \"");
                    AppendRtf(body, style.Link.Replace("\"", "%22", StringComparison.Ordinal));
                    body.Append("\"}}{\\fldrslt ");
                }
                body.Append('{');
                if (style.Font is { } font)
                {
                    var number = fonts.IndexOf((font.Name, font.Family));
                    if (number < 0) { number = fonts.Count; fonts.Add((font.Name, font.Family)); }
                    body.Append(CultureInfo.InvariantCulture, $"\\f{number}\\fs{(int)Math.Round(style.Size * 2)}");
                    if (font.Bold) body.Append("\\b");
                    if (font.Italic) body.Append("\\i");
                    body.Append(' ');
                }
                AppendRtf(body, text);
                body.Append('}');
                if (style.Link != null) body.Append("}}");
            }
        }
        var table = string.Concat(fonts.Select((f, i) => string.Create(CultureInfo.InvariantCulture,
            $"{{\\f{i}{f.Family switch { Family.Serif => "\\froman", Family.Mono => "\\fmodern", _ => "\\fswiss" }} {f.Name};}}")));
        return $"{{\\rtf1\\ansi\\ansicpg1252\\uc1\\deff0{{\\fonttbl{table}}}\n{body}}}";
    }

    private static void AppendRtf(StringBuilder sb, string text)
    {
        foreach (var c in text)
        {
            if (c is '\\' or '{' or '}') sb.Append('\\').Append(c);
            else if (c is >= ' ' and < '\u007F') sb.Append(c);
            else if (c == '\t') sb.Append("\\tab ");
            else if (c >= ' ') sb.Append(CultureInfo.InvariantCulture, $"\\u{(short)c}?");
        }
    }
}
