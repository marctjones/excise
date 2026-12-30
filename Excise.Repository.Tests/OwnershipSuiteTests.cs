using AwesomeAssertions;
using Excise.TestSupport;

namespace Excise.Repository.Tests;

/// <summary>
/// Repository scan for god files, god types, god functions, many partials, and mixed ownership.
/// It advises: what is new or has grown since <see cref="KnownOffenders.Measures"/> was recorded is
/// written to the test output, and no finding fails the suite.
/// </summary>
public class OwnershipSuiteTests
{
    private readonly ITestOutputHelper _output;

    public OwnershipSuiteTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void Findings_that_got_worse_are_listed_and_do_not_fail()
    {
        var root = TestRepoLayout.LocalCheckoutRoot!;
        var findings = OwnershipScanner.Scan(OwnershipScanner.ReadShippingSources(root));
        findings.Should().NotBeEmpty("the scan must have read the shipping code");

        var worse = OwnershipAdvice.Worse(findings, KnownOffenders.Measures);
        _output.WriteLine($"{findings.Count} findings, {worse.Count} new or larger than recorded");
        foreach (var line in worse)
            _output.WriteLine(line);
    }

    [Fact]
    public void Only_a_new_or_larger_finding_is_advised()
    {
        var known = new Dictionary<string, int> { ["file:A.cs"] = 900, ["file:B.cs"] = 900, ["file:C.cs"] = 900 };

        var worse = OwnershipAdvice.Worse([Long("A.cs", 900), Long("B.cs", 950), Long("C.cs", 850), Long("D.cs", 801)], known);

        worse.Should().HaveCount(2);
        worse[0].Should().StartWith("was 900\t").And.Contain("B.cs");
        worse[1].Should().StartWith("new\t").And.Contain("D.cs");
    }

    [Fact]
    public void A_function_that_only_moved_keeps_its_key()
    {
        var body = string.Join('\n', Enumerable.Repeat("        n++;", OwnershipThresholds.FunctionLines));
        var text = $"class Holder\n{{\n    void Work()\n    {{\n{body}\n    }}\n}}\n";

        var before = OwnershipScanner.Scan([("Holder.cs", text)]);
        var after = OwnershipScanner.Scan([("Moved.cs", "// a line\n// another\n" + text)]);

        after.Select(f => f.Key).Should().Equal(before.Select(f => f.Key));
    }

    private static OwnershipFinding Long(string path, int lines) =>
        new(FindingKind.FileLines, $"file:{path}", path, lines, OwnershipThresholds.FileLines, "");
}
