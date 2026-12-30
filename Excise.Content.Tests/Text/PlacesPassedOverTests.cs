using System;
using System.Linq;
using AwesomeAssertions;
using Excise.Content.Text;
using Xunit;

namespace Excise.Content.Tests.Text;

/// <summary>
/// A search passes over the places where a term can't start without folding the text there. What it passes over has to
/// be what folding the whole text finds nothing at, or redaction would leave a word.
/// </summary>
public class PlacesPassedOverTests
{
    private static readonly MatchRules[] Rules =
    [
        MatchRules.Default,
        MatchRules.Literal,
        MatchRules.Default with { CaseSensitive = true },
        MatchRules.Default with { Separators = SeparatorMatching.Exact },
        MatchRules.Default with { Separators = SeparatorMatching.Default with { IgnoreSeparators = true } },
    ];

    [Fact]
    public void ATermIsFoundAfterAndBeforeEveryCharacter()
    {
        foreach (var rules in Rules)
            foreach (var term in new[] { "ab", "a-b", "a b", "'ab", "é" })
                for (var c = '\0'; c < '\uFFFF'; c++)
                {
                    if (char.IsSurrogate(c) || MatchingNormalization.IsCombiningMark(c)) continue;
                    var text = $"xa{c}{term}{c}x";
                    if (!TermMatch.MatchSpace(text, rules).Contains(TermMatch.Needle(term, rules), StringComparison.Ordinal)) continue;

                    var needle = TermMatch.Needle(term, rules);
                    var found = Enumerable.Range(0, text.Length).Where(i => TermMatch.MatchEnd(text, i, needle, rules) >= 0).ToList();
                    found.Should().NotBeEmpty("U+{0:X4} stands before and after '{1}'", (int)c, term);
                    TermMatch.NextStart(text, 0, needle, rules).Should().BeLessThanOrEqualTo(found[0], "U+{0:X4}, '{1}'", (int)c, term);
                }
    }

    [Fact]
    public void WhatIsPassedOverHoldsNoStart()
    {
        const string characters = "abAB x-'’“”–—…\u00A0\u00AD\u0301éßﬁſK1.";
        var random = new Random(3);
        for (var round = 0; round < 20_000; round++)
        {
            var text = string.Concat(Enumerable.Range(0, 12).Select(_ => characters[random.Next(characters.Length)]));
            var from = random.Next(text.Length - 3);
            var rules = Rules[round % Rules.Length];
            var needle = TermMatch.Needle(text.Substring(from, 1 + random.Next(3)), rules);
            if (needle.Length == 0) continue;

            var next = TermMatch.NextStart(text, 0, needle, rules);
            Enumerable.Range(0, next).Where(i => TermMatch.MatchEnd(text, i, needle, rules) >= 0)
                .Should().BeEmpty("'{0}' is looked for in '{1}'", needle, text);
        }
    }
}
