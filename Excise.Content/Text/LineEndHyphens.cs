using System.Text;
using System.Text.RegularExpressions;

namespace Excise.Content.Text;

/// <summary>
/// Puts a word broken at a line end back together (#836), keeping the hyphen of a compound such
/// as <c>attorney-client</c> (#2620). The page does not say which hyphens the typesetter added,
/// so the rest of its text decides: the same word printed whole, the same compound printed
/// inside a line, or both halves printed as words of their own. Without such a sign the hyphen
/// is taken as the typesetter's, which is right for most line ends in set text.
/// </summary>
internal static partial class LineEndHyphens
{
    // The word before the hyphen may itself hold hyphens ("mother-in-\nlaw").
    [GeneratedRegex(@"([\p{L}\p{M}]+(?:-[\p{L}\p{M}]+)*)-\n(\p{Ll}[\p{L}\p{M}]*)")]
    private static partial Regex Break();

    [GeneratedRegex(@"[\p{L}\p{M}]+(?:-[\p{L}\p{M}]+)*")]
    private static partial Regex Word();

    // First halves that make compounds. Each also starts plain words (selfish, wellness,
    // longer), so the second half has to be a word's length and not an ending.
    private static readonly HashSet<string> CompoundStarts = new(StringComparer.OrdinalIgnoreCase)
    {
        "self", "well", "cross", "long", "short", "high", "low", "full", "half", "third",
        "old", "two", "three", "four", "five",
    };

    private static readonly string[] Endings =
        ["ness", "ening", "ened", "ship", "ment", "ward", "able", "fully", "fold", "teen"];

    // Words that also start longer words (without, understand, forward), so finding both
    // halves on the page says nothing about these.
    private static readonly HashSet<string> WordStarts = new(StringComparer.OrdinalIgnoreCase)
    {
        "for", "with", "under", "over", "out", "per", "some", "any", "every", "there", "where",
        "here", "what", "when", "who", "how", "through", "not", "can", "may", "never", "none",
        "off", "one", "her", "him", "them", "our", "your", "after", "before", "the", "and", "but",
        "are", "all", "act", "part", "house", "other", "more", "less", "how", "now", "man", "men",
        "pro", "pre", "sub", "con", "dis", "mis", "non", "inter", "super", "trans", "counter",
    };

    /// <param name="text">Joined text, one line per visual line.</param>
    /// <param name="pageText">The rest of what the page says; only read when a word is broken.</param>
    public static string Join(string text, Func<string> pageText)
    {
        if (!text.Contains("-\n", StringComparison.Ordinal)) return text;

        HashSet<string>? words = null;
        // Repeats because a word can be broken twice over three narrow lines.
        for (var match = Break().Match(text); match.Success; match = Break().Match(text))
        {
            words ??= WordsOf(pageText());
            var (start, end) = (match.Groups[1].Value, match.Groups[2].Value);
            var joined = IsCompound(start, end, words) ? $"{start}-{end}" : start + end;
            text = new StringBuilder(text, 0, match.Index, text.Length)
                .Append(joined).Append(text, match.Index + match.Length, text.Length - match.Index - match.Length)
                .ToString();
        }
        return text;
    }

    private static bool IsCompound(string start, string end, HashSet<string> words)
    {
        if (words.Contains($"{start}-{end}")) return true;
        if (words.Contains(start + end)) return false;
        // "mother-in-\nlaw": the typesetter's hyphens do not come in pairs inside one word.
        if (start.Contains('-', StringComparison.Ordinal)) return true;
        if (CompoundStarts.Contains(start))
            return end.Length >= 4 && !Endings.Any(e => end.StartsWith(e, StringComparison.Ordinal));
        return start.Length >= 4 && end.Length >= 4 && !WordStarts.Contains(start) &&
               words.Contains(start) && words.Contains(end);
    }

    /// <summary>The page's words, without the halves of its broken ones.</summary>
    private static HashSet<string> WordsOf(string pageText)
    {
        var words = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in Word().Matches(Break().Replace(pageText, " ")))
        {
            words.Add(match.Value);
            if (match.Value.Contains('-', StringComparison.Ordinal))
                words.UnionWith(match.Value.Split('-'));
        }
        return words;
    }
}
