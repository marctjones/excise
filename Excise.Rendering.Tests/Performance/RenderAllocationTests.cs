using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Text.Segmentation;
using Excise.Rendering.Differential;
using Xunit;
namespace Excise.Rendering.Tests.Performance;

/// <summary>
/// Allocation budgets for rendering, letter extraction and redaction. Bytes allocated on the calling
/// thread do not depend on machine load, so these are tests and run with the suite. Wall-clock and
/// working-set numbers do depend on load; they are benchmarks, in <see cref="PerformanceBenchmarkTests"/>.
/// </summary>
[Trait("Kind", "Oracle")]
public class RenderAllocationTests
{
    private const long DefaultSingleRenderBudgetBytes = 30L * 1024 * 1024;
    private const long MultiPageRenderBudgetBytes = 50L * 1024 * 1024;

    private sealed record AllocationBudget(long Bytes, string Reason);

    private static readonly AllocationBudget DefaultSingleRenderBudget = new(
        DefaultSingleRenderBudgetBytes,
        "default single-page smoke-corpus render budget");

    private static readonly Dictionary<string, AllocationBudget> SingleRenderBudgets = new(StringComparer.Ordinal)
    {
        // DS-82 is a dense, form-heavy smoke fixture. Current local .NET 10 /
        // Skia profiling measures around 49-51 MB for page 1 depending on
        // runtime/test-suite state; keep a narrow fixture baseline so it
        // remains gated without turning the whole smoke corpus budget into a
        // 55 MB default.
        ["state-ds82-passport-renewal.pdf"] = new(
            55L * 1024 * 1024,
            "DS-82 page 1 calibrated fixture budget; current local profiling measures around 49-51 MB"),
    };

    private readonly ITestOutputHelper _out;
    public RenderAllocationTests(ITestOutputHelper o) { _out = o; }

    private static readonly string CorpusDir = ResolveCorpusDir();

    private static AllocationBudget GetSingleRenderBudget(string fileName)
    {
        return SingleRenderBudgets.TryGetValue(fileName, out var budget)
            ? budget
            : DefaultSingleRenderBudget;
    }

    private static string ResolveCorpusDir()
    {
        // Tests run from bin/Debug/net10.0; walk up to repo root.
        var dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8; i++)
        {
            var candidate = Path.Combine(dir, "test-pdfs", "smoke");
            if (Directory.Exists(candidate)) return candidate;
            var parent = Directory.GetParent(dir);
            if (parent == null) break;
            dir = parent.FullName;
        }
        return Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "test-pdfs", "smoke");
    }

    /// <summary>
    /// Allocation per render: render a single page at 150 DPI and assert
    /// GC.GetTotalAllocatedBytes delta stays below a threshold.
    /// Tests across the 5 sample PDFs in test-pdfs/smoke/.
    /// </summary>
    [Theory]
    [InlineData("irs-w9.pdf", 1)]
    [InlineData("irs-1040.pdf", 1)]
    [InlineData("scotus-trump-v-us.pdf", 1)]
    [InlineData("state-ds82-passport-renewal.pdf", 1)]
    [InlineData("cdc-vis-covid-19.pdf", 1)]
    public void RenderAllocationPerPage_StaysBelowBudget(string fileName, int pageIndex)
    {
        var path = Path.Combine(CorpusDir, fileName);
        Assert.SkipUnless(File.Exists(path),
            $"{path} missing — smoke corpus not downloaded (scripts/download-smoke-corpus.sh)");

        // Warmup: open + render once so JIT, font caches, and process
        // stabilization don't dominate the allocation measurement.
        using (var warmDoc = PdfDocument.Open(path))
        {
            var warmRenderer = new SkiaRenderer();
            using var _ = warmRenderer.RenderPage(warmDoc.GetPage(pageIndex),
                new RenderOptions { Dpi = 150 });
        }

        // Full GC + settle to establish baseline.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        // Measure allocation across a single render.
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        using (var doc = PdfDocument.Open(path))
        {
            var renderer = new SkiaRenderer();
            using var bitmap = renderer.RenderPage(doc.GetPage(pageIndex),
                new RenderOptions { Dpi = 150 });
        }
        long allocAfter = GC.GetAllocatedBytesForCurrentThread();

        long allocDelta = allocAfter - allocBefore;
        // Convert to MB for reporting.
        double allocDeltaMb = allocDelta / (1024.0 * 1024.0);
        var budget = GetSingleRenderBudget(fileName);
        double budgetMb = budget.Bytes / (1024.0 * 1024.0);

        _out.WriteLine(
            $"{fileName,-45} allocated {allocDeltaMb:F2} MB " +
            $"(budget={budgetMb:F2} MB, before={allocBefore / (1024.0 * 1024.0):F1} MB, " +
            $"after={allocAfter / (1024.0 * 1024.0):F1} MB, reason={budget.Reason})");

        // Default threshold: 30 MB per render. Fixture-specific budgets are
        // documented above and still fail if their calibrated ceiling regresses.
        allocDelta.Should().BeLessThan(budget.Bytes,
            $"{fileName} single render should allocate < {budgetMb:F2} MB " +
            $"(delta: {allocDeltaMb:F2} MB; {budget.Reason})");
    }

    /// <summary>
    /// Letter cache effectiveness: call page.Letters 100 times on the same page.
    /// After the first call, subsequent calls should not allocate measurably
    /// (< 10 KB per call as a loose baseline).
    /// </summary>
    [Fact]
    public void LetterCache_NoAllocationOnRepeatedCalls()
    {
        var path = Path.Combine(CorpusDir, "irs-w9.pdf");
        Assert.SkipUnless(File.Exists(path),
            $"{path} missing — smoke corpus not downloaded (scripts/download-smoke-corpus.sh)");

        using var doc = PdfDocument.Open(path);
        var page = doc.GetPage(1);

        // Warmup: first call populates cache.
        _ = page.Letters;

        // Full GC to establish clean baseline.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        // Measure allocation across 100 cache-hit calls.
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            _ = page.Letters;
        }
        long allocAfter = GC.GetAllocatedBytesForCurrentThread();

        long allocDelta = allocAfter - allocBefore;
        double allocDeltaKb = allocDelta / 1024.0;
        double allocPerCall = allocDelta / 100.0;

        _out.WriteLine(
            $"100 cache-hit calls allocated {allocDeltaKb:F2} KB total " +
            $"({allocPerCall / 1024.0:F2} MB per call)");

        // Threshold: 1 MB total for 100 calls = 10 KB per call on average.
        // Cache hits should be near-zero; this threshold is very loose.
        allocDelta.Should().BeLessThan(1024 * 1024,
            $"Letter cache 100 hits should allocate < 1 MB; got {allocDeltaKb:F2} KB");
    }

    /// <summary>
    /// Sequential renders of the same document: render the same page 10 times
    /// in a loop within the same document instance. Allocation should remain
    /// fairly constant (not grow linearly). Tests for leaks in per-page state.
    /// </summary>
    [Fact]
    public void SequentialRenders_AllocationStable_WithinDocument()
    {
        var path = Path.Combine(CorpusDir, "irs-1040.pdf");
        Assert.SkipUnless(File.Exists(path),
            $"{path} missing — smoke corpus not downloaded (scripts/download-smoke-corpus.sh)");

        using var doc = PdfDocument.Open(path);

        // Warmup.
        var warmRenderer = new SkiaRenderer();
        using var _ = warmRenderer.RenderPage(doc.GetPage(1),
            new RenderOptions { Dpi = 150 });

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        var allocations = new long[10];
        var renderer = new SkiaRenderer();

        for (int i = 0; i < 10; i++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            using var bitmap = renderer.RenderPage(doc.GetPage(1),
                new RenderOptions { Dpi = 150 });
            long after = GC.GetAllocatedBytesForCurrentThread();
            allocations[i] = after - before;
        }

        // Check that allocation variance is low (all within ~20% of median).
        var median = allocations.OrderBy(x => x).ElementAt(5);
        var first = allocations[0];
        var last = allocations[9];

        double firstMb = first / (1024.0 * 1024.0);
        double lastMb = last / (1024.0 * 1024.0);
        double medianMb = median / (1024.0 * 1024.0);

        _out.WriteLine(
            $"Sequential renders (10×): first={firstMb:F2} MB, last={lastMb:F2} MB, " +
            $"median={medianMb:F2} MB");

        // Last allocation should be within 50% of first (not growing linearly).
        // This catches state accumulation bugs where each render adds overhead.
        last.Should().BeLessThan((long)(first * 1.5),
            $"Sequential render allocations should be stable; " +
            $"first={firstMb:F2} MB, last={lastMb:F2} MB (growing linearly = leak)");
    }

    /// <summary>
    /// Peak allocation during multi-page rendering: track peak allocation
    /// during a full-document render to ensure no single operation consumes
    /// excessive memory.
    /// </summary>
    [Fact]
    public void MultiPageRender_PeakAllocation_StaysBelow_50MB()
    {
        var path = Path.Combine(CorpusDir, "scotus-trump-v-us.pdf");
        Assert.SkipUnless(File.Exists(path),
            $"{path} missing — smoke corpus not downloaded (scripts/download-smoke-corpus.sh)");

        using var doc = PdfDocument.Open(path);

        // Warmup
        var warmRenderer = new SkiaRenderer();
        using var _ = warmRenderer.RenderPage(doc.GetPage(1),
            new RenderOptions { Dpi = 150 });

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        long allocStart = GC.GetAllocatedBytesForCurrentThread();
        long peakAlloc = allocStart;

        var renderer = new SkiaRenderer();
        for (int i = 1; i <= Math.Min(doc.PageCount, 5); i++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            using var bitmap = renderer.RenderPage(doc.GetPage(i),
                new RenderOptions { Dpi = 150 });
            long after = GC.GetAllocatedBytesForCurrentThread();

            if (after > peakAlloc)
                peakAlloc = after;
        }

        long peakDelta = peakAlloc - allocStart;
        double peakDeltaMb = peakDelta / (1024.0 * 1024.0);

        _out.WriteLine(
            $"Multi-page render (up to 5 pages): peak allocation delta = {peakDeltaMb:F2} MB");

        // Threshold: 50 MB peak. Current profiling for issue #444 measured
        // about 13 MB here after renderer improvements, so this remains a
        // broad regression guard without a fixture exception.
        peakDelta.Should().BeLessThan(MultiPageRenderBudgetBytes,
            $"Peak allocation across multi-page render should be < 50 MB; got {peakDeltaMb:F2} MB");
    }

    /// <summary>
    /// #919 guard: a common term on irs-w9.pdf (391 matches) is removed through
    /// one batched content-stream rewrite per pass, not one rewrite per match.
    /// </summary>
    /// <remarks>
    /// <para><b>Why allocation, not wall clock (#1475).</b> This used to assert a
    /// 5 s wall-clock budget. The Debug test host measures 3.7-7.4 s for the
    /// current code on an idle-ish machine and 13.0 s while a full suite runs
    /// alongside, so the budget went red on develop 3 times in 4 and could not
    /// tell the regression from load. The per-match path re-parses and
    /// re-serialises the page's content stream once per match, so what it
    /// multiplies is work per match — and allocation on the calling thread
    /// tracks that work without depending on how busy the machine is.</para>
    ///
    /// <para><b>Measured 2026-09-15</b> (Debug, M5 MacBook, a 3-hour full suite
    /// running in another checkout): current code allocates 865 MiB on this
    /// thread (13.0 s wall); with the batched <c>RedactAreasInternal</c> call
    /// reverted to one call per match — the #919 shape — it allocates
    /// 5,915 MiB (49.3 s wall). The 2 GiB ceiling is 2.4x above the current
    /// code and 2.9x below the regression. The redaction path starts no
    /// threads (no Parallel/Task.Run/ThreadPool in Excise.Core/Redaction or
    /// Text), so this thread sees all of its allocation; the floor fails if
    /// that ever stops being true, because the ceiling would then pass
    /// vacuously.</para>
    ///
    /// <para>Wall time is still printed as a diagnostic, but it is not asserted.</para>
    /// </remarks>
    [Fact]
    public void RedactText_CommonTermOnW9_StaysOnTheBatchedRewritePath()
    {
        var path = Path.Combine(CorpusDir, "irs-w9.pdf");
        Assert.SkipUnless(File.Exists(path),
            "irs-w9.pdf is required for the #919 common-term redaction budget");

        // Warm parser, text extraction, and redaction JIT without mutating the
        // measured document, so one-time JIT and static-table allocation does
        // not count against the budget.
        using (var warm = PdfDocument.Open(path))
            warm.RedactText("ZzzzNoSuchStringZzzz", RedactionOptions.Default with { DrawBox = false });

        const double CeilingMiB = 2048;
        const double FloorMiB = 100;

        using var document = PdfDocument.Open(path);
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var sw = Stopwatch.StartNew();
        var matches = document.RedactText("the", RedactionOptions.Default).VerifiedRemovals;
        sw.Stop();
        var allocatedMiB = (GC.GetAllocatedBytesForCurrentThread() - allocatedBefore) / (1024.0 * 1024.0);

        var survivingText = string.Join('\n', Enumerable.Range(1, document.PageCount)
            .Select(pageNumber => document.GetPage(pageNumber).Text));

        _out.WriteLine(
            $"RedactText(irs-w9.pdf, 'the'): {matches} matches, {allocatedMiB:F1} MiB allocated on the calling thread, {sw.ElapsedMilliseconds}ms wall (diagnostic)");
        matches.Should().BeGreaterThan(200,
            "the common-term fixture must exercise batching rather than pass vacuously");
        allocatedMiB.Should().BeLessThan(CeilingMiB,
            "#919: common-term redaction must not return to the per-match rewrite path " +
            "(measured 865 MiB batched vs 5,915 MiB per-match)");
        allocatedMiB.Should().BeGreaterThan(FloorMiB,
            "the redaction must run on the calling thread for the allocation ceiling to mean anything; " +
            "if this fails, the work moved to other threads or got far leaner, so re-measure both numbers in the remarks");
        survivingText.Contains("the", StringComparison.OrdinalIgnoreCase).Should().BeFalse(
            "the timed operation must still complete the requested redaction");
        survivingText.Should().Contain("1099-INT").And.Contain("1099-DIV")
            .And.Contain("1099-S").And.Contain("1099-B",
                "the latency fix must not restore the stale-letter collateral regression");

        // Independent oracle (CLAUDE.md rule 4): MuPDF reads the saved bytes,
        // not excise's own extraction of the redacted document.
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        var savedPath = Path.Combine(Path.GetTempPath(), $"excise-w9-the-{Guid.NewGuid():N}.pdf");
        try
        {
            var inputText = string.Concat(MutoolTextExtractor.ExtractAllPages(path, document.PageCount)
                ?? throw new InvalidOperationException("mutool refused the input W-9"));
            inputText.Contains("the", StringComparison.OrdinalIgnoreCase).Should().BeTrue(
                "control: mutool must read the term in the input, or its silence after proves nothing");

            File.WriteAllBytes(savedPath, document.SaveToBytes());
            var savedText = string.Concat(MutoolTextExtractor.ExtractAllPages(savedPath, document.PageCount)
                ?? throw new InvalidOperationException("mutool refused the redacted W-9"));
            savedText.Contains("the", StringComparison.OrdinalIgnoreCase).Should().BeFalse(
                "MuPDF must independently agree the common term is gone from the saved file");
        }
        finally
        {
            if (File.Exists(savedPath)) File.Delete(savedPath);
        }
    }
}
