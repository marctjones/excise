using System;
using System.Net;
using System.Text;

namespace Excise.Core.Redaction.Recovery;

/// <summary>The text of a saved web page, for collecting its words. Not a browser: it knows tags, comments and scripts, no styles.</summary>
internal static class HtmlText
{
    /// <summary>Tags inside a line of text. Any other ends the paragraph or cell.</summary>
    private static readonly string[] Inline =
        ["a", "abbr", "b", "bdi", "bdo", "big", "cite", "code", "dfn", "em", "font", "i", "mark", "q", "s", "small", "span", "strong", "sub", "sup", "time", "u", "wbr"];

    private static readonly string[] Skipped = ["script", "style", "noscript", "template", "svg"];

    /// <param name="paragraphEnd">Written where a paragraph, cell or heading ends.</param>
    public static string Of(string html, char paragraphEnd)
    {
        ArgumentNullException.ThrowIfNull(html);
        var text = new StringBuilder(html.Length / 2);
        for (var i = 0; i < html.Length;)
        {
            var open = html.IndexOf('<', i);
            if (open < 0) open = html.Length;
            text.Append(WebUtility.HtmlDecode(html[i..open]));
            if (open == html.Length) break;

            if (string.CompareOrdinal(html, open, "<!--", 0, 4) == 0)
            {
                i = After(html, "-->", open + 4);
                continue;
            }
            var name = TagName(html, open + 1);
            if (name.Length == 0 && open + 1 < html.Length && html[open + 1] is not ('/' or '!' or '?'))
            {
                text.Append('<');   // "a < b"
                i = open + 1;
                continue;
            }
            i = EndOfTag(html, open + 1);
            if (Array.Exists(Skipped, tag => tag.Equals(name, StringComparison.OrdinalIgnoreCase)) && html[i - 2] != '/')
            {
                var close = html.IndexOf("</" + name, i, StringComparison.OrdinalIgnoreCase);
                i = close < 0 ? html.Length : After(html, ">", close);
            }
            var tagName = name.Length > 0 ? name : TagName(html, open + 2);
            if (!Array.Exists(Inline, tag => tag.Equals(tagName, StringComparison.OrdinalIgnoreCase))) text.Append(paragraphEnd);
        }
        return text.ToString();
    }

    private static string TagName(string html, int start)
    {
        var end = start;
        while (end < html.Length && char.IsAsciiLetterOrDigit(html[end])) end++;
        return start < html.Length && end > start && char.IsAsciiLetter(html[start]) ? html[start..end] : "";
    }

    /// <summary>Past the end of a tag. A &gt; inside a quoted value doesn't end it.</summary>
    private static int EndOfTag(string html, int i)
    {
        var quote = '\0';
        for (; i < html.Length; i++)
        {
            var c = html[i];
            if (quote != '\0') { if (c == quote) quote = '\0'; }
            else if (c is '"' or '\'' && html[i - 1] == '=') quote = c;
            else if (c == '>') return i + 1;
        }
        return html.Length;
    }

    private static int After(string html, string mark, int from)
    {
        var at = html.IndexOf(mark, Math.Min(from, html.Length), StringComparison.Ordinal);
        return at < 0 ? html.Length : at + mark.Length;
    }
}
