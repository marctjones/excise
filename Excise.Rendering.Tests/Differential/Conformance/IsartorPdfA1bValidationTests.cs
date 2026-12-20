using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using AwesomeAssertions;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Excise.TestSupport;
using Xunit;

namespace Excise.Rendering.Tests.Differential.Conformance;

/// <summary>
/// The Isartor test suite used for what it is for: every file in
/// <c>PDFA-1b/</c> deliberately breaks ONE PDF/A-1b rule, and the file name says
/// which (<c>isartor-6-2-3-3-t03-fail-b.pdf</c> breaks clause 6.2.3.3). A PDF/A-1b
/// validator must therefore reject every one of them and should name that clause.
/// These files are not rendering fixtures and are not in the rendering contracts.
/// </summary>
/// <remarks>
/// <para><b>Oracle.</b> veraPDF, the PDF Association's reference validator, run
/// once over the whole directory (about 12 s) and read from its XML report. The
/// verdict is never excise's own.</para>
///
/// <para><b>Measured 2026-12-13, veraPDF 1.30.2, <c>--flavour 1b</c>:</b> it reports
/// 204 files, and all 204 are non-compliant. For 187 the clause in the file name is
/// among the failed rules. For the 17 in <see cref="ClauseReportedAsDifferent"/> veraPDF
/// attributes the failure to a neighbouring clause (its rule set and Isartor's
/// numbering are not one-to-one); each is pinned to the exact clause set it reports
/// today, so a change in either direction fails.</para>
/// </remarks>
[Trait("Kind", "Oracle")]
public sealed class IsartorPdfA1bValidationTests
{
    private const string SentinelNoCorpus = "<no-isartor-corpus>";
    private const int FixtureCount = 204;

    /// <summary>
    /// File name to the clauses veraPDF reports instead of the one named in the file.
    /// </summary>
    private static readonly Dictionary<string, string[]> ClauseReportedAsDifferent = new(StringComparer.Ordinal)
    {
        ["isartor-6-2-2-t01-fail-a.pdf"] = ["6.2.3.3"],
        ["isartor-6-2-3-4-t01-fail-a.pdf"] = ["6.2.3.3"],
        ["isartor-6-2-3-4-t01-fail-b.pdf"] = ["6.2.3.3"],
        ["isartor-6-2-4-t04-fail-a.pdf"] = ["6.2.9"],
        ["isartor-6-2-5-t01-fail-a.pdf"] = ["6.2.4"],
        ["isartor-6-2-7-t02-fail-a.pdf"] = ["6.2.5"],
        ["isartor-6-3-2-t01-fail-a.pdf"] = ["6.3.4"],
        ["isartor-6-3-2-t01-fail-b.pdf"] = ["6.3.4"],
        ["isartor-6-3-2-t01-fail-c.pdf"] = ["6.3.4", "6.3.5"],
        ["isartor-6-7-2-t02-fail-a.pdf"] = ["6.7.11", "6.7.3", "6.7.9"],
        ["isartor-6-7-2-t02-fail-b.pdf"] = ["6.7.9"],
        ["isartor-6-7-2-t02-fail-c.pdf"] = ["6.7.3", "6.7.9"],
        ["isartor-6-7-8-t01-fail-a.pdf"] = ["6.7.9"],
        ["isartor-6-7-8-t02-fail-d.pdf"] = ["6.7.9"],
        ["isartor-6-7-8-t02-fail-k.pdf"] = ["6.7.9"],
        ["isartor-6-9-t02-fail-a.pdf"] = ["6.5.3", "6.6.1"],
        ["isartor-6-9-t02-fail-b.pdf"] = ["6.5.3", "6.6.2"],
    };

    private sealed record Verdict(bool Compliant, string[] FailedClauses);

    private static string? FixtureDirectory() =>
        TestRepoLayout.FindDirectory("test-pdfs", "isartor", "Isartor testsuite", "PDFA-1b");

    private static readonly Lazy<IReadOnlyDictionary<string, Verdict>> Verdicts = new(RunVeraPdfOverDirectory);

    private static IReadOnlyDictionary<string, Verdict> RunVeraPdfOverDirectory()
    {
        var dir = FixtureDirectory()!;
        var run = ReferenceProcess.Run("verapdf", ["--flavour", "1b", "--format", "xml", "--recurse", dir], 300_000);
        run.Started.Should().BeTrue("veraPDF must start");
        run.TimedOut.Should().BeFalse("veraPDF over the 204 Isartor files takes about 12 s");

        // The JVM can print reflection warnings before the XML; start at the report.
        var start = run.Stdout.IndexOf("<?xml", StringComparison.Ordinal);
        start.Should().BeGreaterThanOrEqualTo(0, "veraPDF must print an XML report. stderr: " + run.Stderr.Trim());
        var doc = XDocument.Parse(run.Stdout[start..]);

        var verdicts = new Dictionary<string, Verdict>(StringComparer.Ordinal);
        foreach (var job in doc.Descendants("job"))
        {
            var name = job.Element("item")?.Element("name")?.Value;
            var report = job.Element("validationReport");
            if (name == null || report == null) continue;
            var failed = report.Descendants("rule")
                .Where(r => (string?)r.Attribute("status") == "failed")
                .Select(r => (string)r.Attribute("clause")!)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(c => c, StringComparer.Ordinal)
                .ToArray();
            verdicts[Path.GetFileName(name)] = new Verdict((string?)report.Attribute("isCompliant") == "true", failed);
        }

        return verdicts;
    }

    /// <summary>The clause an Isartor file name says it violates: <c>isartor-6-2-3-3-t03-fail-b</c> is 6.2.3.3.</summary>
    internal static string NamedClause(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var testMarker = stem.IndexOf("-t", StringComparison.Ordinal);
        return string.Join('.', stem["isartor-".Length..testMarker].Split('-'));
    }

    public static IEnumerable<object[]> Fixtures()
    {
        var dir = FixtureDirectory();
        if (dir == null)
        {
            yield return [SentinelNoCorpus];
            yield break;
        }

        foreach (var path in Directory.EnumerateFiles(dir, "*.pdf", SearchOption.AllDirectories)
                     .OrderBy(p => p, StringComparer.Ordinal))
            yield return [Path.GetRelativePath(dir, path)];
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void EveryIsartorFile_IsRejectedByVeraPdf_AndNamesTheClauseItBreaks(string relativePath)
    {
        Assert.SkipWhen(relativePath == SentinelNoCorpus, TestRepoLayout.AbsenceReason(
            "the Isartor PDF/A-1b suite", "test-pdfs/isartor/Isartor testsuite/PDFA-1b"));
        OracleTools.Require(VeraPdfReferenceValidator.IsAvailable, "veraPDF is the oracle for the Isartor suite");

        var file = Path.GetFileName(relativePath);
        Verdicts.Value.Should().ContainKey(file, "veraPDF must report on every Isartor file");
        var verdict = Verdicts.Value[file];

        verdict.Compliant.Should().BeFalse($"{file} is an Isartor FAIL file: it breaks clause {NamedClause(file)} on purpose");

        if (ClauseReportedAsDifferent.TryGetValue(file, out var reported))
        {
            verdict.FailedClauses.Should().Equal(reported,
                $"veraPDF reports a neighbouring clause for {file}, pinned exactly so any change shows");
        }
        else
        {
            verdict.FailedClauses.Should().Contain(NamedClause(file),
                $"{file} is named for clause {NamedClause(file)}; veraPDF reported [{string.Join(", ", verdict.FailedClauses)}]");
        }
    }

    [Fact]
    public void TheSuite_HasEveryFixtureAndNoStalePins()
    {
        var dir = FixtureDirectory();
        Assert.SkipWhen(dir == null, TestRepoLayout.AbsenceReason(
            "the Isartor PDF/A-1b suite", "test-pdfs/isartor/Isartor testsuite/PDFA-1b"));
        OracleTools.Require(VeraPdfReferenceValidator.IsAvailable, "veraPDF is the oracle for the Isartor suite");

        var files = Directory.EnumerateFiles(dir!, "*.pdf", SearchOption.AllDirectories)
            .Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal);
        files.Should().HaveCount(FixtureCount, "the pinned Isartor release has 204 PDF/A-1b fixtures");
        Verdicts.Value.Keys.Should().BeEquivalentTo(files, "veraPDF must report on exactly the fixtures on disk");
        ClauseReportedAsDifferent.Keys.Should().OnlyContain(k => files.Contains(k), "a pin for a file that is gone is stale");
        foreach (var (file, reported) in ClauseReportedAsDifferent)
            reported.Should().NotContain(NamedClause(file!),
                $"{file} is pinned as 'reported differently', so the named clause must not be among them");
    }
}
