using AwesomeAssertions;
using Excise.Metrics;

namespace Excise.Repository.Tests;

/// <summary>
/// Lists function, type, and module metrics. Current findings are reported.
/// They do not fail the suite.
/// </summary>
public class MetricsSuiteTests
{
    private readonly ITestOutputHelper _output;

    public MetricsSuiteTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void Current_metrics_are_listed_and_do_not_fail()
    {
        var root = MetricsScanner.FindCheckoutRoot();
        var snapshot = MetricsScanner.ScanShipping(root);
        snapshot.Functions.Should().NotBeEmpty();
        snapshot.Types.Should().NotBeEmpty();
        snapshot.Modules.Should().NotBeEmpty();

        _output.WriteLine(MetricsReport.Header);
        foreach (var line in MetricsReport.ListingLines(snapshot))
            _output.WriteLine(line);
    }
}
