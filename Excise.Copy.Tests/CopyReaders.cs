using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Excise.Copy.Tests;

/// <summary>Reads HTML, RTF and plain text into the structure the scorer compares.</summary>
internal static class CopyReaders
{
    public static CopiedDocument Read(CopyFormat format, string payload) => format switch
    {
        CopyFormat.Html => ReadHtml(payload),
        CopyFormat.Rtf => ReadRtf(payload),
        _ => ReadPlain(payload),
    };

    public static List<string> Tokenize(string text)
    {
        var words = new List<string>();
        var current = new StringBuilder();
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                Flush(words, current);
                continue;
            }
            current.Append(c);
        }
        Flush(words, current);
        return words;
    }

    private static void Flush(List<string> words, StringBuilder current)
    {
        if (current.Length == 0) return;
        var token = current.ToString().Trim().Trim('.', ',', ';', ':', '!', '?', '"', '\'', '(', ')', '[', ']');
        current.Clear();
        if (token.Length == 0) return;
        words.Add(token);
    }

    public static CopiedDocument ReadPlain(string text)
    {
        var doc = new CopiedDocument();
        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        foreach (var block in Regex.Split(normalized.Trim(), @"\n\s*\n"))
        {
            var paragraph = block.Trim();
            if (paragraph.Length == 0) continue;
            doc.Paragraphs.Add(Collapse(paragraph));
            foreach (var word in Tokenize(paragraph))
                doc.Words.Add(new CopiedWord(word, Bold: false, Italic: false));
        }
        if (doc.Paragraphs.Count == 0 && Tokenize(normalized).Count > 0)
        {
            doc.Paragraphs.Add(Collapse(normalized));
            foreach (var word in Tokenize(normalized))
                doc.Words.Add(new CopiedWord(word, Bold: false, Italic: false));
        }
        return doc;
    }

    public static CopiedDocument ReadHtml(string html)
    {
        var doc = new CopiedDocument();
        var body = html;
        var start = html.IndexOf("<!--StartFragment-->", StringComparison.Ordinal);
        var end = html.IndexOf("<!--EndFragment-->", StringComparison.Ordinal);
        if (start >= 0 && end > start)
            body = html[(start + "<!--StartFragment-->".Length)..end];

        var bold = 0;
        var italic = 0;
        var listLevel = -1;
        var listStack = new List<(string Tag, int Next, string Type)>();
        var inCell = false;
        var row = -1;
        var col = -1;
        var cellText = new StringBuilder();
        var paragraph = new StringBuilder();
        var linkHref = (string?)null;
        var linkText = new StringBuilder();
        var i = 0;
        while (i < body.Length)
        {
            if (body[i] == '<')
            {
                var close = body.IndexOf('>', i);
                if (close < 0) break;
                var raw = body[(i + 1)..close].Trim();
                i = close + 1;
                var closing = raw.StartsWith('/');
                var name = TagName(closing ? raw[1..] : raw);
                if (name is "html" or "head" or "body" or "meta" or "span" or "br")
                {
                    if (name == "br") paragraph.Append('\n');
                    continue;
                }
                if (name is "b" or "strong")
                {
                    bold += closing ? -1 : 1;
                    continue;
                }
                if (name is "i" or "em")
                {
                    italic += closing ? -1 : 1;
                    continue;
                }
                if (name == "a")
                {
                    if (!closing)
                    {
                        linkHref = Attr(raw, "href");
                        linkText.Clear();
                    }
                    else if (linkHref != null)
                    {
                        doc.Links.Add(new CopiedLink(Collapse(linkText.ToString()), linkHref));
                        linkHref = null;
                    }
                    continue;
                }
                if (name is "ul" or "ol")
                {
                    if (!closing)
                    {
                        FlushParagraph(doc, paragraph);
                        listLevel++;
                        var type = Attr(raw, "type") ?? (name == "ol" ? "1" : "disc");
                        var startAt = int.TryParse(Attr(raw, "start"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
                            ? n : 1;
                        listStack.Add((name, startAt, type));
                    }
                    else if (listStack.Count > 0)
                    {
                        listStack.RemoveAt(listStack.Count - 1);
                        listLevel--;
                    }
                    continue;
                }
                if (name == "li")
                {
                    if (!closing && listStack.Count > 0)
                    {
                        FlushParagraph(doc, paragraph);
                        var list = listStack[^1];
                        doc.Lists.Add(new CopiedListItem(Math.Max(listLevel, 0), Marker(list.Tag, list.Type, list.Next)));
                        listStack[^1] = list with { Next = list.Next + 1 };
                    }
                    else FlushParagraph(doc, paragraph);
                    continue;
                }
                if (name == "p")
                {
                    FlushParagraph(doc, paragraph);
                    continue;
                }
                if (name == "table")
                {
                    FlushParagraph(doc, paragraph);
                    if (!closing) { row = -1; }
                    continue;
                }
                if (name == "tr")
                {
                    if (!closing) { row++; col = -1; }
                    continue;
                }
                if (name is "td" or "th")
                {
                    if (!closing)
                    {
                        inCell = true;
                        col++;
                        cellText.Clear();
                    }
                    else
                    {
                        inCell = false;
                        var text = Collapse(cellText.ToString());
                        doc.Cells.Add(new CopiedCell(row, col, text));
                        foreach (var word in Tokenize(text))
                            doc.Words.Add(new CopiedWord(word, bold > 0, italic > 0));
                    }
                    continue;
                }
                continue;
            }

            var next = body.IndexOf('<', i);
            if (next < 0) next = body.Length;
            var chunk = WebUtility.HtmlDecode(body[i..next]);
            i = next;
            if (inCell) cellText.Append(chunk);
            else paragraph.Append(chunk);
            if (linkHref != null) linkText.Append(chunk);
            if (!inCell)
            {
                foreach (var word in Tokenize(chunk))
                    doc.Words.Add(new CopiedWord(word, bold > 0, italic > 0));
            }
        }
        FlushParagraph(doc, paragraph);
        return doc;
    }

    public static CopiedDocument ReadRtf(string rtf)
    {
        var doc = new CopiedDocument();
        var bold = false;
        var italic = false;
        var skipDestination = 0;
        var groupDepth = 0;
        var paragraph = new StringBuilder();
        var listMarker = new StringBuilder();
        var inListText = false;
        var ilvl = 0;
        var inTable = false;
        var row = -1;
        var col = -1;
        var cellText = new StringBuilder();
        var pendingHref = (string?)null;
        var inFldRslt = false;
        var fldRslt = new StringBuilder();
        var i = 0;
        while (i < rtf.Length)
        {
            var c = rtf[i];
            if (c == '{')
            {
                groupDepth++;
                i++;
                // Skip destinations such as fonttbl, except \*\fldinst, which holds HYPERLINK.
                if (i < rtf.Length && rtf[i] == '\\' && i + 1 < rtf.Length && rtf[i + 1] == '*'
                    && rtf.AsSpan(i).IndexOf("fldinst", StringComparison.Ordinal) < 0)
                    skipDestination = groupDepth;
                continue;
            }
            if (c == '}')
            {
                if (skipDestination == groupDepth) skipDestination = 0;
                if (inListText) { /* listtext group ends with the tab already handled */ }
                groupDepth--;
                i++;
                continue;
            }
            if (skipDestination > 0) { i++; continue; }
            if (c == '\\')
            {
                i++;
                if (i >= rtf.Length) break;
                if (rtf[i] is '\\' or '{' or '}')
                {
                    AppendChar(rtf[i]);
                    i++;
                    continue;
                }
                if (rtf[i] == '\'')
                {
                    if (i + 2 < rtf.Length
                        && int.TryParse(rtf.AsSpan(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex))
                    {
                        AppendChar((char)hex);
                        i += 3;
                        continue;
                    }
                }
                var start = i;
                while (i < rtf.Length && char.IsLetter(rtf[i])) i++;
                var word = rtf[start..i];
                var sign = 1;
                if (i < rtf.Length && rtf[i] == '-') { sign = -1; i++; }
                var numStart = i;
                while (i < rtf.Length && char.IsDigit(rtf[i])) i++;
                int? number = numStart < i
                    ? sign * int.Parse(rtf[numStart..i], CultureInfo.InvariantCulture)
                    : null;
                if (i < rtf.Length && rtf[i] == ' ') i++;

                switch (word)
                {
                    case "b": bold = number is not 0; break;
                    case "i": italic = number is not 0; break;
                    case "par":
                        FlushRtfParagraph();
                        break;
                    case "tab":
                        if (inListText)
                        {
                            doc.Lists.Add(new CopiedListItem(ilvl, listMarker.ToString().Trim()));
                            listMarker.Clear();
                            inListText = false;
                        }
                        else AppendChar('\t');
                        break;
                    case "line": AppendChar('\n'); break;
                    case "ilvl": ilvl = number ?? 0; break;
                    case "intbl": inTable = true; break;
                    case "trowd":
                        inTable = true;
                        row++;
                        col = -1;
                        break;
                    case "cell":
                        col++;
                        var cell = Collapse(cellText.ToString());
                        doc.Cells.Add(new CopiedCell(Math.Max(row, 0), col, cell));
                        foreach (var w in Tokenize(cell))
                            doc.Words.Add(new CopiedWord(w, bold, italic));
                        cellText.Clear();
                        break;
                    case "row":
                        inTable = false;
                        break;
                    case "listtext":
                        inListText = true;
                        listMarker.Clear();
                        break;
                    case "field":
                        break;
                    case "fldinst":
                        break;
                    case "fldrslt":
                        inFldRslt = true;
                        fldRslt.Clear();
                        break;
                }

                if (word == "fldinst" || LooksLikeHyperlink(rtf, i))
                {
                    var href = ReadHyperlink(rtf, ref i);
                    if (href != null) pendingHref = href;
                }
                continue;
            }

            AppendChar(c);
            i++;
        }
        FlushRtfParagraph();
        if (pendingHref != null && fldRslt.Length > 0)
            doc.Links.Add(new CopiedLink(Collapse(fldRslt.ToString()), pendingHref));
        return doc;

        void AppendChar(char ch)
        {
            if (inListText) { listMarker.Append(ch); return; }
            if (inFldRslt) fldRslt.Append(ch);
            if (inTable) { cellText.Append(ch); return; }
            paragraph.Append(ch);
            if (!char.IsWhiteSpace(ch))
            {
                // words are flushed with the paragraph so runs join
            }
        }

        void FlushRtfParagraph()
        {
            var text = Collapse(paragraph.ToString());
            paragraph.Clear();
            if (text.Length == 0) return;
            doc.Paragraphs.Add(text);
            foreach (var w in Tokenize(text))
                doc.Words.Add(new CopiedWord(w, bold, italic));
            if (inFldRslt && pendingHref != null)
            {
                doc.Links.Add(new CopiedLink(Collapse(fldRslt.ToString()), pendingHref));
                pendingHref = null;
                inFldRslt = false;
                fldRslt.Clear();
            }
        }
    }

    private static bool LooksLikeHyperlink(string rtf, int i) =>
        i < rtf.Length && rtf.AsSpan(i).StartsWith("HYPERLINK", StringComparison.OrdinalIgnoreCase);

    private static string? ReadHyperlink(string rtf, ref int i)
    {
        var slice = rtf[Math.Max(0, i - 8)..];
        var match = Regex.Match(rtf[i..], @"HYPERLINK\s+""([^""]+)""", RegexOptions.IgnoreCase);
        if (!match.Success) match = Regex.Match(slice, @"HYPERLINK\s+""([^""]+)""", RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value : null;
    }

    private static void FlushParagraph(CopiedDocument doc, StringBuilder paragraph)
    {
        var text = Collapse(paragraph.ToString());
        paragraph.Clear();
        if (text.Length == 0) return;
        doc.Paragraphs.Add(text);
    }

    private static string Collapse(string text) =>
        Regex.Replace(text.Replace('\n', ' ').Replace('\t', ' '), @"\s+", " ").Trim();

    private static string TagName(string raw)
    {
        var end = 0;
        while (end < raw.Length && char.IsLetterOrDigit(raw[end])) end++;
        return raw[..end].ToLowerInvariant();
    }

    private static string? Attr(string raw, string name)
    {
        var match = Regex.Match(raw, name + @"\s*=\s*""([^""]*)""", RegexOptions.IgnoreCase);
        return match.Success ? WebUtility.HtmlDecode(match.Groups[1].Value) : null;
    }

    private static string Marker(string tag, string type, int number)
    {
        if (tag == "ul") return "•";
        return type switch
        {
            "a" => ToLetters(number, upper: false) + ".",
            "A" => ToLetters(number, upper: true) + ".",
            "i" => ToRoman(number).ToLowerInvariant() + ".",
            "I" => ToRoman(number) + ".",
            _ => number.ToString(CultureInfo.InvariantCulture) + ".",
        };
    }

    private static string ToLetters(int n, bool upper)
    {
        var sb = new StringBuilder();
        while (n > 0)
        {
            n--;
            sb.Insert(0, (char)((upper ? 'A' : 'a') + n % 26));
            n /= 26;
        }
        return sb.Length == 0 ? (upper ? "A" : "a") : sb.ToString();
    }

    private static string ToRoman(int n)
    {
        if (n <= 0) return "I";
        var map = new (int V, string S)[]
        {
            (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I"),
        };
        var sb = new StringBuilder();
        foreach (var (v, s) in map)
            while (n >= v) { sb.Append(s); n -= v; }
        return sb.ToString();
    }
}
