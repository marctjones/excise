using AwesomeAssertions;
using Excise.Core.Document;
using Excise.TestSupport;
using Xunit;

using RenderProgram = Excise.RenderTools.Program;

namespace Excise.Cli.Tests;

/// <summary>
/// Every page of every PDF that is a rendering fixture must have a rendering contract, so the
/// render-quality scan (<c>bench/run-render-quality-scan.sh</c>) compares it against the
/// reference renderers. The scan only covers what has a contract and cannot say "this PDF has
/// none", so a PDF added to a corpus was invisible to it: 917 PDFs (1,236 pages) had no
/// contract when this test was written (2026-12-13).
/// </summary>
/// <remarks>
/// <para><b>What is not a rendering fixture</b> is decided in <see cref="NotRenderingFixtures"/>,
/// each with its reason. A PDF dropped into any other <c>test-pdfs/</c> corpus is assumed to be
/// one; if it is not, add the corpus there with a reason rather than leaving it uncontracted.</para>
/// <para><b>Page counts</b> come from excise itself, so a file excise cannot open is required to
/// have at least page 1 (the scanner reports what it cannot render, which is the point of
/// covering it). Pages are read from the contracts exactly as the scanner reads them, ranges
/// included.</para>
/// <para>Runs on a checkout without the corpora (they are gitignored): it skips with the reason,
/// and for any one absent corpus there is nothing on disk to check.</para>
/// </remarks>
[Trait("Kind", "Corpus")]
public class RenderingContractCoverageTests
{
    /// <summary>Corpus directory under <c>test-pdfs/</c> to why it is not a rendering fixture.</summary>
    private static readonly IReadOnlyDictionary<string, string> NotRenderingFixtures =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["isartor"] = "PDF/A-1b conformance fixtures, each breaking one rule on purpose; validated against "
                          + "veraPDF by IsartorPdfA1bValidationTests",
            ["redaction-synthetic"] = "redaction fixtures: generated to hold text to remove, not to exercise the renderer",
            ["redaction-adversarial"] = "redaction fixtures: generated carrier traps for the redaction engine",
            ["unredaction-bench"] = "redaction fixtures: adversarial measurement of redaction",
            ["signature-forgeries"] = "published forgeries of signed files, for SignatureForgeryTests; downloaded only on request",
            ["sealed-contracts"] = "public contracts sealed by DocuSign and Acrobat Sign, for SealedContractTests; downloaded only on request",
            ["reader-bench"] = "benchmark input for the GUI performance scenarios",
            ["xfa-forms"] = "XFA form fixtures for scripts, layout and filling; most reference renderers do not lay XFA "
                            + "out, and no baseline scan has been run",
            ["archives"] = "downloaded archives and specifications, not a corpus",
            ["rendering-contracts"] = "the contracts themselves",
        };

    private static string Root => TestRepoLayout.MainCheckoutRoot
        ?? throw new InvalidOperationException("no repository checkout above " + AppContext.BaseDirectory);

    private static IEnumerable<string> RenderingFixturePdfs(string testPdfs) =>
        Directory.EnumerateDirectories(testPdfs)
            .Where(d => !NotRenderingFixtures.ContainsKey(Path.GetFileName(d)))
            .SelectMany(d => Directory.EnumerateFiles(d, "*.pdf", SearchOption.AllDirectories))
            .OrderBy(p => p, StringComparer.Ordinal);

    private static int? PageCountOrNull(string path)
    {
        // A malformed file can hang the parser (CLAUDE.md): bound it and treat a timeout as unreadable.
        var open = Task.Run(() =>
        {
            try
            {
                var password = CorpusPasswords.For(path);
                using var doc = PdfDocument.Open(path, password == null ? null : new PdfOpenOptions { UserPassword = password });
                return (int?)doc.PageCount;
            }
            catch (Exception)
            {
                return null;
            }
        });
        return open.Wait(TimeSpan.FromSeconds(20)) ? open.Result : null;
    }

    [Fact]
    public void EveryPageOfEveryRenderingFixture_HasAContract()
    {
        var testPdfs = Path.Combine(Root, "test-pdfs");
        var contractsDir = Path.Combine(testPdfs, "rendering-contracts");
        Assert.SkipWhen(!Directory.Exists(testPdfs), TestRepoLayout.AbsenceReason(
            "the PDF corpora", "test-pdfs"));
        Directory.Exists(contractsDir).Should().BeTrue("rendering contracts are versioned test metadata");

        var contracted = RenderProgram.RenderingQualityContractSet.Load(contractsDir).CreatePageManifest();
        var pdfs = RenderingFixturePdfs(testPdfs).ToList();
        Assert.SkipWhen(pdfs.Count == 0, TestRepoLayout.AbsenceReason("any rendering corpus", "test-pdfs/<corpus>"));

        var problems = new System.Collections.Concurrent.ConcurrentBag<string>();
        Parallel.ForEach(pdfs, new ParallelOptions { MaxDegreeOfParallelism = 4 }, pdf =>
        {
            var relative = Path.GetRelativePath(testPdfs, pdf).Replace('\\', '/');
            if (!contracted.TryGetValue(relative, out var pages))
            {
                problems.Add($"{relative}\tno contract");
                return;
            }

            var count = PageCountOrNull(pdf);
            var missing = count is { } n
                ? Enumerable.Range(1, n).Where(p => !pages.Contains(p)).ToList()
                : (pages.Count == 0 ? [1] : new List<int>());
            if (missing.Count > 0)
            {
                var shown = string.Join(",", missing.Take(8)) + (missing.Count > 8 ? ",..." : "");
                problems.Add($"{relative}\tcontract lacks {missing.Count} of {count?.ToString() ?? "?"} page(s): {shown}");
            }
        });

        // One string, not the collection: a failing collection assertion shows only its first item.
        string.Join(Environment.NewLine, problems.OrderBy(p => p, StringComparer.Ordinal)).Should().BeEmpty(
            "every page of a rendering fixture needs a contract so the render-quality scan compares it "
            + "against the references. Add the contract (scan, then promote), or list the corpus in "
            + "NotRenderingFixtures with its reason");
    }

    [Fact]
    public void FixturesThatAreNotForRendering_HaveNoRenderingContracts()
    {
        var contractsDir = Path.Combine(Root, "test-pdfs", "rendering-contracts");
        Assert.SkipWhen(!Directory.Exists(contractsDir), TestRepoLayout.AbsenceReason(
            "the rendering contracts", "test-pdfs/rendering-contracts"));

        var contracted = RenderProgram.RenderingQualityContractSet.Load(contractsDir).CreatePageManifest();
        var stray = contracted.Keys
            .Where(path => NotRenderingFixtures.ContainsKey(path.Split('/')[0]))
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();

        stray.Should().BeEmpty(
            "these corpora are not rendering fixtures (see NotRenderingFixtures); a contract for one puts "
            + "a conformance or redaction fixture back into the rendering comparison");
    }
}
