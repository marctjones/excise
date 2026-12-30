using System.Text.RegularExpressions;

namespace Excise.Content.Text;

/// <summary>
/// Hyphens of the words themselves that stand at a line end (#2790). Search and redaction leave them
/// out and find the word either way, so only the copy puts them back.
/// </summary>
internal static partial class CopiedFormatting
{
    /// <summary>
    /// Tells a word's own hyphen from the typesetter's where <see cref="LineEndHyphens"/>, which knows one
    /// page and is right for most line ends, takes it for the typesetter's.
    /// </summary>
    private sealed partial class Hyphens(IReadOnlyList<CopiedPart> parts)
    {
        // "twenty-four", which contracts write out.
        [GeneratedRegex("^(twen|thir|for|fif|six|seven|eigh|nine)ty$", RegexOptions.IgnoreCase)]
        private static partial Regex Tens();

        [GeneratedRegex("^(one|two|three|four|five|six|seven|eight|nine|first|second|third|fourth|fifth|sixth|seventh|eighth|ninth)$", RegexOptions.IgnoreCase)]
        private static partial Regex Units();

        [GeneratedRegex(@"\bnon-\p{Ll}", RegexOptions.IgnoreCase)]
        private static partial Regex HyphenatedNon();

        [GeneratedRegex(@"\bnon(?!etheless)\p{Ll}{4,}", RegexOptions.IgnoreCase)]
        private static partial Regex SolidNon();

        [GeneratedRegex(@"\p{L}+-\n\p{Ll}+")]
        private static partial Regex BrokenWord();

        [GeneratedRegex(@"\p{L}+(?:-\p{L}+)*")]
        private static partial Regex Word();

        // Second halves that no English word of one piece has after a word of four letters or more. Found by
        // checking the broken words of federal regulations, US laws and EU acts against a dictionary.
        private static readonly HashSet<string> CompoundEnds =
        [
            "approved", "associated", "based", "certificated", "colored", "coloured", "compliant", "consuming", "controlled",
            "dependent", "driven", "effective", "equipped", "friendly", "generated", "impacting", "increasing",
            "independent", "oriented", "owned", "powered", "preventable", "provided", "related", "specific",
        ];

        // First halves that do make one word with those: "multicolored", "interrelated", "hypercritical".
        private static readonly HashSet<string> Prefixes =
        [
            "anti", "auto", "counter", "hyper", "infra", "inter", "intra", "macro", "micro", "mono", "multi", "over", "photo",
            "poly", "pseudo", "radio", "semi", "stereo", "super", "tele", "trans", "ultra", "under",
        ];

        private readonly Lazy<string> _text = new(() => string.Join('\n', parts.Select(part =>
            LatinLigatures.Fold(TextSelectionEngine.JoinLineFaithful(parts.Count == 1 ? part.Page.Letters : part.Letters)))));

        private Dictionary<string, int>? _words;

        /// <summary>How often the copied pages write a word inside a line.</summary>
        private int Count(string word)
        {
            if (_words == null)
            {
                _words = new(StringComparer.OrdinalIgnoreCase);
                foreach (Match match in Word().Matches(BrokenWord().Replace(_text.Value, " ")))
                    _words[match.Value] = _words.GetValueOrDefault(match.Value) + 1;
            }
            return _words.GetValueOrDefault(word);
        }

        /// <summary>
        /// Whether the hyphen at <paramref name="hyphen"/> in <paramref name="text"/>, before a line end, is
        /// the word's own.
        /// </summary>
        public bool BelongsToWord(string text, int hyphen)
        {
            var (start, end) = (hyphen, hyphen + 2);
            while (start > 0 && (char.IsLetter(text[start - 1]) || (text[start - 1] == '-' && start < hyphen && start > 1))) start--;
            while (end < text.Length && char.IsLetter(text[end])) end++;
            var (before, after) = (text[start..hyphen], text[(hyphen + 2)..end]);
            // Capitals go on in capitals: "TWENTY-/FOUR".
            if (before.Length == 0 || after.Length == 0 || (char.IsUpper(after[0]) && !char.IsUpper(before[^1]))) return false;

            var first = before[(before.LastIndexOf('-') + 1)..];
            if (Tens().IsMatch(first) && Units().IsMatch(after)) return true;
            // The pages write the word whole somewhere: the more usual spelling counts.
            var (apart, solid) = (Count(before + "-" + after), Count(before + after));
            if (apart != solid) return apart > solid;
            if (solid > 0) return false;
            // "case-/by-case", "out-/of-pocket"
            if (after.Length <= 3 && end + 1 < text.Length && text[end] == '-' && char.IsLetter(text[end + 1])) return true;
            // "EU-/wide", "FDA-/approved"
            if (first.Length > 1 && char.IsUpper(first[^1]) && char.IsUpper(first[^2]) && char.IsLower(after[0])) return true;
            if (first.Length >= 4 && CompoundEnds.Contains(after.ToLowerInvariant()) && !Prefixes.Contains(first.ToLowerInvariant())) return true;
            return first.Equals("non", StringComparison.OrdinalIgnoreCase) && WritesNonApart();
        }

        /// <summary>"non-exclusive" and "nonexclusive" are both in use: do the pages write such words with a hyphen, or break no other word?</summary>
        private bool WritesNonApart()
        {
            var text = _text.Value;
            if (HyphenatedNon().IsMatch(text)) return true;
            return !SolidNon().IsMatch(text) && !BrokenWord().Matches(text).Any(m =>
                !m.Value.StartsWith("non-", StringComparison.OrdinalIgnoreCase) && !LineEndHyphens.Join(m.Value, () => text).Contains('-', StringComparison.Ordinal));
        }
    }
}
