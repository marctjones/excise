using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Text;
using Excise.Core.Redaction;
using Xunit;

namespace Excise.Core.Tests.Text;

/// <summary>
/// #2067: the word-forms rule in the one shared matcher (<see cref="TermMatch"/>) that Find,
/// the carrier scrub and the page matcher all read. Off, nothing changes; on, the term still
/// matches as before and a one-word term also matches its forms as whole words.
/// </summary>
public class WordFormsMatchTests
{
    private static readonly SeparatorMatching Off = SeparatorMatching.Default;
    private static readonly SeparatorMatching On = SeparatorMatching.Default with { WordForms = true };

    private static List<string> Hits(string text, string term, SeparatorMatching rule,
        bool caseSensitive = false, bool wholeWord = false)
    {
        var hits = new List<string>();
        var at = 0;
        while ((at = TermMatch.IndexOf(text, term, new MatchRules(caseSensitive, wholeWord, rule), at, out var length)) >= 0)
        {
            hits.Add(text.Substring(at, length));
            at += System.Math.Max(1, length);
        }
        return hits;
    }

    private const string Pond = "Geese and a goose's egg; GOOSE, gooseberry, ganders, went, gone, Wentworth.";

    [Fact]
    public void Off_IsTheRuleWithoutTheOption()
    {
        Off.WordForms.Should().BeFalse("off by default");
        default(SeparatorMatching).WordForms.Should().BeFalse();
        Hits(Pond, "goose", Off).Should().Equal("goose", "GOOSE", "goose");
        Hits(Pond, "go", Off).Should().HaveCount(4, "go inside goose's, GOOSE, gooseberry and gone");
    }

    [Fact]
    public void On_AddsTheFormsAsWholeWords()
    {
        Hits(Pond, "goose", On).Should().Equal("Geese", "goose", "GOOSE", "goose");
        Hits(Pond, "geese", On).Should().Equal("Geese", "goose", "GOOSE");
    }

    [Fact]
    public void On_TheIrregularTableIsExact_AFormNeverMatchesInsideAWord()
    {
        Hits(Pond, "go", On, wholeWord: true).Should().Equal("went", "gone");
        Hits(Pond, "went", On, wholeWord: true).Should().Equal("went", "gone");
    }

    [Theory]
    [InlineData("goose", false, false)]
    [InlineData("goose", true, false)]
    [InlineData("goose", false, true)]
    [InlineData("Goose", true, true)]
    [InlineData("go", false, false)]
    [InlineData("burn", false, false)]
    [InlineData("open source", false, false)]
    public void On_FindsEverythingOffFinds(string term, bool caseSensitive, bool wholeWord)
    {
        const string text = "Goose geese goose-down burned burnt burning; open-source open source go went.";
        var off = Hits(text, term, Off, caseSensitive, wholeWord);
        var on = Hits(text, term, On, caseSensitive, wholeWord);
        on.Count.Should().BeGreaterThanOrEqualTo(off.Count);
        foreach (var hit in off)
            on.Should().Contain(h => h.Contains(hit, System.StringComparison.Ordinal),
                $"'{hit}' is a hit without the option, so it is one with it");
    }

    [Fact]
    public void On_FormsMatchInAnyCase_TheTermKeepsItsCaseRule()
    {
        // Decided for #2067: a form is a word, matched whatever its case.
        Hits("goose Goose GEESE", "Goose", On, caseSensitive: true).Should().Equal("goose", "Goose", "GEESE");
        Hits("goose Goose GEESE", "Goose", Off, caseSensitive: true).Should().Equal("Goose");
    }

    [Fact]
    public void On_AMultiWordTerm_MatchesAsWithoutTheOption()
    {
        const string text = "wild geese and wild goose";
        Hits(text, "wild goose", On).Should().Equal(Hits(text, "wild goose", Off)).And.Equal("wild goose");
        TermMatch.FormKeys("wild goose", On).Should().BeNull();
        TermMatch.FormKeys("goose's", On).Should().BeNull("punctuation makes it more than a word");
    }

    [Fact]
    public void Holds_AndMask_TakeTheForms()
    {
        string[] terms = ["goose"];
        TermMatch.Holds("A gaggle of Geese.", terms, new MatchRules(CaseSensitive: false, WholeWord: false, Off)).Should().BeFalse();
        TermMatch.Holds("A gaggle of Geese.", terms, new MatchRules(CaseSensitive: false, WholeWord: false, On)).Should().BeTrue();
        TermMatch.Mask("Geese, goose's eggs and GOOSE", terms, new MatchRules(CaseSensitive: false, WholeWord: false, On))
            .Should().Be(", 's eggs and ");
        TermMatch.Mask("Geese, goose's eggs and GOOSE", terms, new MatchRules(CaseSensitive: false, WholeWord: false, Off))
            .Should().Be("Geese, 's eggs and ");
        // The term-gone checks read the rule with separators ignored; the forms stay on.
        TermMatch.Holds("Geese", terms, new MatchRules(CaseSensitive: false, WholeWord: false, On with { IgnoreSeparators = true })).Should().BeTrue();
    }

    [Fact]
    public void Holds_SeesAFormOnlyTheFoldReads_AndMaskThenDropsTheValue()
    {
        // A soft hyphen inside the form: no raw cut reaches it, so the whole value goes.
        const string value = "Gee\u00ADse fly";
        TermMatch.Holds(value, ["goose"], new MatchRules(CaseSensitive: false, WholeWord: false, On)).Should().BeTrue();
        TermMatch.Mask(value, ["goose"], new MatchRules(CaseSensitive: false, WholeWord: false, On)).Should().BeEmpty();
    }

    [Fact]
    public void ThePageMatcher_TakesTheForms_AndEndsAWordAtALineChange()
    {
        // 'wild' ends one line and 'geese' starts the next: the matcher's text has no
        // separator between them (#1834), but a form never runs onto another line.
        var letters = new List<Letter>();
        AddLine(letters, "wild", 700);
        AddLine(letters, "geese fly", 670);
        AddLine(letters, "a goose's egg", 640);

        Matched(letters, "goose", Off).Should().Equal("goose");
        Matched(letters, "goose", On).Should().Equal("geese", "goose");
        Matched(letters, "geese", On).Should().Equal("geese", "goose");
    }

    private static List<string> Matched(List<Letter> letters, string term, SeparatorMatching rule) =>
        PageTermSearch.FindTextMatches(letters, term, new MatchRules(CaseSensitive: false, WholeWord: false, rule))
            .Select(m => string.Concat(m.Select(l => l.Value))).ToList();

    private static void AddLine(List<Letter> letters, string text, double y)
    {
        var x = 60.0;
        foreach (var c in text)
        {
            var v = c.ToString();
            letters.Add(new Letter(v, new PdfRectangle(x, y, x + 6, y + 12), 12, "F1", x, y, 6, c));
            x += 6;
        }
    }
}
