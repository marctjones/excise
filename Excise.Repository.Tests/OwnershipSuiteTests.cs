using AwesomeAssertions;

namespace Excise.Repository.Tests;

/// <summary>
/// Repository scan for god files, god types, god functions, many partials, and mixed ownership.
/// Current known offenders are listed. They do not fail the suite until a later change
/// takes them off <see cref="KnownOffenders.Keys"/>. A long one-job file is reported, not
/// treated as an automatic split.
/// </summary>
public class OwnershipSuiteTests
{
    private readonly ITestOutputHelper _output;

    public OwnershipSuiteTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void Thresholds_are_recorded()
    {
        OwnershipThresholds.FileLines.Should().Be(800);
        OwnershipThresholds.TypeLines.Should().Be(800);
        OwnershipThresholds.FunctionLines.Should().Be(120);
        OwnershipThresholds.PartialFiles.Should().Be(5);
        OwnershipThresholds.MixedFeatureAreas.Should().Be(4);
    }

    [Fact]
    public void Current_offenders_are_listed_and_only_new_ones_fail()
    {
        var root = OwnershipScanner.FindCheckoutRoot();
        var findings = OwnershipScanner.Scan(OwnershipScanner.ReadShippingSources(root));
        findings.Should().NotBeEmpty("the shipping tree still has types over the recorded thresholds");

        _output.WriteLine($"thresholds: file {OwnershipThresholds.FileLines}, type {OwnershipThresholds.TypeLines}, function {OwnershipThresholds.FunctionLines}, partials {OwnershipThresholds.PartialFiles}, mixed areas {OwnershipThresholds.MixedFeatureAreas}");
        _output.WriteLine($"findings: {findings.Count}");
        foreach (var finding in findings)
        {
            var known = KnownOffenders.Keys.Contains(finding.Key) ? "known" : "NEW";
            var oneJob = KnownOffenders.OneJob.Any(name => finding.Subject.Contains(name, StringComparison.Ordinal)
                || finding.Detail.Contains(name, StringComparison.Ordinal));
            var tag = oneJob ? "one-job-report" : "report";
            _output.WriteLine($"{known}\t{tag}\t{finding.Line}");
        }

        foreach (var (issue, needle) in KnownOffenders.Tracked)
        {
            findings.Should().Contain(
                f => f.Subject.Contains(needle, StringComparison.Ordinal) || f.Detail.Contains(needle, StringComparison.Ordinal),
                $"{issue} names {needle}, which the suite must list while it still crosses a threshold");
        }

        foreach (var name in KnownOffenders.OneJob)
        {
            var hits = findings.Where(f =>
                f.Subject.Contains(name, StringComparison.Ordinal) || f.Detail.Contains(name, StringComparison.Ordinal)).ToList();
            hits.Should().NotBeEmpty($"{name} is recorded as long and still one job, so the suite reports it");
            _output.WriteLine($"one-job {name}: {hits.Count} finding(s); reported, not an automatic split");
        }

        if (KnownOffenders.Keys.Count == 0)
        {
            foreach (var finding in findings)
                _output.WriteLine("KEY " + finding.Key);
            Assert.Fail("KnownOffenders.Keys is empty; record the current keys, then rerun.");
        }

        var unknown = findings.Where(f => !KnownOffenders.Keys.Contains(f.Key)).Select(f => f.Line).ToList();
        unknown.Should().BeEmpty("new files, types, functions, partial spreads or mixed-ownership types over the recorded thresholds");
    }
}
