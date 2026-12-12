using System;
using System.Diagnostics;
using System.IO;
using AwesomeAssertions;
using Excise.Core.Document;
using Xunit;
namespace Excise.Rendering.Tests.Performance;

/// <summary>
/// Wall-clock and working-set measurements of open, render, extract and save on the smoke corpus.
/// A benchmark, not a test: both numbers move with machine load (identical runs minutes apart have
/// differed by 1.3-2.2x), so a budget on them fails on load, not on code. Run them by name:
/// <c>EXCISE_BENCH=1 dotnet test --project Excise.Rendering.Tests --filter-method '*PerformanceBenchmarkTests*'</c>.
/// The load-independent allocation budgets are tests, in <see cref="RenderAllocationTests"/>.
/// </summary>
[Trait("Kind", "Unit")]
public class PerformanceBenchmarkTests
{
    private const string NotRequested = "benchmark: set EXCISE_BENCH=1 to run it";
    public static bool Requested => Environment.GetEnvironmentVariable("EXCISE_BENCH") == "1";

    private readonly ITestOutputHelper _out;
    public PerformanceBenchmarkTests(ITestOutputHelper o) { _out = o; }

    private static readonly string CorpusDir = ResolveCorpusDir();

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

    [Theory(Skip = NotRequested, SkipUnless = nameof(Requested))]
    [InlineData("irs-w9.pdf",                          1, 800)]   // small form
    [InlineData("irs-1040.pdf",                        1, 800)]   // small form
    [InlineData("scotus-trump-v-us.pdf",               1, 800)]   // judgment
    [InlineData("state-ds82-passport-renewal.pdf",     1, 1500)]  // CFF-heavy
    [InlineData("cdc-vis-covid-19.pdf",                1, 800)]
    public void RenderSinglePage_StaysUnder_Threshold(string fileName, int page, int maxMs)
    {
        var path = Path.Combine(CorpusDir, fileName);
        if (!File.Exists(path))
        {
            _out.WriteLine($"SKIP: {path} missing — corpus not downloaded");
            return;
        }

        // Warm up: open + render once so JIT and font caches don't dominate.
        using (var warmDoc = PdfDocument.Open(path))
        {
            var warmRenderer = new SkiaRenderer();
            using var _ = warmRenderer.RenderPage(warmDoc.GetPage(page),
                new RenderOptions { Dpi = 150 });
        }

        // Measure: median of 3 runs to absorb GC jitter.
        var times = new long[3];
        for (int i = 0; i < 3; i++)
        {
            using var doc = PdfDocument.Open(path);
            var renderer = new SkiaRenderer();
            var sw = Stopwatch.StartNew();
            using var bitmap = renderer.RenderPage(doc.GetPage(page),
                new RenderOptions { Dpi = 150 });
            sw.Stop();
            times[i] = sw.ElapsedMilliseconds;
        }
        Array.Sort(times);
        var median = times[1];

        _out.WriteLine($"{fileName,-45} median={median}ms  runs=[{times[0]}, {times[1]}, {times[2]}]");
        median.Should().BeLessThan(maxMs,
            $"{fileName} render at 150 DPI should stay under {maxMs}ms");
    }

    [Fact(Skip = NotRequested, SkipUnless = nameof(Requested))]
    public void OpenDocument_StaysUnder_300ms_ForSmallForm()
    {
        var path = Path.Combine(CorpusDir, "irs-w9.pdf");
        if (!File.Exists(path)) return;

        // Warm
        using (PdfDocument.Open(path)) { }

        var sw = Stopwatch.StartNew();
        using var doc = PdfDocument.Open(path);
        sw.Stop();

        _out.WriteLine($"Open(irs-w9.pdf): {sw.ElapsedMilliseconds}ms (warmed)");
        sw.ElapsedMilliseconds.Should().BeLessThan(300,
            "small form open should be near-instant after warmup");
    }

    [Fact(Skip = NotRequested, SkipUnless = nameof(Requested))]
    public void TextExtraction_StaysUnder_500ms_PerSmallPage()
    {
        var path = Path.Combine(CorpusDir, "irs-w9.pdf");
        if (!File.Exists(path)) return;

        using var doc = PdfDocument.Open(path);
        var page = doc.GetPage(1);

        // Warm
        _ = page.Letters;

        var sw = Stopwatch.StartNew();
        var letters = page.Letters;
        sw.Stop();

        _out.WriteLine($"Letters(irs-w9.pdf p1): {letters.Count} letters in {sw.ElapsedMilliseconds}ms");
        sw.ElapsedMilliseconds.Should().BeLessThan(500,
            "small-page letter extraction should be sub-half-second");
    }

    [Fact(Skip = NotRequested, SkipUnless = nameof(Requested))]
    public void SaveRoundTrip_StaysUnder_OneSecond_ForSmallForm()
    {
        var path = Path.Combine(CorpusDir, "irs-w9.pdf");
        Assert.SkipUnless(File.Exists(path), "irs-w9.pdf is required for the save performance budget");

        // Warm parsing and writer JIT separately from the measured save.
        using (var warm = PdfDocument.Open(path))
        using (var warmOutput = new MemoryStream())
            warm.Save(warmOutput);

        using var document = PdfDocument.Open(path);
        using var output = new MemoryStream();
        var sw = Stopwatch.StartNew();
        document.Save(output);
        sw.Stop();

        _out.WriteLine($"Save(irs-w9.pdf): {output.Length} bytes in {sw.ElapsedMilliseconds}ms (warmed)");
        output.Length.Should().BeGreaterThan(0, "the timed save must produce a file");
        sw.ElapsedMilliseconds.Should().BeLessThan(1_000,
            "a warmed save of the small office-form fixture should remain interactive");
    }

    [Fact(Skip = NotRequested, SkipUnless = nameof(Requested))]
    public void AcroFormFillAndSave_StaysUnder_OneSecond_ForSmallForm()
    {
        var path = Path.Combine(CorpusDir, "irs-w9.pdf");
        Assert.SkipUnless(File.Exists(path), "irs-w9.pdf is required for the AcroForm performance budget");

        using (var warm = PdfDocument.Open(path))
        {
            var warmField = warm.GetAcroForm()?.Fields.FirstOrDefault(field => !field.IsReadOnly);
            Assert.SkipUnless(warmField != null, "irs-w9.pdf must expose an editable AcroForm field");
            warmField.SetValue(warmField.Value ?? "Benchmark");
            using var warmOutput = new MemoryStream();
            warm.Save(warmOutput);
        }

        using var document = PdfDocument.Open(path);
        var field = document.GetAcroForm()?.Fields.FirstOrDefault(candidate => !candidate.IsReadOnly);
        Assert.SkipUnless(field != null, "irs-w9.pdf must expose an editable AcroForm field");
        using var output = new MemoryStream();
        var sw = Stopwatch.StartNew();
        field.SetValue(field.Value ?? "Benchmark");
        document.Save(output);
        sw.Stop();

        _out.WriteLine($"AcroFormFillAndSave(irs-w9.pdf): {output.Length} bytes in {sw.ElapsedMilliseconds}ms (warmed)");
        output.Length.Should().BeGreaterThan(0, "the timed form workflow must produce a file");
        sw.ElapsedMilliseconds.Should().BeLessThan(1_000,
            "a warmed ordinary form fill-and-save should remain interactive");
    }

    /// <summary>
    /// Working set after document close: open a document, render all pages,
    /// dispose, force full GC, and assert WorkingSet returns to baseline
    /// within 50 MB.
    /// </summary>
    [Fact(Skip = NotRequested, SkipUnless = nameof(Requested))]
    public void WorkingSet_ReturnsToBaseline_AfterDocumentClose()
    {
        var path = Path.Combine(CorpusDir, "irs-w9.pdf");
        Assert.SkipUnless(File.Exists(path),
            $"{path} missing — smoke corpus not downloaded (scripts/download-smoke-corpus.sh)");

        // Warmup to stabilize WorkingSet.
        using (var warmDoc = PdfDocument.Open(path))
        {
            var warmRenderer = new SkiaRenderer();
            for (int i = 1; i <= warmDoc.PageCount; i++)
            {
                using var _ = warmRenderer.RenderPage(warmDoc.GetPage(i),
                    new RenderOptions { Dpi = 150 });
            }
        }
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        // Baseline WorkingSet.
        var proc = Process.GetCurrentProcess();
        proc.Refresh();
        long workingSetBefore = proc.WorkingSet64;

        // Open, render all, close, and measure cleanup.
        using (var doc = PdfDocument.Open(path))
        {
            var renderer = new SkiaRenderer();
            for (int i = 1; i <= doc.PageCount; i++)
            {
                using var bitmap = renderer.RenderPage(doc.GetPage(i),
                    new RenderOptions { Dpi = 150 });
            }
        }

        // Full GC.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        proc.Refresh();
        long workingSetAfter = proc.WorkingSet64;
        long workingSetDelta = workingSetAfter - workingSetBefore;
        double workingSetDeltaMb = workingSetDelta / (1024.0 * 1024.0);

        _out.WriteLine(
            $"WorkingSet before: {workingSetBefore / (1024.0 * 1024.0):F1} MB, " +
            $"after: {workingSetAfter / (1024.0 * 1024.0):F1} MB, " +
            $"delta: {workingSetDeltaMb:F2} MB");

        // Threshold: 50 MB. After full GC, unreferenced pages and bitmaps should
        // be released. A leak would grow linearly with repeats; this catches that.
        workingSetDelta.Should().BeLessThan(50 * 1024 * 1024,
            $"WorkingSet delta should be < 50 MB; got {workingSetDeltaMb:F2} MB (possible leak)");
    }
}
