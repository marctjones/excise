using AwesomeAssertions;
using Excise.App.Models;
using Excise.App.Services;
using Excise.Core.Redaction;
using Excise.Core.Text;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>#2871: a term marked from a search is redacted by the rules the search used.</summary>
public sealed class SearchTermRulesTests
{
    [Fact]
    public void EveryRuleOfTheSearchIsARuleOfTheRedaction()
    {
        foreach (var bits in Enumerable.Range(0, 64))
        {
            bool On(int bit) => (bits & (1 << bit)) != 0;
            var rules = new MatchRules(On(0), On(1), new SeparatorMatching(On(2), On(3), On(4), WordForms: On(5)));

            var term = SearchTerm.From(new DocumentSearchQuery("goose", UseRegex: false, rules));

            term!.Options(RedactionOptions.Default).Rules.Should().Be(rules);
        }
    }
}
