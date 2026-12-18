using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Excise.Core.Authoring;
using Excise.Core.Document;
using Excise.Core.Validation;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Validation;

/// <summary>
/// #1784: <see cref="PdfAStructuralValidator"/> checked against files excise did
/// not write. Every file in the Isartor PDF/A-1b suite breaks ONE clause, named
/// in the file name (<c>isartor-6-1-3-t02-fail-a.pdf</c> breaks 6.1.3). For every
/// file whose clause the validator claims (a clause its rules cite in
/// <see cref="ValidationResult.Reference"/>), the validator must fail a rule
/// that cites THAT clause. Any other failure does not count. A-OutputIntent fails
/// on most Isartor files whatever they break (#2264), so "some finding" would
/// prove nothing.
/// </summary>
/// <remarks>
/// The claimed clauses come from the validator's own rule references. A new rule
/// therefore brings its Isartor files into the theory without an edit here.
/// Clauses it does not claim are out of scope. The independent verdict on the same
/// files (veraPDF) is <c>IsartorPdfA1bValidationTests</c> in Excise.Rendering.Tests.
/// </remarks>
public sealed class PdfAIsartorClauseTests
{
    private const string SentinelNoCorpus = "<no-isartor-corpus>";

    /// <summary>
    /// Known gaps: files whose clause the validator claims and misses, each pinned
    /// to its issue. These rows assert the clause is still NOT reported, so a fix
    /// fails them until the pin is removed.
    /// </summary>
    private static readonly Dictionary<string, int> KnownMisses = new(StringComparer.Ordinal)
    {
        // Data after the last %%EOF: needs the source bytes, not the parsed document.
        ["isartor-6-1-3-t03-fail-a.pdf"] = 2264,
        // Linearized: first-page trailer /ID differs from the last trailer's.
        ["isartor-6-1-3-t04-fail-a.pdf"] = 2264,
        // ICC v4 DestOutputProfile in a PDF/A-1 file; only the header signature is checked.
        ["isartor-6-2-2-t02-fail-b.pdf"] = 2264,
    };

    private static readonly Regex ClauseInReference = new(@"§(?<clause>\d+(?:\.\d+)*)", RegexOptions.CultureInvariant);

    private static string? FixtureDirectory() =>
        TestRepoLayout.FindDirectory("test-pdfs", "isartor", "Isartor testsuite", "PDFA-1b");

    /// <summary>The clause an Isartor file name says it violates: <c>isartor-6-2-3-3-t03-fail-b</c> is 6.2.3.3.</summary>
    private static string NamedClause(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var testMarker = stem.IndexOf("-t", StringComparison.Ordinal);
        return string.Join('.', stem["isartor-".Length..testMarker].Split('-'));
    }

    private static IEnumerable<string> FailedClauses(ValidationReport report) =>
        report.Results
            .Where(r => r.Status == RuleStatus.Fail && r.Reference != null)
            .SelectMany(r => ClauseInReference.Matches(r.Reference!).Select(m => m.Groups["clause"].Value))
            .Distinct(StringComparer.Ordinal);

    /// <summary>
    /// Every clause a rule of the validator cites. Every rule emits a result on
    /// every document, so the report on any one file lists them all.
    /// </summary>
    private static HashSet<string> ClaimedClauses(string anyFixture)
    {
        using var doc = PdfDocument.Open(File.ReadAllBytes(anyFixture));
        return PdfAStructuralValidator.Validate(doc, PdfAConformance.PdfA1B).Results
            .Where(r => r.Reference != null)
            .SelectMany(r => ClauseInReference.Matches(r.Reference!).Select(m => m.Groups["clause"].Value))
            .ToHashSet(StringComparer.Ordinal);
    }

    private static List<string> AllFixtures(string dir) =>
        Directory.EnumerateFiles(dir, "*.pdf", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();

    public static IEnumerable<object[]> ClaimedFixtures()
    {
        var dir = FixtureDirectory();
        if (dir == null)
        {
            yield return [SentinelNoCorpus];
            yield break;
        }

        var all = AllFixtures(dir);
        var claimed = ClaimedClauses(all[0]);
        foreach (var path in all.Where(p => claimed.Contains(NamedClause(Path.GetFileName(p)))))
            yield return [Path.GetRelativePath(dir, path)];
    }

    [Theory]
    [MemberData(nameof(ClaimedFixtures))]
    public void AnIsartorFileBreakingAClaimedClause_FailsARuleCitingThatClause(string relativePath)
    {
        Assert.SkipWhen(relativePath == SentinelNoCorpus, TestRepoLayout.AbsenceReason(
            "the Isartor PDF/A-1b suite", "test-pdfs/isartor/Isartor testsuite/PDFA-1b"));

        var file = Path.GetFileName(relativePath);
        var clause = NamedClause(file);
        using var doc = PdfDocument.Open(File.ReadAllBytes(Path.Combine(FixtureDirectory()!, relativePath)));
        var report = PdfAStructuralValidator.Validate(doc, PdfAConformance.PdfA1B);
        var failed = FailedClauses(report).ToList();

        if (KnownMisses.TryGetValue(file, out var issue))
        {
            failed.Should().NotContain(clause,
                $"{file} is pinned as a known miss (#{issue}). The validator now reports §{clause}: remove the pin. Report:\n{report}");
            return;
        }

        failed.Should().Contain(clause,
            $"{file} breaks ISO 19005-1 §{clause}, a clause the validator claims; it failed only [{string.Join(", ", failed)}]. Report:\n{report}");
    }

    [Fact]
    public void TheClaimedClauses_AndTheKnownMisses_MatchTheCorpus()
    {
        var dir = FixtureDirectory();
        Assert.SkipWhen(dir == null, TestRepoLayout.AbsenceReason(
            "the Isartor PDF/A-1b suite", "test-pdfs/isartor/Isartor testsuite/PDFA-1b"));

        var all = AllFixtures(dir!);
        all.Should().HaveCount(204, "the pinned Isartor release has 204 PDF/A-1b fixtures");

        var claimed = ClaimedClauses(all[0]);
        claimed.Should().BeEquivalentTo(["6.1.3", "6.2.2", "6.7.11"],
            "a new or removed clause changes which Isartor files this suite covers; update the counts below");

        var covered = all.Select(Path.GetFileName).Where(f => claimed.Contains(NamedClause(f!))).ToList();
        covered.Should().HaveCount(12, "4 files for 6.1.3, 4 for 6.2.2 and 4 for 6.7.11");
        KnownMisses.Keys.Should().OnlyContain(k => covered.Contains(k),
            "a known-miss pin must name a covered file that is on disk");
    }
}
