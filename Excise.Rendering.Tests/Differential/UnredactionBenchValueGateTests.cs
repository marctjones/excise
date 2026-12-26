using System.Linq;
using System.Reflection;
using AwesomeAssertions;
using Xunit;

namespace Excise.Rendering.Tests.Differential;

/// <summary>#1602: a bench row records the verdict, never the recovered value.</summary>
[Trait("Kind", "Unit")]
public class UnredactionBenchValueGateTests
{
    [Fact]
    public void AScorecardRow_HasNoFieldThatCanHoldRecoveredText()
    {
        var names = typeof(UnredactionScorecard.Row).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(property => property.Name)
            .ToArray();
        names.Should().Equal("Channel", "Stratum", "Tool", "Recovered", "ResidualBits", "Polarity");
        typeof(UnredactionScorecard.Row).GetProperties()
            .Where(property => property.PropertyType == typeof(string))
            .Select(property => property.Name)
            .Should().Equal("Channel", "Stratum", "Tool");
    }
}
