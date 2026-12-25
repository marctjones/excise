using System.Text;
using System.Text.RegularExpressions;
using Excise.Core.Text;

namespace Excise.Core.Redaction;

/// <summary>
/// Cuts the redacted text out of an attached text file as a reader of that file sees it: XML, HTML and JSON
/// write some characters as codes (#2763), and data files write amounts and dates their own way (#2764).
/// </summary>
internal static partial class AttachedText
{
    internal enum Syntax { Plain, Markup, Json }

    /// <param name="Text">The file without the terms; null when nothing was cut.</param>
    /// <param name="CutValues">An amount or a date was cut where it is written another way.</param>
    /// <param name="Doubt">Why the file may still hold the redacted text; null when nothing says so.</param>
    internal sealed record Result(string? Text, bool CutValues, string? Doubt);

    /// <summary>Elements that do not end a word.</summary>
    [GeneratedRegex(@"</?(?:a|abbr|b|big|em|font|i|mark|s|small|span|strong|sub|sup|u)(?:\s[^>]*)?>", RegexOptions.IgnoreCase)]
    private static partial Regex InlineTag();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tag();

    [GeneratedRegex(@"\\(?:u([0-9a-fA-F]{4})|([""\\/bfnrt]))")]
    private static partial Regex JsonEscape();

    internal static Result Redact(
        string text, Syntax syntax, IReadOnlyList<string> terms, bool caseSensitive, bool wholeWord, SeparatorMatching separators)
    {
        var values = new WrittenValues(terms);
        var original = text;

        // Values first, so 529.8700 goes whole and does not leave its zeros.
        var beforeValues = text;
        text = CutAll(text, shown => values.Find(shown, syntax == Syntax.Markup));
        var cutValues = !ReferenceEquals(text, beforeValues);

        foreach (var term in terms)
        {
            var rule = IsReference(term) ? separators.IgnoringSeparators : separators;
            text = CutAll(text, shown => TermMatch.Spans(shown, term, caseSensitive, wholeWord, rule));
        }

        // Cutting one term can join another, and some spellings no cut reaches: the file then goes empty.
        if (terms.Any(term => Holds(Shown(text).Text, term)))
            text = string.Empty;

        return new Result(text == original ? null : text, cutValues, Doubt());

        bool Holds(string value, string term) =>
            TermMatch.Holds(value, [term], caseSensitive, wholeWord, IsReference(term) ? separators.IgnoringSeparators : separators);

        string? Doubt()
        {
            var shown = Shown(text).Text;
            if (syntax == Syntax.Markup)
            {
                if (MarkupText.HasUnknownReference(text))
                    return "it writes some characters as codes that Excise cannot read, so the redacted text may still be in it";
                // Tags first: a decoded &lt; does not start any.
                var plain = new[] { text, InlineTag().Replace(text, "") }.Select(t => Shown(Tag().Replace(t, " ")).Text);
                if (plain.Any(reading => terms.Any(term => Holds(reading, term))))
                    return "the redacted text is still in it, split across several elements";
            }
            return values.HoldsWholeNumber(shown, syntax == Syntax.Markup)
                ? "a whole number in it equals a redacted amount; Excise cannot tell whether it is that amount, so it was left"
                : null;
        }

        (string Text, int[]? Offsets) Shown(string written) => syntax switch
        {
            Syntax.Markup when MarkupText.Decode(written) is { } read => read,
            Syntax.Json when DecodeJson(written) is { } read => read,
            _ => (written, null),
        };

        string CutAll(string written, Func<string, List<(int Start, int End)>> find)
        {
            // Each pass shortens the text, so this ends.
            while (true)
            {
                var (shown, offsets) = Shown(written);
                var spans = find(shown);
                if (spans.Count == 0) return written;
                var kept = new StringBuilder(written.Length);
                var at = 0;
                foreach (var (start, end) in spans)
                {
                    kept.Append(written, at, (offsets?[start] ?? start) - at);
                    at = offsets == null ? end : EndOf(offsets, end);
                }
                written = kept.Append(written, at, written.Length - at).ToString();
            }
        }
    }

    /// <summary>The written offset where shown character <paramref name="end"/> starts, past a code that shows as two characters.</summary>
    private static int EndOf(int[] offsets, int end)
    {
        while (offsets[end] == offsets[end - 1]) end++;
        return offsets[end];
    }

    /// <summary>
    /// An account, phone or tax number. Pages print it in groups and data files do not, so spaces and hyphens in it are ignored.
    /// </summary>
    private static bool IsReference(string term) =>
        term.Count(char.IsAsciiDigit) >= 6 && term.All(c => char.IsLetterOrDigit(c) || TermMatch.IsSeparator(c) || c == '+');

    private static (string Text, int[] Offsets)? DecodeJson(string json)
    {
        var escapes = JsonEscape().Matches(json);
        if (escapes.Count == 0) return null;
        var text = new StringBuilder(json.Length);
        var offsets = new List<int>(json.Length + 1);
        var at = 0;
        foreach (Match escape in escapes)
        {
            for (; at < escape.Index; at++) { text.Append(json[at]); offsets.Add(at); }
            text.Append(escape.Groups[1].Success
                ? (char)Convert.ToInt32(escape.Groups[1].Value, 16)
                : escape.Groups[2].Value[0] switch { 'b' => '\b', 'f' => '\f', 'n' => '\n', 'r' => '\r', 't' => '\t', var c => c });
            offsets.Add(at);
            at += escape.Length;
        }
        for (; at < json.Length; at++) { text.Append(json[at]); offsets.Add(at); }
        offsets.Add(at);
        return (text.ToString(), offsets.ToArray());
    }
}
