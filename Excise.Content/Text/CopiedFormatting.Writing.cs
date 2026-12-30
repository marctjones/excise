using System.Globalization;
using System.Net;
using System.Text;

namespace Excise.Content.Text;

/// <summary>Writes copied blocks as HTML, RTF and plain text (#2621).</summary>
internal static partial class CopiedFormatting
{
    /// <summary>
    /// Places list items for HTML and RTF, where a list ends at the next ordinary paragraph: the
    /// first item after that is on the outermost level again. A PDF's tags can nest an item several
    /// levels deeper than the one before it; here it is one level deeper, as a list needs (#2861).
    /// </summary>
    private sealed class ListPlace
    {
        private readonly List<int> _open = []; // the PDF's level of each list around the current item

        public void End() => _open.Clear();

        /// <returns>The item's level, and whether a list that is still open ends before it.</returns>
        public (int Level, bool Starts) Next(ListItem item)
        {
            if (item.StartsList) _open.Clear();
            while (_open.Count > 0 && _open[^1] > item.Level) _open.RemoveAt(_open.Count - 1);
            var starts = _open.Count == 0;
            if (starts || _open[^1] < item.Level) _open.Add(item.Level);
            return (_open.Count - 1, starts);
        }
    }

    // ── HTML ────────────────────────────────────────────────────────────────

    private static string Html(List<Block> blocks)
    {
        var sb = new StringBuilder("<html><head><meta charset=\"utf-8\"></head><body><!--StartFragment-->");
        var place = new ListPlace();
        var open = new List<(ListItem Last, string End)>(); // the lists around the current item
        foreach (var block in blocks)
        {
            if (block is Paragraph { Item: { } item } entry)
            {
                var (level, starts) = place.Next(item);
                CloseLists(starts ? 0 : level + 1);
                if (open.Count > level)
                {
                    if (Continues(open[level].Last, item)) sb.Append("</li>");
                    else CloseLists(level);
                }
                if (open.Count == level) OpenList(item, entry.RightToLeft);
                open[level] = open[level] with { Last = item };
                AppendItemStart(sb, item, entry.Runs);
                AppendHtml(sb, entry.Runs);
                if (NeedsNormalWeight(item, entry.Runs)) sb.Append("</span>");
                continue;
            }
            place.End();
            CloseLists(0);
            if (block is Table table)
            {
                AppendHtml(sb, table);
            }
            else if (block is Paragraph paragraph)
            {
                // Words from inside one paragraph go into the middle of another without starting a new one.
                if (blocks.Count > 1) sb.Append(paragraph.RightToLeft ? "<p dir=\"rtl\">" : "<p>");
                AppendHtml(sb, paragraph.Runs);
                if (blocks.Count > 1) sb.Append("</p>");
            }
        }
        CloseLists(0);
        return sb.Append("<!--EndFragment--></body></html>").ToString();

        void OpenList(ListItem item, bool rightToLeft)
        {
            var direction = rightToLeft ? " dir=\"rtl\"" : "";
            if (item.Kind == Numbering.Bullet)
            {
                sb.Append(CultureInfo.InvariantCulture, $"<ul{direction}>");
                open.Add((item, "</li></ul>"));
                return;
            }
            var type = item.Kind switch
            {
                Numbering.LowerLetter => "a", Numbering.UpperLetter => "A",
                Numbering.LowerRoman => "i", Numbering.UpperRoman => "I", _ => "1",
            };
            // LibreOffice drops a start number that comes after the type, and may number a list that says it
            // starts at 1 apart from its own next items (#2787).
            var start = item.Number == 1 ? "" : string.Create(CultureInfo.InvariantCulture, $" start=\"{item.Number}\"");
            sb.Append(CultureInfo.InvariantCulture, $"<ol{start} type=\"{type}\"{direction}>");
            open.Add((item, "</li></ol>"));
        }

        void CloseLists(int left)
        {
            for (; open.Count > left; open.RemoveAt(open.Count - 1)) sb.Append(open[^1].End);
        }
    }

    /// <summary>The list writes this item's marker by itself after <paramref name="last"/>.</summary>
    private static bool Continues(ListItem last, ListItem item) =>
        item.Kind == last.Kind && (item.Kind == Numbering.Bullet || item.Number == last.Number + 1);

    /// <summary>The number looks like the words after it, and is bold where the page has it bold.</summary>
    private static void AppendItemStart(StringBuilder sb, ListItem item, List<Run> runs)
    {
        sb.Append("<li");
        if (runs[0].Style.Font is { } font)
        {
            sb.Append(" style=\"");
            AppendCss(sb, font, runs[0].Style.Size);
            if (IsBold(item)) sb.Append(";font-weight:bold");
            sb.Append('"');
        }
        sb.Append('>');
        // Only the number is meant to be bold, not every word of the item.
        if (NeedsNormalWeight(item, runs)) sb.Append("<span style=\"font-weight:normal\">");
    }

    private static bool NeedsNormalWeight(ListItem item, List<Run> runs) => runs[0].Style.Font != null && IsBold(item);

    private static bool IsBold(ListItem item) => item.Kind != Numbering.Bullet && item.Style.Font is { Bold: true };

    private static void AppendCss(StringBuilder sb, Font font, double size) =>
        sb.Append("font-family:'").Append(font.Name).Append("',")
          .Append(font.Family switch { Family.Serif => "serif", Family.Mono => "monospace", _ => "sans-serif" })
          .Append(CultureInfo.InvariantCulture, $";font-size:{size:0.#}pt");

    private static void AppendHtml(StringBuilder sb, List<Run> runs)
    {
        foreach (var run in runs)
        {
            var (text, style) = (run.Text.ToString(), run.Style);
            if (run == LineBreak) { sb.Append("<br>"); continue; }
            var font = style.Font;
            if (style.Link != null) sb.Append("<a href=\"").Append(WebUtility.HtmlEncode(style.Link)).Append("\">");
            if (font != null)
            {
                sb.Append("<span style=\"");
                AppendCss(sb, font, style.Size);
                sb.Append("\">");
            }
            if (font is { Bold: true }) sb.Append("<b>");
            if (font is { Italic: true }) sb.Append("<i>");
            sb.Append(WebUtility.HtmlEncode(text));
            if (font is { Italic: true }) sb.Append("</i>");
            if (font is { Bold: true }) sb.Append("</b>");
            if (font != null) sb.Append("</span>");
            if (style.Link != null) sb.Append("</a>");
        }
    }

    private static void AppendHtml(StringBuilder sb, Table table)
    {
        sb.Append("<table border=\"1\" cellspacing=\"0\" cellpadding=\"4\" style=\"border-collapse:collapse\"")
          .Append(table.RightToLeft ? " dir=\"rtl\">" : ">");
        foreach (var row in table.Rows)
        {
            sb.Append("<tr>");
            foreach (var cell in row.Where(c => !c.Covered))
            {
                sb.Append("<td valign=\"top\"");
                if (cell.ColumnSpan > 1) sb.Append(CultureInfo.InvariantCulture, $" colspan=\"{cell.ColumnSpan}\"");
                if (cell.RowSpan > 1) sb.Append(CultureInfo.InvariantCulture, $" rowspan=\"{cell.RowSpan}\"");
                sb.Append('>');
                AppendHtml(sb, cell.Runs);
                sb.Append("</td>");
            }
            sb.Append("</tr>");
        }
        sb.Append("</table>");
    }

    // ── RTF ─────────────────────────────────────────────────────────────────

    /// <summary>One list of the RTF list table: for each level in use, its first item and that item's words.</summary>
    private sealed class RtfList
    {
        public SortedDictionary<int, (ListItem First, Style Text)> Levels { get; } = [];
    }

    private static string Rtf(List<Block> blocks)
    {
        var fonts = new List<(string Name, Family Family)> { ("Arial", Family.Sans) };
        var lists = new List<RtfList>();
        var body = new StringBuilder();
        var place = new ListPlace();
        var last = new Dictionary<int, ListItem>(); // the item each level of the current list has reached
        for (var i = 0; i < blocks.Count; i++)
        {
            if (blocks[i] is not Paragraph { Item: { } item } entry)
            {
                place.End();
                if (blocks[i] is Table table)
                {
                    AppendRtf(body, table, fonts);
                    continue;
                }
                var paragraph = (Paragraph)blocks[i];
                body.Append(paragraph.RightToLeft ? "\\pard\\rtlpar\\sa160 " : "\\pard\\sa160 ");
                AppendRtf(body, paragraph.Runs, fonts);
                if (i < blocks.Count - 1) body.Append("\\par\n");
                continue;
            }
            var (level, starts) = place.Next(item);
            if (starts || !Fits(level, item))
            {
                lists.Add(new RtfList());
                last.Clear();
            }
            lists[^1].Levels.TryAdd(level, (item, entry.Runs[0].Style));
            foreach (var deeper in last.Keys.Where(l => l > level).ToList()) last.Remove(deeper);
            last[level] = item;
            body.Append(CultureInfo.InvariantCulture, $"\\pard{(entry.RightToLeft ? "\\rtlpar" : "")}\\ls{lists.Count}\\ilvl{level}\\fi-360\\li{720 + 360 * level}\\sa80 ");
            body.Append("{\\listtext ");
            AppendRtf(body, item.Marker);
            body.Append("\\tab }");
            AppendRtf(body, entry.Runs, fonts);
            body.Append("\\par\n"); // the paragraph mark is what holds the list
        }
        var listTable = ListTable(lists);
        var fontTable = string.Concat(fonts.Select((f, i) => string.Create(CultureInfo.InvariantCulture,
            $"{{\\f{i}{f.Family switch { Family.Serif => "\\froman", Family.Mono => "\\fmodern", _ => "\\fswiss" }} {f.Name};}}")));
        return $"{{\\rtf1\\ansi\\ansicpg1252\\uc1\\deff0{{\\fonttbl{fontTable}}}\n{listTable}{body}}}";

        // The current list would write this item's marker by itself. A level starts over under each new item above it.
        bool Fits(int level, ListItem item)
        {
            if (last.TryGetValue(level, out var before)) return Continues(before, item);
            return !lists[^1].Levels.TryGetValue(level, out var own) || (own.First.Kind == item.Kind && own.First.Number == item.Number);
        }

        string ListTable(List<RtfList> all)
        {
            if (all.Count == 0) return "";
            var sb = new StringBuilder("{\\*\\listtable");
            for (var i = 0; i < all.Count; i++)
            {
                sb.Append(CultureInfo.InvariantCulture, $"{{\\list\\listtemplateid{i + 1}");
                for (var level = 0; level <= MaxListLevel; level++)
                {
                    var known = all[i].Levels.TryGetValue(level, out var use);
                    var kind = known ? use.First.Kind : Numbering.Bullet;
                    var format = kind switch
                    {
                        Numbering.Decimal => 0, Numbering.UpperRoman => 1, Numbering.LowerRoman => 2,
                        Numbering.UpperLetter => 3, Numbering.LowerLetter => 4, _ => 23,
                    };
                    sb.Append(CultureInfo.InvariantCulture,
                        $"{{\\listlevel\\levelnfc{format}\\leveljc0\\levelfollow0\\levelstartat{(known ? Math.Max(use.First.Number, 1) : 1)}");
                    if (kind == Numbering.Bullet)
                    {
                        sb.Append("{\\leveltext\\'01");
                        AppendRtf(sb, known ? use.First.Marker : "•");
                        sb.Append(";}{\\levelnumbers;}");
                    }
                    else
                    {
                        sb.Append(CultureInfo.InvariantCulture, $"{{\\leveltext\\'02\\'0{level}.;}}{{\\levelnumbers\\'01;}}");
                    }
                    if (known) AppendCharacterFormat(sb, use.Text, IsBold(use.First), italic: false, fonts);
                    sb.Append(CultureInfo.InvariantCulture, $"\\fi-360\\li{720 + 360 * level}}}");
                }
                sb.Append(CultureInfo.InvariantCulture, $"\\listid{i + 1}}}");
            }
            sb.Append("}\n{\\*\\listoverridetable");
            for (var i = 1; i <= all.Count; i++)
                sb.Append(CultureInfo.InvariantCulture, $"{{\\listoverride\\listid{i}\\listoverridecount0\\ls{i}}}");
            return sb.Append("}\n").ToString();
        }
    }

    private static void AppendRtf(StringBuilder body, Table table, List<(string Name, Family Family)> fonts)
    {
        foreach (var row in table.Rows)
        {
            body.Append(CultureInfo.InvariantCulture, $"\\trowd\\trgaph{CellMargin}\\trleft0").Append(table.RightToLeft ? "\\rtlrow" : "");
            foreach (var cell in row)
            {
                // Pages keeps a merge across columns only when each column is its
                // own cell, with \clmgf on the first and \clmrg on the rest (#2775).
                for (var i = 0; i < cell.ColumnSpan; i++)
                {
                    if (cell.RowSpan > 1) body.Append(cell.Covered ? "\\clvmrg" : "\\clvmgf");
                    if (cell.ColumnSpan > 1) body.Append(i == 0 ? "\\clmgf" : "\\clmrg");
                    foreach (var side in "tlbr") body.Append("\\clbrdr").Append(side).Append("\\brdrs\\brdrw10");
                    var end = (int)Math.Round(20 * table.ColumnEnds[cell.Column + i]);
                    body.Append(CultureInfo.InvariantCulture, $"\\cellx{end}");
                }
            }
            body.Append('\n');
            foreach (var cell in row)
            {
                body.Append("\\pard\\intbl ");
                AppendRtf(body, cell.Runs, fonts);
                body.Append("\\cell\n");
                for (var i = 1; i < cell.ColumnSpan; i++)
                    body.Append("\\pard\\intbl \\cell\n");
            }
            body.Append("\\row\n");
        }
        body.Append("\\pard\n");
    }

    private static void AppendRtf(StringBuilder body, List<Run> runs, List<(string Name, Family Family)> fonts)
    {
        foreach (var run in runs)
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
                AppendCharacterFormat(body, style, font.Bold, font.Italic, fonts);
                body.Append(' ');
            }
            AppendRtf(body, text);
            body.Append('}');
            if (style.Link != null) body.Append("}}");
        }
    }

    private static void AppendCharacterFormat(
        StringBuilder sb, Style style, bool bold, bool italic, List<(string Name, Family Family)> fonts)
    {
        if (style.Font is not { } font) return;
        var number = fonts.IndexOf((font.Name, font.Family));
        if (number < 0) { number = fonts.Count; fonts.Add((font.Name, font.Family)); }
        sb.Append(CultureInfo.InvariantCulture, $"\\f{number}\\fs{(int)Math.Round(style.Size * 2)}");
        if (bold) sb.Append("\\b");
        if (italic) sb.Append("\\i");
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

    // ── Plain text ──────────────────────────────────────────────────────────

    /// <summary>One line for each paragraph and list item, and tabs between the cells of a table.</summary>
    private static string Plain(List<Block> blocks)
    {
        var sb = new StringBuilder();
        foreach (var block in blocks)
        {
            if (sb.Length > 0) sb.Append(block.AfterGap ? "\n\n" : "\n");
            if (block is Table table)
            {
                sb.AppendJoin('\n', table.Rows.Select(row => string.Concat(row.Select((cell, i) =>
                    (i > 0 ? "\t" : "") + Words(cell.Runs, " ") + new string('\t', cell.ColumnSpan - 1)))));
            }
            else if (block is Paragraph paragraph)
            {
                if (paragraph.Item is { } item) sb.Append(' ', 2 * item.Level).Append(item.Marker).Append(' ');
                sb.Append(Words(paragraph.Runs, "\n"));
            }
        }
        return sb.ToString();

        static string Words(List<Run> runs, string lineBreak) =>
            string.Concat(runs.Select(r => r == LineBreak ? lineBreak : r.Text.ToString()));
    }
}
