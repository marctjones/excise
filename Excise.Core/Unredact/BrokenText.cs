namespace Excise.Core.Redaction.Recovery;

/// <summary>
/// Text in the file that looks as if a word was cut out of it, and the words that would mend it. Every word is a guess:
/// links, scripts and names are also broken in files that nobody redacted.
/// </summary>
/// <param name="Kind">"link", "script", "field name", "destination name", "attached data".</param>
/// <param name="PageNumber">1-based; 0 when it belongs to no page.</param>
/// <param name="Shown">The text around the cut, with the cut marked.</param>
/// <param name="Reason">Why it looks cut, and where the words come from.</param>
/// <param name="Words">What may be missing. Empty when nothing in the file says.</param>
internal sealed record BrokenText(string Kind, int PageNumber, string Shown, string Reason, IReadOnlyList<string> Words)
{
    /// <summary>Redaction leaves shorter words in names and links, because cutting them would break too much.</summary>
    internal const int MinWordLength = 3;

    internal const string Mark = "[…]";

    /// <summary>One line for a report.</summary>
    public string Describe() => $"{Kind}{(PageNumber > 0 ? $" on page {PageNumber}" : "")}: {Shown} ({Reason})";

    /// <summary>Up to 40 characters on each side of <paramref name="at"/>, with the cut marked.</summary>
    internal static string Around(string text, int at)
    {
        const int side = 40;
        var from = Math.Max(0, at - side);
        var to = Math.Min(text.Length, at + side);
        var shown = $"{(from > 0 ? "…" : "")}{text[from..at]}{Mark}{text[at..to]}{(to < text.Length ? "…" : "")}";
        return string.Join(' ', shown.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>
    /// The one piece to take out of <paramref name="whole"/> to get <paramref name="broken"/>, and where it goes; null when
    /// there is none, or when it is too short to say anything. Where several fit, as "ale" and "ler" in some words do, a
    /// whole word wins.
    /// </summary>
    internal static (string Word, int At)? MissingPart(string broken, string whole, StringComparison comparison = StringComparison.Ordinal)
    {
        var length = whole.Length - broken.Length;
        if (length < MinWordLength) return null;
        var before = 0;
        while (before < broken.Length && Same(broken[before], whole[before])) before++;
        var after = 0;
        while (after < broken.Length && Same(broken[^(after + 1)], whole[^(after + 1)])) after++;
        if (before + after < broken.Length) return null;

        (string Word, int At)? found = null;
        for (var at = broken.Length - after; at <= before; at++)
        {
            var word = whole.Substring(at, length).Trim(Separators);
            if (word.Length < MinWordLength || !word.Any(char.IsLetter)) continue;
            var isWhole = (at == 0 || !char.IsLetterOrDigit(whole[at - 1]) || IsSeparator(whole[at]))
                && (at + length == whole.Length || !char.IsLetterOrDigit(whole[at + length]) || IsSeparator(whole[at + length - 1]));
            if (isWhole) return (word, at);
            found ??= (word, at);
        }
        return found;

        bool Same(char a, char b) => comparison == StringComparison.Ordinal ? a == b : char.ToLowerInvariant(a) == char.ToLowerInvariant(b);
    }

    internal static readonly char[] Separators = ['-', '_', '.', ' '];

    internal static bool IsSeparator(char c) => c is '-' or '_' or '.' or ' ';

    /// <summary>
    /// The places from <paramref name="start"/> to <paramref name="end"/> where a separator has no word on one side, or
    /// stands twice, as a cut leaves it: <c>-account</c>, <c>spouse__first</c>.
    /// </summary>
    internal static IEnumerable<int> Holes(string text, int start, int end, string separators = "-_ ")
    {
        if (!text.AsSpan(start, end - start).ContainsAnyExcept(Separators)) yield break;
        for (var i = start; i < end; i = Next(i))
        {
            if (!separators.Contains(text[i])) continue;
            var next = Next(i);
            if (i == start) yield return i;
            else if (next == end) yield return end;
            // Three in a row are a line somebody drew.
            else if (next == i + 2) yield return i + 1;
        }

        int Next(int i)
        {
            var next = i + 1;
            while (next < end && text[next] == text[i] && separators.Contains(text[i])) next++;
            return next;
        }
    }

    /// <summary>
    /// What stands in <paramref name="words"/> where <paramref name="text"/> has the hole <paramref name="at"/>: between
    /// the same words, or beside the same word when the hole is at an end.
    /// </summary>
    internal static IEnumerable<string> FromWords(string text, int start, int end, int at, IReadOnlyList<string> words)
    {
        var before = text[start..at].Split(Separators, StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        var after = text[at..end].Split(Separators, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        for (var i = 0; i < words.Count; i++)
        {
            if (before == null && after != null)
            {
                if (i > 0 && Is(words[i], after)) yield return words[i - 1];
            }
            else if (before != null && Is(words[i], before))
            {
                if (after == null)
                {
                    if (i + 1 < words.Count) yield return words[i + 1];
                }
                else if (i + 2 < words.Count && Is(words[i + 2], after))
                {
                    yield return words[i + 1];
                }
                else if (i + 3 < words.Count && Is(words[i + 3], after))
                {
                    yield return $"{words[i + 1]} {words[i + 2]}";
                }
            }
        }

        static bool Is(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The words of a text, without the marks around them.</summary>
    internal static IReadOnlyList<string> WordsOf(string? text) =>
        (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(word => word.Trim('.', ',', ';', ':', '(', ')', '"', '\'', '“', '”', '?', '!')).Where(word => word.Length > 0).ToList();
}
