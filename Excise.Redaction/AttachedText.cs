using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using Excise.Content.Text;
using Excise.Content.Text.Search;

namespace Excise.Redaction;

/// <summary>
/// Cuts the redacted text out of an attached text file as a reader of that file sees it: XML, HTML and JSON
/// write some characters as codes (#2763), and data files write amounts and dates their own way (#2764).
/// </summary>
internal static partial class AttachedText
{
    /// <summary>How a file is written. <see cref="Markup"/> is XML, <see cref="Html"/> also anything with tags that isn't well formed.</summary>
    internal enum Syntax { Plain, Csv, Markup, Html, Json }

    /// <param name="Text">The file without the terms; null when nothing was cut.</param>
    /// <param name="CutValues">An amount or a date was cut where it is written another way.</param>
    /// <param name="Doubt">Why the file may still hold the redacted text; null when nothing says so.</param>
    /// <param name="WholeEntries">How many entries, tags, attributes and addresses went whole, because the rest would have shown the term.</param>
    internal sealed record Result(string? Text, bool CutValues, string? Doubt, int WholeEntries = 0);

    /// <summary>Elements that do not end a word.</summary>
    [GeneratedRegex(@"</?(?:a|abbr|b|big|em|font|i|mark|s|small|span|strong|sub|sup|u)(?:\s[^>]*)?>", RegexOptions.IgnoreCase)]
    private static partial Regex InlineTag();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tag();

    [GeneratedRegex(@"\\(?:u([0-9a-fA-F]{4})|([""\\/bfnrt]))")]
    private static partial Regex JsonEscape();

    internal static Result Redact(string text, Syntax syntax, IReadOnlyList<string> terms, MatchRules rules)
    {
        var values = new WrittenValues(terms);
        var original = text;
        if (syntax == Syntax.Markup && !IsXml(text)) syntax = Syntax.Html;
        var isMarkup = syntax is Syntax.Markup or Syntax.Html;
        var isData = syntax == Syntax.Markup || (syntax == Syntax.Json && IsJson(text));

        // What follows a known pattern first, while the pattern is still there to read.
        (text, var wholeEntries) = AttachedEntries.Remove(text, syntax, isData, TermSpans, shown => values.Find(shown, isMarkup: false));
        text = CutAll(text, shown =>
        {
            var addresses = AttachedEntries.Addresses(shown, syntax == Syntax.Csv, TermSpans);
            wholeEntries += addresses.Count;
            return addresses;
        });

        // Values first, so 529.8700 goes whole and does not leave its zeros.
        var beforeValues = text;
        text = CutAll(text, shown => values.Find(shown, isMarkup));
        var cutValues = !ReferenceEquals(text, beforeValues);

        foreach (var term in terms)
        {
            text = CutAll(text, shown => TermMatch.Spans(shown, term, RulesFor(term)));
        }

        // Cutting one term can join another, and some spellings no cut reaches: the file then goes empty.
        if (terms.Any(term => Holds(Shown(text).Text, term)))
            text = string.Empty;
        // A cut across the file's own marks would leave a file no program can read.
        if (isData && text.Length > 0 && !(syntax == Syntax.Json ? IsJson(text) : IsXml(text)))
            text = string.Empty;

        return new Result(text == original ? null : text, cutValues, Doubt(), wholeEntries);

        List<(int Start, int End)> TermSpans(string shown) =>
            terms.SelectMany(term => TermMatch.Spans(shown, term, RulesFor(term))).ToList();

        bool Holds(string value, string term) =>
            TermMatch.Holds(value, [term], RulesFor(term));

        MatchRules RulesFor(string term) => IsReference(term) ? rules.IgnoringSeparators() : rules;

        string? Doubt()
        {
            var shown = Shown(text).Text;
            if (isMarkup)
            {
                if (MarkupText.HasUnknownReference(text))
                    return "it writes some characters as codes that Excise cannot read, so the redacted text may still be in it";
                // Tags first: a decoded &lt; does not start any.
                var plain = new[] { text, InlineTag().Replace(text, "") }.Select(t => Shown(Tag().Replace(t, " ")).Text);
                if (plain.Any(reading => terms.Any(term => Holds(reading, term))))
                    return "the redacted text is still in it, split across several elements";
            }
            return values.HoldsWholeNumber(shown, isMarkup)
                ? "a whole number in it equals a redacted amount; Excise cannot tell whether it is that amount, so it was left"
                : null;
        }

        (string Text, int[]? Offsets) Shown(string written) => Read(written, syntax);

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

    /// <summary><paramref name="written"/> with its character codes read, and where each character starts; null offsets when there is no code.</summary>
    internal static (string Text, int[]? Offsets) Read(string written, Syntax syntax) => syntax switch
    {
        Syntax.Markup or Syntax.Html when MarkupText.Decode(written) is { } read => read,
        Syntax.Json when DecodeJson(written) is { } read => read,
        _ => (written, null),
    };

    private static bool IsJson(string text)
    {
        try
        {
            using var _ = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = AttachedEntries.MaxDepth });
            return true;
        }
        catch (JsonException) { return false; }
    }

    private static bool IsXml(string text)
    {
        try
        {
            // The text is decoded already, so an encoding the file names doesn't matter here.
            using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Ignore,
                XmlResolver = null,
            });
            while (reader.Read())
                if (reader.Depth > AttachedEntries.MaxDepth) return false;
            return true;
        }
        catch (XmlException) { return false; }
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
