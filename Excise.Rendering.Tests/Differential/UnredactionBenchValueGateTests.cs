using System;
using System.IO;
using System.Linq;
using System.Reflection;
using AwesomeAssertions;
using Excise.TestSupport.Redaction.Recovery;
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

    [Fact]
    public void TheSurveyAndTheMatrix_FindAPlantedAnswer_AndShowNoneOfIt()
    {
        const string planted = "QUAGMIREZEPPELIN";
        var bytes = RecoveryFixtureBuilder.TextUnderBox(planted);
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, bytes);
            var rows = RealWorldLeakSurvey.Survey(new("planted", "B", "vetted"), path);
            rows.Should().Contain(row => row.Leaks);

            var result = UnredactionMatrixRun.ScoreExcise(bytes, "planted", includeDeferred: false);
            result.Detected.Should().BeTrue();

            var shown = RealWorldLeakSurvey.Render(rows, []) + string.Join('\n', rows)
                + string.Join('\n', rows.SelectMany(row => row.Channels)) + result;
            shown.Contains(planted, StringComparison.OrdinalIgnoreCase).Should().BeFalse();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void AFailingSurvey_NamesTheDocumentAndTheKindOfFailureOnly()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.pdf");
        var survey = () => RealWorldLeakSurvey.Survey(new("planted", "B", "vetted"), missing);

        var failure = survey.Should().Throw<InvalidOperationException>().Which;
        failure.Message.Should().Be("planted: the scan failed with FileNotFoundException");
        failure.InnerException.Should().BeNull();
    }
}
