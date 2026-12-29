using System.Text.Json;
using AwesomeAssertions;
using Excise.ReferenceTools;
using Excise.TestSupport;
using RenderProgram = Excise.RenderTools.Program;

namespace Excise.Rendering.Tests.Corpus;

/// <summary>
/// The strict render-quality scan over the smoke and federal corpora (about 620 pages): every
/// page must match its rendering contract under <c>test-pdfs/rendering-contracts/</c>, judged
/// against the reference renderers. It runs the same <c>render-quality-scan --strict-contracts</c>
/// command as <c>bench/run-render-quality-scan.sh</c>, in process, with that script's
/// thresholds. The whole contract set (hours) stays on demand through that script.
/// </summary>
/// <remarks>
/// Its own <c>Kind</c> so it runs as one step of <c>scripts/test-all.sh</c> and never in the
/// push gate (measured 2026-12-13: 6.5 minutes with warm render caches, 10 minutes cold). Reference renders are cached in
/// <c>logs/render-quality/cache/oracle</c>; excise renders in <c>logs/render-quality/cache/excise</c>
/// are keyed to the excise assemblies' path, size and timestamp, so a rebuild renders again.
/// </remarks>
[Trait("Kind", "RenderQualityScan")]
public class RenderQualityStrictScanTests
{
    private static readonly string[] Corpora = ["smoke", "federal"];

    private static string Root => TestRepoLayout.MainCheckoutRoot
        ?? throw new InvalidOperationException("no repository checkout found above " + AppContext.BaseDirectory);

    [Fact]
    public async Task SmokeAndFederalPages_MatchTheirRenderingContracts()
    {
        var testPdfs = Path.Combine(Root, "test-pdfs");
        foreach (var corpus in Corpora)
            Assert.SkipWhen(!Directory.Exists(Path.Combine(testPdfs, corpus)),
                TestRepoLayout.AbsenceReason($"the {corpus} corpus", "test-pdfs/" + corpus)
                + $" Run scripts/download-{corpus}-corpus.sh.");
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        OracleTools.Require(PdftocairoReferenceRenderer.IsAvailable, "pdftocairo not installed");
        OracleTools.Require(GhostscriptReferenceRenderer.IsAvailable, "Ghostscript not installed");
        OracleTools.Require(PdfBoxReferenceRenderer.IsAvailable, "PDFBox not installed");
        OracleTools.Require(PdfiumNativeReferenceRenderer.IsAvailable,
            PdfiumNativeReferenceRenderer.UnavailableReason ?? "PDFium not available");

        var contractsRoot = Path.Combine(testPdfs, "rendering-contracts");
        var outDir = Path.Combine(Root, "logs", "render-quality", "strict-scan-test");
        Directory.CreateDirectory(outDir);

        var problems = new List<string>();
        foreach (var corpus in Corpora)
        {
            var output = Path.Combine(outDir, corpus + ".json");
            File.Delete(output);

            // The scan reads only the contracts under this directory, so each corpus is one run.
            var exitCode = await RenderProgram.RunAsync(
            [
                "render-quality-scan", testPdfs,
                "--contracts", Path.Combine(contractsRoot, corpus),
                "--output", output,
                "--page-mode", "all",
                "--oracles", "all",
                "--parallel", "0",
                "--pdf-timeout-ms", "120000",
                "--large-pdf-shard-pages", "250",
                "--strict-contracts",
                "--oracle-cache-dir", Path.Combine(Root, "logs", "render-quality", "cache", "oracle"),
                "--excise-render-cache-dir", Path.Combine(Root, "logs", "render-quality", "cache", "excise"),
            ]);
            // RunAsync sets the process exit code for the CLI; the test host owns it here.
            Environment.ExitCode = 0;

            if (!File.Exists(output))
            {
                problems.Add($"{corpus}: the scan wrote no report (exit code {exitCode}); see the test output");
                continue;
            }

            var report = JsonSerializer.Deserialize<RenderProgram.RenderingQualityReport>(
                             await File.ReadAllTextAsync(output, TestContext.Current.CancellationToken))
                         ?? throw new InvalidDataException($"Empty report: {output}");
            report.summary.contractPages.Should().BePositive($"the {corpus} contracts name pages to scan");
            var verdict = RenderProgram.EvaluateRenderingQualityVerdict(report, strictContracts: true);
            foreach (var violation in verdict.Violations)
                foreach (var page in violation.Pages)
                    problems.Add($"{corpus}: {violation.Headline}: {page}");
            if (exitCode != 0 && verdict.Ok)
                problems.Add($"{corpus}: the scan exited {exitCode} with no contract departure; see the test output");
        }

        // One string, not the collection: a failing collection assertion shows only its first item.
        string.Join(Environment.NewLine, problems).Should().BeEmpty(
            "every scanned page must match its rendering contract. Fix the regression, or, for an "
            + "intended change, re-pin the contract after review (reports in logs/render-quality/strict-scan-test/)");
    }
}
