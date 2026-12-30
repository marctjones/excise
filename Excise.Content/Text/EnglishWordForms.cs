using System;
using System.Collections.Generic;
using System.Linq;

namespace Excise.Content.Text;

/// <summary>
/// #2067: which English words are forms of one another, for the opt-in word-forms match
/// (<see cref="SeparatorMatching.WordForms"/>). Two mechanisms, as the issue designed: a
/// table of irregular forms (<c>goose</c>/<c>geese</c>, <c>go</c>/<c>went</c>/<c>gone</c>,
/// <c>burn</c>/<c>burnt</c>), which is exact, and suffix rules for regular forms (-s/-es,
/// -ed, -ing, -er/-est), which can over-match (<c>numb</c> and <c>number</c>).
/// </summary>
/// <remarks>
/// Two words are forms of one another when their <see cref="Keys"/> overlap. A word's keys
/// are the word itself, every base the table lists it under, and the stems the rules give.
/// Words are lower-case letters as <see cref="TermMatch.MatchSpace"/> leaves them with case
/// folded; anything else (digits, underscores, other scripts) passes through as a key of
/// its own and matches only itself.
/// </remarks>
internal static class EnglishWordForms
{
    private const string ResourceName = "WordForms/english-irregular-forms.txt";

    /// <summary>
    /// A rule's stem shorter than this is dropped, except a bare -s, -es or -ing stem the table
    /// lists as a base (<c>goes</c>, <c>does</c>, <c>doing</c>): <c>bed</c> is not <c>be</c> + d.
    /// </summary>
    private const int MinimumStemLength = 3;

    // form -> the bases the table lists it under; and every base, so a short base counts as a stem.
    private static readonly (Dictionary<string, string[]> BasesOf, HashSet<string> Bases) Table = Load();

    /// <summary>True when <paramref name="a"/> and <paramref name="b"/> (lower case) are forms of one word.</summary>
    internal static bool AreForms(string a, string b) => Keys(a).Overlaps(Keys(b));

    /// <summary>
    /// The keys of a lower-case word: itself, the bases the irregular table lists it
    /// under, and the stems the suffix rules give that are long enough or are a base.
    /// </summary>
    internal static HashSet<string> Keys(string word) => new(KeysOf(word), StringComparer.Ordinal);

    /// <summary><see cref="Keys"/> one at a time, possibly repeated: what a match tests against a term's keys.</summary>
    internal static IEnumerable<string> KeysOf(string word)
    {
        yield return word;
        if (Table.BasesOf.TryGetValue(word, out var bases))
            foreach (var baseForm in bases) yield return baseForm;
        foreach (var stem in Stems(word))
            yield return stem;
    }

    /// <summary>
    /// The stems the regular suffix rules give for <paramref name="word"/>: every reading,
    /// since a rule cannot tell <c>goosed</c> (goose + d) from <c>burned</c> (burn + ed).
    /// Readings that are not words are harmless: they only match the same non-word.
    /// </summary>
    internal static IEnumerable<string> Stems(string word) =>
        RuleStems(word).Where(s => s.Stem.Length >= MinimumStemLength || (s.ShortBaseAllowed && Table.Bases.Contains(s.Stem)))
            .Select(s => s.Stem);

    private static IEnumerable<(string Stem, bool ShortBaseAllowed)> RuleStems(string word)
    {
        if (word.Length < 3 || !IsLowerAsciiWord(word)) yield break;

        // Plural and third person: -s, -es, -ies, -ves.
        if (word.EndsWith("ies", StringComparison.Ordinal) && word.Length > 4) yield return (word[..^3] + "y", false);
        if (word.EndsWith("ves", StringComparison.Ordinal))
        {
            yield return (word[..^3] + "f", false);
            yield return (word[..^3] + "fe", false);
        }
        if (word.EndsWith("es", StringComparison.Ordinal)) yield return (word[..^2], true);
        if (word.EndsWith('s') && !word.EndsWith("ss", StringComparison.Ordinal)) yield return (word[..^1], true);

        // Past: -ed, -d, -ied, and a doubled final consonant (stopped).
        foreach (var stem in SuffixStems(word, "ed")) yield return (stem, false);
        // Present participle: -ing, -e dropped (making), doubled (running), -ie to -y (dying).
        if (word.EndsWith("ying", StringComparison.Ordinal) && word.Length >= 5) yield return (word[..^4] + "ie", false);
        if (word.EndsWith("ing", StringComparison.Ordinal) && word[..^3].IndexOfAny(['a', 'e', 'i', 'o', 'u', 'y']) >= 0)
            yield return (word[..^3], true);
        foreach (var stem in SuffixStems(word, "ing")) yield return (stem, false);
        // Comparative and superlative (and the agent noun): -er, -est.
        foreach (var stem in SuffixStems(word, "er")) yield return (stem, false);
        foreach (var stem in SuffixStems(word, "est")) yield return (stem, false);

        // Compounds of man: chairmen, policemen.
        if (word.EndsWith("men", StringComparison.Ordinal) && word.Length > 4) yield return (word[..^3] + "man", false);
    }

    /// <summary>
    /// The stems of <paramref name="word"/> less a suffix that starts with a vowel:
    /// the bare stem, the stem with the <c>e</c> the suffix replaced (goosed, nicer),
    /// a final <c>i</c> read as <c>y</c> (tried, happier) and a doubled final
    /// consonant undoubled (stopped, bigger). None when the stem has no vowel: an English
    /// stem has one, and without the check <c>thing</c> read as the + ing and <c>shed</c>
    /// as she + d.
    /// </summary>
    private static IEnumerable<string> SuffixStems(string word, string suffix)
    {
        if (!word.EndsWith(suffix, StringComparison.Ordinal) || word.Length <= suffix.Length) yield break;
        var stem = word[..^suffix.Length];
        if (stem.IndexOfAny(['a', 'e', 'i', 'o', 'u', 'y']) < 0) yield break;
        yield return stem;
        yield return stem + "e";
        if (stem.EndsWith('i') && stem.Length > 1) yield return stem[..^1] + "y";
        if (stem.Length >= 2 && stem[^1] == stem[^2] && !IsVowel(stem[^1])) yield return stem[..^1];
    }

    private static bool IsVowel(char c) => c is 'a' or 'e' or 'i' or 'o' or 'u';

    private static bool IsLowerAsciiWord(string word)
    {
        foreach (var c in word)
            if (c is < 'a' or > 'z') return false;
        return true;
    }

    private static (Dictionary<string, string[]>, HashSet<string>) Load()
    {
        var basesOf = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var bases = new HashSet<string>(StringComparer.Ordinal);
        using var stream = typeof(EnglishWordForms).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded resource {ResourceName} is missing.");
        using var reader = new System.IO.StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var baseForm = words[0];
            bases.Add(baseForm);
            for (var i = 1; i < words.Length; i++)
            {
                if (!basesOf.TryGetValue(words[i], out var list)) basesOf[words[i]] = list = new List<string>();
                if (!list.Contains(baseForm)) list.Add(baseForm);
            }
        }
        // A base is also a form of itself, so 'lay' (a base) reads as both lay and lie.
        foreach (var baseForm in bases)
        {
            if (!basesOf.TryGetValue(baseForm, out var list)) basesOf[baseForm] = list = new List<string>();
            if (!list.Contains(baseForm)) list.Add(baseForm);
        }
        var frozen = new Dictionary<string, string[]>(basesOf.Count, StringComparer.Ordinal);
        foreach (var (form, list) in basesOf) frozen[form] = list.ToArray();
        return (frozen, bases);
    }
}
