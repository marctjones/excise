using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;

namespace Excise.Content.Text;

/// <summary>
/// The one whole-word rule (#1052, #1834). Redaction's string carriers and the GUI
/// search both find a term as a substring and, under whole-word, keep the hit only
/// when a non-word character (or the text edge) bounds it on both sides. A user who
/// sees N whole-word hits must lose exactly those N occurrences.
/// </summary>
/// <remarks>
/// A word character is a letter, digit or underscore: whole-word <c>SECRET</c> does
/// not match inside <c>SECRET_KEY</c>. The page-letter matcher applies the same
/// character test but also treats a neighbour on another line as a boundary.
/// </remarks>
internal static class TermMatch
{
    internal static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_' || IsCombiningMark(c);

    /// <summary>
    /// A combining mark (nonspacing, spacing combining, enclosing) belongs to the letter before it, so it is part of the
    /// word: <c>e</c> + U+0301 + <c>cafe</c> is the word <c>écafe</c>, the same as the precomposed spelling (#2068).
    /// </summary>
    private static bool IsCombiningMark(char c) =>
        char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.NonSpacingMark
            or System.Globalization.UnicodeCategory.SpacingCombiningMark
            or System.Globalization.UnicodeCategory.EnclosingMark;

    /// <summary>The whole-word rule for the span up to <paramref name="end"/>, exclusive: no word character on either side of it.</summary>
    private static bool IsBounded(string value, int start, int end) =>
        (start == 0 || !IsWordChar(value[start - 1])) && (end >= value.Length || !IsWordChar(value[end]));

    /// <summary>
    /// Next occurrence of <paramref name="term"/> at or after <paramref name="startIndex"/>,
    /// or -1. A candidate the whole-word rule rejects is skipped by one character.
    /// </summary>
    internal static int IndexOf(string value, string term, MatchRules rules, int startIndex) =>
        IndexOf(value, term, rules, startIndex, out _);

    /// <summary>
    /// <see cref="IndexOf(string, string, MatchRules, int)"/> with the
    /// length of the text matched, which differs from the term's when
    /// the rules let a separator run match a longer or an empty one.
    /// </summary>
    internal static int IndexOf(string value, string term, MatchRules rules, int startIndex, out int length)
    {
        if (rules.Separators.WordForms)
            return IndexOfWithForms(value, term, rules, startIndex, out length);
        if (!IsKeyed(rules))
            return LiteralIndexOf(value, term, rules, startIndex, out length);

        // Compared in the matching key (MatchingKey: full case fold, accents), each key
        // match mapped back to the value's own characters, so offsets, lengths
        // and the whole-word test stay in the caller's text.
        length = term.Length;
        var keyTerm = KeyOf(term, rules);
        if (keyTerm.Length == 0) return -1;
        var (key, source) = KeyMap(value, rules);
        var k = FirstKeyAtOrAfter(source, startIndex);
        while (k < key.Length)
        {
            var found = LiteralIndexOf(key, keyTerm, rules.InsideWords(), k, out var keyLength);
            if (found < 0) return -1;
            var start = source[found];
            var end = SourceEnd(value, key, source, found + Math.Max(keyLength, 1) - 1);
            if (!rules.WholeWord || IsBounded(value, start, end))
            {
                length = end - start;
                return start;
            }
            k = found + 1;
        }
        return -1;
    }

    /// <summary>
    /// The first key position whose source offset is at or after <paramref name="startIndex"/>, or
    /// <c>source.Length</c>. <paramref name="source"/> never decreases but repeats an offset when one
    /// character keys to several (sharp s to ss), so this is a lower bound, not
    /// <see cref="Array.BinarySearch(Array, object)"/>, which may land on any of the repeats. A page search
    /// calls <see cref="IndexOf(string, string, MatchRules, int, out int)"/> once per hit, and
    /// a linear seek here made finding every hit cost hits x text length (#2087).
    /// </summary>
    internal static int FirstKeyAtOrAfter(int[] source, int startIndex)
    {
        int lo = 0, hi = source.Length;
        while (lo < hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            if (source[mid] < startIndex) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    /// <summary>
    /// True when <paramref name="rules"/> compare in a <see cref="MatchingKey"/> rather than the text itself.
    /// </summary>
    internal static bool IsKeyed(MatchRules rules) =>
        !rules.CaseSensitive || rules.Separators.IgnoreAccents || rules.Separators.IgnoreSeparators;

    /// <summary>The <see cref="MatchingKey"/> of <paramref name="text"/> under these rules.</summary>
    internal static string KeyOf(string text, MatchRules rules) =>
        MatchingKey.Of(text, foldCase: !rules.CaseSensitive, rules.Separators.IgnoreAccents, rules.Separators.IgnoreSeparators);

    /// <summary>
    /// <paramref name="text"/> in the matching space, <see cref="MatchingNormalization.Fold(string)"/>
    /// then <see cref="MatchingKey"/>: what the page matcher and every carrier compare.
    /// </summary>
    internal static string MatchSpace(string text, MatchRules rules) =>
        KeyOf(MatchingNormalization.Fold(text), rules);

    /// <summary>A term as the matchers compare it: in the matching space and trimmed (#942).</summary>
    internal static string Needle(string term, MatchRules rules) =>
        MatchSpace(term, rules).Trim();

    // A page search calls IndexOf once per hit over the same text, so each text's
    // key is kept for as long as the text itself lives, and no longer.
    private static readonly ConditionalWeakTable<string, KeyMaps> KeyMaps_ = new();

    private sealed class KeyMaps
    {
        public readonly (string Key, int[] Source)?[] ByRule = new (string, int[])?[RuleCount];
    }

    private const int RuleCount = 8;

    private static (string Key, int[] Source) KeyMap(string value, MatchRules rules)
    {
        var maps = KeyMaps_.GetValue(value, _ => new KeyMaps());
        var rule = (rules.CaseSensitive ? 0 : 1) | (rules.Separators.IgnoreAccents ? 2 : 0) | (rules.Separators.IgnoreSeparators ? 4 : 0);
        if (maps.ByRule[rule] is { } known) return known;
        var built = MatchingKey.Map(value, foldCase: !rules.CaseSensitive, rules.Separators.IgnoreAccents, rules.Separators.IgnoreSeparators);
        maps.ByRule[rule] = built;
        return built;
    }

    /// <summary>
    /// The exclusive end in <paramref name="value"/> of a key match whose last key
    /// character is <paramref name="lastKey"/>: past the whole code point it came from,
    /// and past the stripped accents that follow it (they have no key character), so
    /// <c>cafe</c> over <c>cafe</c> + U+0301 takes the accent with its letter.
    /// </summary>
    private static int SourceEnd(string value, string key, int[] source, int lastKey)
    {
        var at = source[lastKey];
        var end = at + UnicodeCaseFolding.CodePointWidth(value, at);
        var nextKeyed = lastKey + 1 < key.Length ? source[lastKey + 1] : value.Length;
        while (end < nextKeyed && MatchingKey.IsStrippedAccent(value[end]))
            end++;
        return end;
    }

    private static int LiteralIndexOf(string value, string term, MatchRules rules, int startIndex, out int length)
    {
        const StringComparison comparison = StringComparison.Ordinal;
        length = term.Length;
        if (IsFlexible(term, rules.Separators))
            return FlexibleIndexOf(value, term, comparison, rules, startIndex, out length);

        var at = startIndex;
        while (at <= value.Length - term.Length)
        {
            var found = value.IndexOf(term, at, comparison);
            if (found < 0) return -1;
            var end = found + term.Length;
            if (!rules.WholeWord || IsBounded(value, found, end))
                return found;

            at = found + 1;
        }
        return -1;
    }

    /// <summary>
    /// The first place at or after <paramref name="start"/> where <see cref="MatchEnd"/> could find
    /// <paramref name="needle"/>: every place it passes over holds a plain character before plain text that is not the
    /// needle's first. The length of the text when there is none.
    /// </summary>
    internal static int NextStart(string text, int start, string needle, MatchRules rules)
    {
        var at = text.AsSpan(start).IndexOfAnyExcept(PlainCharactersBut(needle[0], rules.CaseSensitive));
        if (at < 0) return text.Length;
        // The character before one that is not plain may fold together with it.
        return at > 0 && !IsPlain(text[start + at]) ? start + at - 1 : start + at;
    }

    /// <summary>Dashes, curly quotes, bullets and dots: they fold to punctuation, and never together with a character beside them.</summary>
    private static bool IsPunctuation(char c) => c is >= '\u2010' and <= '\u2027';

    private static bool IsPlain(char c) => char.IsAscii(c) || IsPunctuation(c);

    // One set for each first character of a needle, by whether case counts.
    private static readonly SearchValues<char>?[] PlainBut = new SearchValues<char>?[2 * 128];

    private static SearchValues<char> PlainCharactersBut(char first, bool caseSensitive)
    {
        if (!char.IsAscii(first)) return Ascii;
        return PlainBut[first + (caseSensitive ? 128 : 0)] ??= SearchValues.Create(
            [.. Enumerable.Range(0, 0x2028).Select(c => (char)c).Where(c => char.IsAscii(c)
                ? (caseSensitive ? c : char.ToLowerInvariant(c)) != first
                : IsPunctuation(c) && char.IsAsciiLetterOrDigit(first))]);
    }

    private static readonly SearchValues<char> Ascii = SearchValues.Create([.. Enumerable.Range(0, 128).Select(c => (char)c)]);

    /// <summary>
    /// The last index of the shortest span of <paramref name="text"/> from
    /// <paramref name="start"/> whose <see cref="MatchSpace"/> reaches
    /// <paramref name="needle"/> (from <see cref="Needle"/>), with any combining
    /// marks that continue its last cluster; -1 when no span from there folds to
    /// it. The fold changes length both ways (ﬃ 1→3, ß → ss under case folding;
    /// e + U+0301 → é and a whitespace run → one space shrink), so the span grows
    /// one raw character at a time until its fold is as long as the needle. The
    /// page matcher and the carrier cut both map a folded match back to raw text
    /// this way (#1871).
    /// </summary>
    /// <remarks>
    /// A match may start inside the expansion of the first character (needle
    /// <c>se</c> against <c>ße</c>, folded <c>sse</c>), as it may in the string
    /// search over the same fold: the span then starts at that whole character.
    /// </remarks>
    internal static int MatchEnd(string text, int start, string needle, MatchRules rules)
    {
        if (start >= text.Length || needle.Length == 0) return -1;
        // A stripped accent belongs to the letter before it: a match never starts on
        // one, or 'x' would take the accent of the letter before it ('é' + 'x').
        if (rules.Separators.IgnoreAccents && start > 0 && MatchingKey.IsStrippedAccent(text[start])) return -1;
        // Nor, when separators are left out, on a separator: the span starts at the letter.
        if (rules.Separators.IgnoreSeparators && IsSeparator(text[start])) return -1;
        // Nearly every position ends here (NextStart passes over them together): a plain character before plain text folds to itself,
        // and so do the plain letters and digits after it. The needle does not start with a space.
        char Folded(int at) => rules.CaseSensitive ? text[at] : char.ToLowerInvariant(text[at]);
        bool BeforePlain(int at) => at + 1 == text.Length || IsPlain(text[at + 1]);
        if (IsPunctuation(text[start]) && char.IsAsciiLetterOrDigit(needle[0])) return -1;
        if (char.IsAscii(text[start]) && BeforePlain(start))
        {
            if (Folded(start) != needle[0]) return -1;
            // The next letters save folding the text at every place that only starts like the term.
            for (var n = 1; n < needle.Length && start + n < text.Length && char.IsAsciiLetterOrDigit(text[start + n])
                 && BeforePlain(start + n) && (rules.Separators.IsExact || !IsSeparator(needle[n])); n++)
                if (Folded(start + n) != needle[n]) return -1;
        }
        var flexible = IsFlexible(needle, rules.Separators);

        // A window of 4× the needle is the safe upper bound on the raw text that
        // can fold down to it; a raw window SHORTER than the needle can still
        // match, since a lam-alef ligature is one raw char but two needle chars.
        // A flexible needle needs room for a separator run in the text longer
        // than its own.
        var window = Math.Min(flexible ? LongestSpan(needle) : needle.Length * 4, text.Length - start);
        var folded = MatchSpace(text.Substring(start, window), rules);
        var first = MatchSpace(text.Substring(start, UnicodeCaseFolding.CodePointWidth(text, start)), rules).Length;
        for (var offset = 0; offset < Math.Max(first, 1) && offset < folded.Length; offset++)
        {
            var matched = flexible
                ? FlexibleMatchLength(folded, offset, needle, StringComparison.Ordinal, rules.Separators)
                : folded.AsSpan(offset).StartsWith(needle, StringComparison.Ordinal) ? needle.Length : -1;
            if (matched > 0)
                return GrowToFoldedLength(text, start, offset + matched, rules);
        }
        return -1;
    }

    /// <summary>The most raw characters <see cref="MatchEnd"/> reads for <paramref name="needle"/>, before any combining marks that continue the last one.</summary>
    internal static int LongestSpan(string needle) => needle.Length * 4 + 64;

    /// <summary>
    /// The last raw index of the shortest span of <paramref name="text"/> from
    /// <paramref name="start"/> whose <see cref="MatchSpace"/> is
    /// <paramref name="foldedLength"/> long, with any combining marks that
    /// continue its last cluster; -1 past the end.
    /// </summary>
    private static int GrowToFoldedLength(string text, int start, int foldedLength, MatchRules rules)
    {
        var end = start;
        while (end < text.Length && MatchSpace(text.Substring(start, end - start + 1), rules).Length < foldedLength)
            end++;
        if (end >= text.Length) return -1;

        // The last letter's canonical cluster may continue past the minimal span
        // (needle "café" against raw "cafe" + U+0301): the accent goes with it.
        while (end + 1 < text.Length && MatchingNormalization.IsCombiningMark(text[end + 1]))
            end++;
        return end;
    }

    /// <summary>
    /// Does <paramref name="value"/> hold one of <paramref name="terms"/>? Matched raw and,
    /// failing that, as the page matcher matches: in the <see cref="MatchingNormalization"/>
    /// fold, where a soft hyphen, a ligature, a curly quote, a typographic dash or a doubled
    /// space does not hide it (#1871), with whole-word judged on the raw neighbours.
    /// </summary>
    /// <remarks>
    /// Under <see cref="SeparatorMatching.IgnoreSeparators"/>: a hit under the same rule
    /// without it, or the term's letters with separators left out, bounded by non-word
    /// characters in the raw text. <c>S E C R E T</c> is that; <c>le e</c> in
    /// <c>single entry</c> is not, which is what keeps a removed <c>Lee</c> from
    /// re-forming across the words around it (#2246).
    /// </remarks>
    internal static bool Holds(string? value, IReadOnlyList<string> terms, MatchRules rules) =>
        rules.Separators.WordForms
            ? Holds(value, terms, rules.WithoutWordForms())
              || HoldsForm(value, terms, rules.WithoutWordForms().Separators)
        : rules.Separators.IgnoreSeparators
            ? HoldsUnder(value, terms, rules.KeepingSeparators())
              || HoldsUnder(value, terms, rules.AsWholeWord())
            : HoldsUnder(value, terms, rules);

    private static bool HoldsUnder(string? value, IReadOnlyList<string> terms, MatchRules rules)
    {
        if (string.IsNullOrEmpty(value)) return false;
        string? folded = null;
        foreach (var term in terms)
        {
            if (string.IsNullOrEmpty(term)) continue;
            if (IndexOf(value, term, rules, 0) >= 0) return true;
            folded ??= MatchingNormalization.Fold(value);
            if (FoldedSpans(value, folded, term, rules) is { } next && (!rules.WholeWord || next(0).Start >= 0))
                return true;
        }
        return false;
    }

    /// <summary>
    /// <paramref name="value"/> with every term cut out, or null when it holds none. The one
    /// cut every text carrier uses (#1860): a cut can re-form a term (<c>KESKESTRELTREL</c>
    /// less <c>KESTREL</c> is <c>KESTREL</c>, and cutting one term can join another), so the
    /// cut repeats until nothing is left to cut. A term only the fold sees is cut where
    /// <see cref="MatchEnd"/> maps it back to the raw text. Empty when a term is still there
    /// in the fold after that, which no cut of the raw text reaches: the caller then drops
    /// the whole value.
    /// </summary>
    internal static string? Mask(string value, IReadOnlyList<string> terms, MatchRules rules)
    {
        if (!Holds(value, terms, rules)) return null;
        var masked = value;
        for (var cut = true; cut;)
        {
            // Each productive pass shortens the value, so this ends.
            cut = false;
            foreach (var term in terms)
            {
                if (Cut(masked, term, rules) is not { } shorter) continue;
                masked = shorter;
                cut = true;
            }
        }
        return Holds(masked, terms, rules) ? string.Empty : masked;
    }

    /// <summary>
    /// <paramref name="value"/> less every occurrence of <paramref name="term"/>: the raw
    /// ones, or when there are none, the spans whose fold is the term's; null when neither.
    /// </summary>
    private static string? Cut(string value, string term, MatchRules rules) =>
        rules.Separators.WordForms
            ? CutWithForms(value, term, rules.WithoutWordForms())
        : rules.Separators.IgnoreSeparators
            ? CutUnder(value, term, rules.KeepingSeparators())
              ?? CutUnder(value, term, rules.AsWholeWord())
            : CutUnder(value, term, rules);

    private static string? CutUnder(string value, string term, MatchRules rules)
    {
        var spans = SpansUnder(value, term, rules);
        if (spans.Count == 0) return null;

        var sb = new StringBuilder(value.Length);
        var kept = 0;
        foreach (var (start, end) in spans)
        {
            sb.Append(value, kept, start - kept);
            kept = end;
        }
        return sb.Append(value, kept, value.Length - kept).ToString();
    }

    /// <summary>
    /// What one pass of <see cref="Mask"/> cuts for <paramref name="term"/>, in order; the ends are exclusive.
    /// For a caller whose text is a reading of other text and has to cut that.
    /// </summary>
    internal static List<(int Start, int End)> Spans(
        string value, string term, MatchRules rules)
    {
        var plain = rules.WithoutWordForms();
        var spans = SpansUnder(value, term, plain.KeepingSeparators());
        if (spans.Count == 0 && plain.Separators.IgnoreSeparators)
            spans = SpansUnder(value, term, plain.AsWholeWord());
        if (spans.Count == 0 && rules.Separators.WordForms && FormKeys(term, plain.Separators) is { } keys)
            for (var at = FormIndexOf(value, keys, 0, plain.Separators, out var length); at >= 0;
                 at = FormIndexOf(value, keys, at + length, plain.Separators, out length))
                spans.Add((at, at + length));
        return spans;
    }

    private static List<(int Start, int End)> SpansUnder(
        string value, string term, MatchRules rules)
    {
        var spans = new List<(int Start, int End)>();
        if (string.IsNullOrEmpty(term)) return spans;
        Func<int, (int Start, int End)>? next = from =>
            IndexOf(value, term, rules, from, out var length) is var at and >= 0
                ? (at, at + length - 1) : (-1, -1);
        var span = next(0);
        if (span.Start < 0 && (next = FoldedSpans(value, MatchingNormalization.Fold(value), term, rules)) != null)
            span = next(0);
        for (; span.Start >= 0; span = next!(span.End + 1))
            spans.Add((span.Start, span.End + 1));
        return spans;
    }

    /// <summary>
    /// The finder of the raw spans of <paramref name="value"/> whose fold is
    /// <paramref name="term"/>'s, from a raw index on; null when <paramref name="folded"/>
    /// does not hold the folded term at all, or when neither folds to anything new (the raw
    /// match already said no). Under whole-word a span must be bounded in the raw text, the
    /// rule <c>FindTextMatches</c> applies on the page.
    /// </summary>
    private static Func<int, (int Start, int End)>? FoldedSpans(
        string value, string folded, string term, MatchRules rules)
    {
        var foldedTerm = MatchingNormalization.Fold(term).Trim();
        var needle = KeyOf(foldedTerm, rules);
        if (needle.Length == 0 || (ReferenceEquals(folded, value) && ReferenceEquals(foldedTerm, term))
            || IndexOf(folded, needle, rules.InsideWords(), 0) < 0)
            return null;

        return from =>
        {
            for (var at = from; at < value.Length; at++)
            {
                var end = MatchEnd(value, at, needle, rules);
                if (end >= 0 && (!rules.WholeWord || IsBounded(value, at, end + 1)))
                    return (at, end);
            }
            return (-1, -1);
        };
    }

    // #2067: word forms (SeparatorMatching.WordForms). Every path below starts from the
    // rule with the option off, so a term matches exactly what it matched before, and adds
    // the whole words that are forms of a one-word term. A form is judged on its whole word
    // in the matching space with case folded (WordKey), so 'Geese', 'GEESE' and 'geese' are
    // all forms of 'goose', whatever the case rule says about the term itself.

    /// <summary>
    /// The <see cref="EnglishWordForms.Keys"/> of a one-word term, or null when the term is
    /// not one word (it holds a space, a hyphen or punctuation), which word forms leave to
    /// the rule without them.
    /// </summary>
    internal static HashSet<string>? FormKeys(string term, SeparatorMatching separators)
    {
        var word = WordKey(term, separators);
        if (word.Length == 0) return null;
        foreach (var c in word)
            if (!IsWordChar(c)) return null;
        return EnglishWordForms.Keys(word);
    }

    /// <summary>A word as forms compare it: in the matching space, case folded, trimmed.</summary>
    private static string WordKey(string word, SeparatorMatching separators) =>
        MatchSpace(word, new MatchRules(CaseSensitive: false, WholeWord: false, separators with { IgnoreSeparators = false, WordForms = false })).Trim();

    private static bool IsForm(string word, HashSet<string> termKeys, SeparatorMatching separators)
    {
        var key = WordKey(word, separators);
        if (key.Length == 0) return false;
        foreach (var candidate in EnglishWordForms.KeysOf(key))
            if (termKeys.Contains(candidate)) return true;
        return false;
    }

    /// <summary>
    /// The last index of the whole word of <paramref name="text"/> that starts at
    /// <paramref name="start"/>, when it is a form of the term whose <see cref="FormKeys"/>
    /// are <paramref name="termKeys"/>; -1 when <paramref name="start"/> does not start a
    /// word or the word is not a form. <paramref name="joinedWithNext"/> says whether the
    /// character at an index and the one after it can be one word: the page matcher's text
    /// has no separator at a line change (#1834), so a word never runs onto another line.
    /// </summary>
    internal static int FormEnd(
        string text, int start, HashSet<string> termKeys, SeparatorMatching separators,
        Func<int, bool>? joinedWithNext = null)
    {
        if (start < 0 || start >= text.Length || !IsWordChar(text[start])) return -1;
        if (start > 0 && IsWordChar(text[start - 1]) && (joinedWithNext?.Invoke(start - 1) ?? true)) return -1;
        var end = start;
        while (end + 1 < text.Length && IsWordChar(text[end + 1]) && (joinedWithNext?.Invoke(end) ?? true))
            end++;
        return IsForm(text.Substring(start, end - start + 1), termKeys, separators) ? end : -1;
    }

    /// <summary>The first whole word at or after <paramref name="startIndex"/> that is a form, or -1.</summary>
    private static int FormIndexOf(
        string value, HashSet<string> termKeys, int startIndex, SeparatorMatching separators, out int length)
    {
        length = 0;
        var at = Math.Max(startIndex, 0);
        // A word the start falls inside is not a whole word from there.
        while (at > 0 && at < value.Length && IsWordChar(value[at]) && IsWordChar(value[at - 1])) at++;
        while (at < value.Length)
        {
            if (!IsWordChar(value[at])) { at++; continue; }
            var end = FormEnd(value, at, termKeys, separators);
            if (end >= 0)
            {
                length = end - at + 1;
                return at;
            }
            while (at < value.Length && IsWordChar(value[at])) at++;
        }
        return -1;
    }

    /// <summary>
    /// <see cref="IndexOf(string, string, MatchRules, int, out int)"/> under
    /// word forms: the term as the rule without them finds it, or a form, whichever starts
    /// first (the longer when both start at one place).
    /// </summary>
    private static int IndexOfWithForms(string value, string term, MatchRules rules, int startIndex, out int length)
    {
        var plain = rules.WithoutWordForms();
        var literal = NextHit(ref s_literalHit, value, term, plain, startIndex,
            from => (IndexOf(value, term, plain, from, out var l), l), out var literalLength);
        if (FormKeys(term, plain.Separators) is not { } keys)
        {
            length = literalLength;
            return literal;
        }
        var form = NextHit(ref s_formHit, value, term, plain.InAnyCase().AsWholeWord(), startIndex,
            from => (FormIndexOf(value, keys, from, plain.Separators, out var l), l), out var formLength);
        if (form >= 0 && (literal < 0 || form < literal || (form == literal && formLength > literalLength)))
        {
            length = formLength;
            return form;
        }
        length = literalLength;
        return literal;
    }

    // A page search calls IndexOf once per hit. Under word forms two scans run, and each
    // would otherwise restart from every hit of the other and cost hits x text (#2087), so
    // the last next-hit of each is kept: it still answers a later start up to the hit.
    [ThreadStatic] private static HitMemo? s_literalHit;
    [ThreadStatic] private static HitMemo? s_formHit;

    private sealed record HitMemo(
        string Value, string Term, MatchRules Rules, int From, int At, int Length);

    private static int NextHit(
        ref HitMemo? memo, string value, string term, MatchRules rules, int startIndex, Func<int, (int At, int Length)> find, out int length)
    {
        if (memo is { } m && ReferenceEquals(m.Value, value) && m.Term == term && m.Rules == rules
            && m.From <= startIndex && (m.At < 0 || startIndex <= m.At))
        {
            length = m.Length;
            return m.At;
        }
        var (at, found) = find(startIndex);
        memo = new HitMemo(value, term, rules, startIndex, at, found);
        length = found;
        return at;
    }

    /// <summary>
    /// Does <paramref name="value"/> hold a form of one of <paramref name="terms"/>, raw or in
    /// the <see cref="MatchingNormalization"/> fold (a soft hyphen inside it)? A form only the
    /// fold sees is one no cut reaches, so <see cref="Mask"/> then drops the whole value.
    /// </summary>
    private static bool HoldsForm(string? value, IReadOnlyList<string> terms, SeparatorMatching separators)
    {
        if (string.IsNullOrEmpty(value)) return false;
        string? folded = null;
        foreach (var term in terms)
        {
            if (string.IsNullOrEmpty(term) || FormKeys(term, separators) is not { } keys) continue;
            if (FormIndexOf(value, keys, 0, separators, out _) >= 0) return true;
            folded ??= MatchingNormalization.Fold(value);
            if (!ReferenceEquals(folded, value) && FormIndexOf(folded, keys, 0, separators, out _) >= 0) return true;
        }
        return false;
    }

    /// <summary><see cref="Cut"/> under word forms: the term as the rule without them cuts it, then every form.</summary>
    private static string? CutWithForms(string value, string term, MatchRules plain)
    {
        var literal = Cut(value, term, plain);
        if (FormKeys(term, plain.Separators) is not { } keys) return literal;
        var rest = literal ?? value;
        var at = FormIndexOf(rest, keys, 0, plain.Separators, out var length);
        if (at < 0) return literal;

        var sb = new StringBuilder(rest.Length);
        var kept = 0;
        for (; at >= 0; at = FormIndexOf(rest, keys, kept, plain.Separators, out length))
        {
            sb.Append(rest, kept, at - kept);
            kept = at + length;
        }
        return sb.Append(rest, kept, rest.Length - kept).ToString();
    }

    /// <summary>
    /// A separator for <see cref="SeparatorMatching"/>: whitespace, a hyphen, the
    /// hyphen and non-breaking hyphen U+2010/U+2011, and the dashes the fold reads as
    /// a hyphen (en, em, minus), so a raw value and its fold agree. A soft hyphen is
    /// not one: it is invisible, the fold removes it, and <c>open&#173;source</c>
    /// reads as the closed compound.
    /// </summary>
    internal static bool IsSeparator(char c) =>
        c is '-' or '‐' or '‑' or '–' or '—' or '−' || char.IsWhiteSpace(c);

    /// <summary>
    /// True when <paramref name="separators"/> changes how <paramref name="term"/>
    /// matches: it is not exact and the term has a separator between two other
    /// characters. Otherwise every path keeps its literal comparison.
    /// </summary>
    internal static bool IsFlexible(string term, SeparatorMatching separators)
    {
        if (separators.IsExact) return false;
        var first = 0;
        while (first < term.Length && IsSeparator(term[first])) first++;
        var last = term.Length - 1;
        while (last > first && IsSeparator(term[last])) last--;
        for (var i = first + 1; i < last; i++)
            if (IsSeparator(term[i])) return true;
        return false;
    }

    /// <summary>
    /// The length of the text <paramref name="term"/> matches at <paramref name="at"/>
    /// of <paramref name="value"/>, or -1. Literal except at a separator run between two
    /// other characters of the term, which matches a run of separators (any mix, at
    /// least one) under <see cref="SeparatorMatching.HyphenAsSpace"/> or the same run
    /// otherwise, and also no separator at all under
    /// <see cref="SeparatorMatching.AllowNoSeparator"/>. A separator run in the text is
    /// taken whole, so a whole-word test after the match sees its real neighbour.
    /// </summary>
    internal static int FlexibleMatchLength(
        string value, int at, string term, StringComparison comparison, SeparatorMatching separators)
    {
        var lastLiteral = term.Length - 1;
        while (lastLiteral >= 0 && IsSeparator(term[lastLiteral])) lastLiteral--;

        var v = at;
        var n = 0;
        while (n < term.Length)
        {
            var interior = n > 0 && n < lastLiteral && IsSeparator(term[n]) && !IsSeparator(term[n - 1]);
            if (!interior)
            {
                // The literal stretch up to the next interior separator run (or the end).
                var stop = n + 1;
                while (stop < term.Length && !(stop < lastLiteral && IsSeparator(term[stop]) && !IsSeparator(term[stop - 1])))
                    stop++;
                var length = stop - n;
                if (v + length > value.Length || !value.AsSpan(v, length).Equals(term.AsSpan(n, length), comparison))
                    return -1;
                v += length;
                n = stop;
                continue;
            }

            var runEnd = n;
            while (runEnd < term.Length && IsSeparator(term[runEnd])) runEnd++;
            var textRunEnd = v;
            while (textRunEnd < value.Length && IsSeparator(value[textRunEnd])) textRunEnd++;

            if (separators.HyphenAsSpace && textRunEnd > v)
                v = textRunEnd;
            else if (!separators.HyphenAsSpace && textRunEnd - v == runEnd - n
                     && value.AsSpan(v, runEnd - n).Equals(term.AsSpan(n, runEnd - n), StringComparison.Ordinal))
                v = textRunEnd;
            else if (!(separators.AllowNoSeparator && textRunEnd == v))
                return -1;
            n = runEnd;
        }
        return v - at;
    }

    private static int FlexibleIndexOf(
        string value, string term, StringComparison comparison, MatchRules rules, int startIndex, out int length)
    {
        // Every match starts with the term's first character; a cheap prefilter.
        var head = term.AsSpan(0, 1);
        for (var at = Math.Max(startIndex, 0); at < value.Length; at++)
        {
            var found = value.AsSpan(at).IndexOf(head, comparison);
            if (found < 0) break;
            at += found;
            var matched = FlexibleMatchLength(value, at, term, comparison, rules.Separators);
            if (matched < 0) continue;
            var end = at + matched;
            if (!rules.WholeWord || IsBounded(value, at, end))
            {
                length = matched;
                return at;
            }
        }
        length = term.Length;
        return -1;
    }
}
