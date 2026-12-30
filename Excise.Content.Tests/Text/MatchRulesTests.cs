using AwesomeAssertions;
using Excise.Content.Text;
using Excise.Content.Text.Search;
using Excise.Redaction;
using Xunit;

namespace Excise.Content.Tests.Text;

/// <summary>#2871: the rules of a term as one value, from the request to the match.</summary>
public sealed class MatchRulesTests
{
    /// <summary>Each option of a redaction, and the rule it has to reach. A new rule adds a row.</summary>
    public static TheoryData<string> Options => [.. Rows.Keys];

    private static readonly Dictionary<string, (RedactionOptions Asked, MatchRules Rules)> Rows = new()
    {
        ["nothing"] = (new(), MatchRules.Default),
        ["match case"] = (new() { CaseSensitive = true }, MatchRules.Default with { CaseSensitive = true }),
        ["whole words"] = (new() { WholeWord = true }, MatchRules.Default with { WholeWord = true }),
        ["exact hyphens"] = (new() { MatchHyphenAsSpace = false }, With(s => s with { HyphenAsSpace = false })),
        ["closed compounds"] = (new() { MatchClosedCompounds = true }, With(s => s with { AllowNoSeparator = true })),
        ["exact accents"] = (new() { IgnoreAccents = false }, With(s => s with { IgnoreAccents = false })),
        ["word forms"] = (new() { MatchWordForms = true }, With(s => s with { WordForms = true })),
    };

    private static MatchRules With(Func<SeparatorMatching, SeparatorMatching> change) =>
        MatchRules.Default with { Separators = change(SeparatorMatching.Default) };

    [Theory]
    [MemberData(nameof(Options))]
    public void EachRedactionOptionReachesTheRules(string option) =>
        Rows[option].Asked.Rules.Should().Be(Rows[option].Rules);

    /// <summary>A record prints its properties: one that returned its own type overflowed the stack and ended the process.</summary>
    [Fact]
    public void TheRulesCanBePrinted() =>
        new TermQuery("geese", MatchRules.Default.IgnoringSeparators()).ToString()
            .Should().Contain("geese").And.Contain("IgnoreSeparators = True");

    [Fact]
    public void ALooserRuleLeavesTheOthersAsTheyWere()
    {
        var all = new MatchRules(CaseSensitive: true, WholeWord: true, new SeparatorMatching(true, true, true, true, true));

        all.InAnyCase().Should().Be(all with { CaseSensitive = false });
        all.InsideWords().Should().Be(all with { WholeWord = false });
        all.WithoutWordForms().Should().Be(all with { Separators = all.Separators with { WordForms = false } });
        all.KeepingSeparators().IgnoringSeparators().Should().Be(all);
        all.InsideWords().AsWholeWord().Should().Be(all);
    }
}
