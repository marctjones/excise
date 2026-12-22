using System.CommandLine;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Excise.Core.Document;
using Excise.Core.Filters.Jbig2;
using Excise.Core.Graphics;
using Excise.Core.Parsing;
using Excise.Core.Primitives;
using Excise.ImageInspection;
using Excise.Rendering;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using SkiaSharp;

namespace Excise.RenderTools;

partial class Program
{
    // corpus-passwords: the corpus scan takes tests/corpus-passwords.tsv through --password-manifest (scripts/run-exploratory-corpus.sh passes it by default) and
    //   hands each fixture's password to excise and every oracle; it does not go through the test helper because it is a separate process.
    /// <summary>
    /// Excise.RenderTools corpus-scan &lt;corpus-dir&gt; --output out.json
    ///                  [--chunk N] [--total M] [--dpi 150]
    ///                  [--page-manifest manifest.tsv]
    ///                  [--password-manifest passwords.tsv]
    ///
    /// Internal-use subcommand that powers the chunked exploratory
    /// differential harness without the overhead of `dotnet test`.
    /// Replaces the per-chunk dotnet test invocation
    /// (~3 min startup × 14 chunks = 40+ min wasted) with a published
    /// excise binary call (~500 ms startup × 14 = 7 sec).
    ///
    /// Renders selected pages from each PDF in the corpus's chunk-slice
    /// with excise's SkiaRenderer and with reference renderers, computes
    /// diff metrics, and writes a per-chunk JSON. The shell driver
    /// scripts/run-exploratory-corpus.sh merges the slices.
    ///
    /// Memory budget: chunk index `i` mod total `M` selects the
    /// chunk's PDFs; one process per chunk keeps SkiaSharp's native
    /// allocations bounded by process exit.
    /// </summary>
    static Command CreateCorpusScanCommand()
    {
        var corpusArg = new Argument<DirectoryInfo>("corpus") { Description = "Directory of PDFs to scan" };
        var outputOption = new Option<FileInfo>("--output")
        {
            Description = "Output JSON path",
            Required = true,
        };
        var chunkOption = new Option<int>("--chunk")
        {
            Description = "0-based chunk index",
            DefaultValueFactory = _ => 0,
        };
        var totalOption = new Option<int>("--total")
        {
            Description = "Total number of chunks",
            DefaultValueFactory = _ => 1,
        };
        var dpiOption = new Option<int>("--dpi")
        {
            Description = "Render DPI",
            DefaultValueFactory = _ => 150,
        };
        var diffPctOption = new Option<double>("--max-diff-fraction")
        {
            Description = "Pass-fail threshold for differing-pixel fraction",
            DefaultValueFactory = _ => 0.10,
        };
        var maxMaeOption = new Option<double>("--max-mae")
        {
            Description = "Pass-fail threshold for mean-absolute-error per channel",
            DefaultValueFactory = _ => 32.0,
        };
        var parallelOption = new Option<int>("--parallel")
        {
            Description = "Concurrent PDFs within this chunk. 0 = auto (ProcessorCount/2).",
            DefaultValueFactory = _ => 0,
        };
        var perPdfTimeoutOption = new Option<int>("--pdf-timeout-ms")
        {
            Description = "Mutool timeout per PDF render. Lower = skip slow PDFs faster.",
            DefaultValueFactory = _ => 15_000,
        };
        var pageModeOption = new Option<string>("--page-mode")
        {
            Description = "Pages to compare: first, sample, or all.",
            DefaultValueFactory = _ => "first",
        };
        var pageManifestOption = new Option<FileInfo?>("--page-manifest")
        {
            Description = "Optional TSV of exact corpus-relative PDF pages to scan. Columns: path<TAB>pageNumber; extra columns ignored.",
        };
        var passwordManifestOption = new Option<FileInfo?>("--password-manifest")
        {
            Description = "Optional TSV of corpus-relative PDF passwords. Columns: path<TAB>userPassword; extra columns ignored.",
        };
        var expectationManifestOption = new Option<FileInfo?>("--expectation-manifest")
        {
            Description = "Optional TSV of expected corpus outcomes. Columns: path<TAB>pageNumber<TAB>expectedStatus<TAB>expectedErrorContains<TAB>note[<TAB>resultStatus<TAB>resultCategory<TAB>resultReason].",
        };
        var oraclePolicyOption = new Option<string>("--oracle-policy")
        {
            Description = "escalate (default: extra oracles only on primary disagreement) or always (every oracle on every page).",
            DefaultValueFactory = _ => "escalate",
        };
        var extraOraclesOption = new Option<string>("--extra-oracles")
        {
            Description = "Optional escalation oracles: none, ghostscript, pdfbox, pdfium, apple (macOS), or all (comma-separated; all leaves out apple).",
            DefaultValueFactory = _ => "ghostscript",
        };
        var oracleCacheDirOption = new Option<DirectoryInfo?>("--oracle-cache-dir")
        {
            Description = "Directory for cached third-party oracle PNGs. Defaults to $EXCISE_ORACLE_CACHE_DIR or the system temp cache.",
        };
        var noOracleCacheOption = new Option<bool>("--no-oracle-cache")
        {
            Description = "Disable the third-party oracle render cache for cold timing runs.",
            DefaultValueFactory = _ => false,
        };
        var exciseRenderCacheDirOption = new Option<DirectoryInfo?>("--excise-render-cache-dir")
        {
            Description = "Directory for cached excise-rendered PNGs. Disabled unless explicitly set.",
        };
        var progressIntervalOption = new Option<int>("--progress-interval-seconds")
        {
            Description = "Emit corpus-scan heartbeat progress every N seconds. 0 disables heartbeat output.",
            DefaultValueFactory = _ => 30,
        };
        var progressOutputOption = new Option<FileInfo?>("--progress-output")
        {
            Description = "Optional JSON sidecar for heartbeat progress. Defaults to <output>.progress.json when heartbeat is enabled.",
        };
        var incrementalOutputOption = new Option<bool>("--incremental-output")
        {
            Description = "Rewrite the main output JSON with completed page results on each heartbeat.",
            DefaultValueFactory = _ => false,
        };
        var largePdfShardPagesOption = new Option<int>("--large-pdf-shard-pages")
        {
            Description = "When a page manifest selects many pages from one PDF, split it into page-count shards so large PDFs do not monopolize one worker. 0 disables sharding.",
            DefaultValueFactory = _ => 0,
        };

        var command = new Command("corpus-scan",
            "Render corpus PDFs with excise + reference oracles, compute pixel-diff, write JSON report")
        {
            corpusArg, outputOption, chunkOption, totalOption,
            dpiOption, diffPctOption, maxMaeOption, parallelOption, perPdfTimeoutOption, pageModeOption,
            pageManifestOption, passwordManifestOption, expectationManifestOption, extraOraclesOption, oraclePolicyOption,
            oracleCacheDirOption, noOracleCacheOption, exciseRenderCacheDirOption,
            progressIntervalOption, progressOutputOption, incrementalOutputOption, largePdfShardPagesOption,
        };

        command.SetAction(parseResult =>
        {
            var corpus = parseResult.GetValue(corpusArg)!;
            var output = parseResult.GetValue(outputOption)!;
            var chunk = parseResult.GetValue(chunkOption);
            var total = parseResult.GetValue(totalOption);
            var dpi = parseResult.GetValue(dpiOption);
            var diffPct = parseResult.GetValue(diffPctOption);
            var maxMae = parseResult.GetValue(maxMaeOption);
            var parallel = parseResult.GetValue(parallelOption);
            var pdfTimeoutMs = parseResult.GetValue(perPdfTimeoutOption);
            var pageModeRaw = parseResult.GetValue(pageModeOption) ?? "first";
            var pageManifestFile = parseResult.GetValue(pageManifestOption);
            var passwordManifestFile = parseResult.GetValue(passwordManifestOption);
            var expectationManifestFile = parseResult.GetValue(expectationManifestOption);
            var extraOraclesRaw = parseResult.GetValue(extraOraclesOption) ?? "ghostscript";
            AlwaysRunAllOracles = string.Equals(
                parseResult.GetValue(oraclePolicyOption), "always", StringComparison.OrdinalIgnoreCase);
            var oracleCacheDir = parseResult.GetValue(oracleCacheDirOption);
            var noOracleCache = parseResult.GetValue(noOracleCacheOption);
            var exciseRenderCacheDir = parseResult.GetValue(exciseRenderCacheDirOption);
            var progressIntervalSeconds = parseResult.GetValue(progressIntervalOption);
            var progressOutput = parseResult.GetValue(progressOutputOption);
            var incrementalOutput = parseResult.GetValue(incrementalOutputOption);
            var largePdfShardPages = parseResult.GetValue(largePdfShardPagesOption);

            if (parallel <= 0) parallel = Math.Max(1, Environment.ProcessorCount / 2);
            if (!TryParseCorpusPageMode(pageModeRaw, out var pageMode))
            {
                Console.Error.WriteLine($"Bad --page-mode '{pageModeRaw}'. Use first, sample, or all.");
                Environment.ExitCode = 1; return;
            }
            if (!TryParseCorpusExtraOracles(extraOraclesRaw, out var extraOracles, out var extraOracleError))
            {
                Console.Error.WriteLine(extraOracleError);
                Environment.ExitCode = 1; return;
            }

            if (!corpus.Exists)
            {
                Console.Error.WriteLine($"Corpus not found: {corpus.FullName}");
                Environment.ExitCode = 1; return;
            }
            if (total < 1 || chunk < 0 || chunk >= total)
            {
                Console.Error.WriteLine($"Bad chunk: --chunk {chunk} --total {total}");
                Environment.ExitCode = 1; return;
            }
            if (!Excise.ReferenceTools.MutoolReferenceRenderer.IsAvailable)
            {
                Console.Error.WriteLine("mutool not on PATH — install mupdf-tools");
                Environment.ExitCode = 2; return;
            }

            try
            {
                var pageManifest = LoadCorpusPageManifest(pageManifestFile);
                var passwordManifest = LoadCorpusPasswordManifest(passwordManifestFile);
                var expectationManifest = LoadCorpusExpectationManifest(expectationManifestFile);
                var ok = RunCorpusScan(corpus.FullName, output.FullName,
                    chunk, total, dpi, diffPct, maxMae, parallel, pdfTimeoutMs, pageMode, extraOracles,
                    pageManifest, passwordManifest, expectationManifest,
                    noOracleCache ? null : ResolveCorpusOracleCacheDir(oracleCacheDir),
                    exciseRenderCacheDir,
                    progressIntervalSeconds,
                    progressOutput?.FullName,
                    incrementalOutput,
                    largePdfShardPages);
                Environment.ExitCode = ok ? 0 : 1;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Error: {ex.Message}");
                Environment.ExitCode = 1;
            }
        });

        return command;
    }

    /// <summary>
    /// Walk the corpus's chunk-slice, render each PDF with excise and
    /// mutool, diff, and write a single JSON file. This is the supported
    /// path (driven by scripts/run-exploratory-corpus.sh); the xunit
    /// ExploratoryDifferentialTests.GenerateCorpusReportChunk it replaced
    /// was deleted once it was permanently skipped and fully mirrored here.
    /// </summary>
    internal static bool RunCorpusScan(
        string corpusDir, string outputPath,
        int chunkIndex, int chunkTotal,
        int dpi, double maxDiffFraction, double maxMae,
        int parallel, int pdfTimeoutMs, CorpusPageMode pageMode = CorpusPageMode.First,
        CorpusExtraOracles extraOracles = CorpusExtraOracles.Ghostscript,
        IReadOnlyDictionary<string, IReadOnlySet<int>>? pageManifest = null,
        IReadOnlyDictionary<string, string>? passwordManifest = null,
        IReadOnlyDictionary<CorpusPageKey, CorpusExpectedOutcome>? expectationManifest = null,
        DirectoryInfo? oracleCacheDir = null,
        DirectoryInfo? exciseRenderCacheDir = null,
        int progressIntervalSeconds = 30,
        string? progressOutputPath = null,
        bool incrementalOutput = false,
        int largePdfShardPages = 0)
    {
        var pdfs = DiscoverCorpusPdfs(corpusDir, chunkIndex, chunkTotal, pageManifest?.Keys);
        var workItems = OrderLargestFirst(ExpandCorpusWorkItems(pdfs, pageManifest, largePdfShardPages));
        var oracleCache = CreateOracleRenderCache(oracleCacheDir);
        var exciseRenderCache = CreateExciseRenderCache(exciseRenderCacheDir);
        var shardedPdfCount = workItems.Count - pdfs.Count;

        Console.Out.WriteLine(
            $"chunk {chunkIndex + 1}/{chunkTotal}: scanning {workItems.Count} work items from {pdfs.Count} PDFs in {corpusDir} " +
            $"({parallel}-way parallel, {pdfTimeoutMs}ms oracle timeout, page-mode={PageModeName(pageMode)}, " +
            $"page-manifest={(pageManifest is null ? "none" : pageManifest.Count.ToString())}, " +
            $"large-pdf-shards={(largePdfShardPages <= 0 ? "off" : $"{largePdfShardPages} pages, +{shardedPdfCount} work items")}, " +
            $"password-manifest={(passwordManifest is null ? "none" : passwordManifest.Count.ToString())}, " +
            $"expectation-manifest={(expectationManifest is null ? "none" : expectationManifest.Count.ToString())}, " +
            $"extra-oracles={ExtraOraclesName(extraOracles)}, " +
            $"oracle-cache={(oracleCache is null ? "off" : oracleCache.CacheDirectory)}, " +
            $"excise-cache={(exciseRenderCache is null ? "off" : exciseRenderCache.CacheDirectory)})");

        // Use a thread-safe collector. Order in the final JSON is
        // restored by sort-on-write since Parallel.ForEach completion
        // order is non-deterministic.
        var entries = new System.Collections.Concurrent.ConcurrentBag<CorpusScanEntry>();
        var activeProgress = new System.Collections.Concurrent.ConcurrentDictionary<string, CorpusScanProgress>(StringComparer.Ordinal);
        var scanStopwatch = Stopwatch.StartNew();
        long peakBytes = 0;
        int processed = 0;
        var resolvedProgressOutputPath = progressIntervalSeconds <= 0
            ? null
            : string.IsNullOrWhiteSpace(progressOutputPath)
                ? outputPath + ".progress.json"
                : progressOutputPath;
        var resolvedIncrementalOutputPath = progressIntervalSeconds <= 0 || !incrementalOutput
            ? null
            : outputPath;
        var progressReporter = StartCorpusScanProgressReporter(
            workItems.Count,
            entries,
            activeProgress,
            () => System.Threading.Volatile.Read(ref processed),
            () => System.Threading.Volatile.Read(ref peakBytes),
            rss => ObservePeakBytes(ref peakBytes, rss),
            scanStopwatch,
            progressIntervalSeconds,
            resolvedProgressOutputPath,
            chunkIndex,
            chunkTotal,
            pageMode,
            extraOracles,
            resolvedIncrementalOutputPath,
            corpusDir,
            pageManifest,
            passwordManifest,
            expectationManifest);

        var po = new ParallelOptions { MaxDegreeOfParallelism = parallel };
        try
        {
            // NoBuffering: a worker takes the next item when it is free, so the largest files, ordered first,
            // start first and the run does not end with one huge document working alone.
            Parallel.ForEach(
                System.Collections.Concurrent.Partitioner.Create(workItems, System.Collections.Concurrent.EnumerablePartitionerOptions.NoBuffering),
                po, corpusPdf =>
            {
                var pdf = corpusPdf.FullPath;
                var rel = corpusPdf.RelativePath;
                IReadOnlyList<CorpusScanEntry> pdfEntries;
                var pdfStopwatch = Stopwatch.StartNew();
                var progressKey = corpusPdf.WorkItemKey ?? rel;
                var progress = new CorpusScanProgress(progressKey);
                activeProgress[progressKey] = progress;
                try
                {
                    IReadOnlySet<int>? selectedPages = corpusPdf.SelectedPages;
                    if (selectedPages is null)
                        pageManifest?.TryGetValue(rel, out selectedPages);
                    string? userPassword = null;
                    if (passwordManifest != null)
                        TryGetCorpusPassword(passwordManifest, rel, out userPassword);
                    var wallBudgetMs = ComputeCorpusScanWallBudgetMs(
                        pdfTimeoutMs, pageMode, extraOracles, selectedPages);
                    // Pages land in `entries` as they complete, so a timeout or
                    // kill below keeps everything already finished (#879).
                    // Probe the oracles on any page excise refused, BEFORE it is
                    // published (#882). The failure paths inside ScanOnePdf all
                    // return before the comparison block, so without this every
                    // refusal carries null oracle statuses and the agreement
                    // classifier cannot tell "nobody could render it" from
                    // "only excise could not".
                    var task = Task.Run(() => ScanOnePdf(rel, pdf, dpi, maxDiffFraction, maxMae, pdfTimeoutMs,
                        pageMode, extraOracles, selectedPages, progress, userPassword, oracleCache, exciseRenderCache,
                        publish: e =>
                        {
                            if (NeedsRefusalProbe(e))
                                ProbeOraclesForRefusal(e, pdf, e.pageNumber, dpi, pdfTimeoutMs,
                                    userPassword, oracleCache);
                            ApplyRefusalCorroboration(e);
                            entries.Add(e);
                        }));
                    if (task.Wait(wallBudgetMs))
                    {
                        // Already published page by page — re-adding would
                        // duplicate every entry.
                        pdfEntries = Array.Empty<CorpusScanEntry>();
                    }
                    else
                    {
                        pdfStopwatch.Stop();
                        var snapshot = progress.Snapshot();
                        pdfEntries = new[]
                        {
                            new CorpusScanEntry
                            {
                                path = rel,
                                pageNumber = snapshot.PageNumber,
                                status = "TIMEOUT",
                                errorPhase = snapshot.Phase,
                                errorType = "WallClockTimeout",
                                elapsedMs = pdfStopwatch.ElapsedMilliseconds,
                                timeoutMs = wallBudgetMs,
                                diagnostic = $"{snapshot.Path}: {snapshot.Detail}",
                                errorMessage = $"Per-PDF budget {wallBudgetMs}ms exceeded during {snapshot.Phase}: {snapshot.Path}: {snapshot.Detail}",
                            },
                        };
                        // Note: the underlying ScanOne task may keep running
                        // until the process exits. That's acceptable here:
                        // we're not sharing state, and process exit at chunk
                        // end reaps the orphan.
                    }
                    foreach (var entry in pdfEntries)
                    {
                        // The TIMEOUT entry is synthesized here rather than by
                        // ScanOnePdf, so it needs the same probe (#882) — it is
                        // the page that exposed this whole gap.
                        if (NeedsRefusalProbe(entry))
                            ProbeOraclesForRefusal(entry, pdf, entry.pageNumber, dpi, pdfTimeoutMs,
                                userPassword, oracleCache);
                        ApplyRefusalCorroboration(entry);
                        entries.Add(entry);
                    }
                    int n = System.Threading.Interlocked.Increment(ref processed);

                    // Cheap RSS sample.
                    var rss = Environment.WorkingSet;
                    ObservePeakBytes(ref peakBytes, rss);

                    // Periodic GC to keep SkiaSharp's native memory bounded.
                    // Less aggressive than the serial version because parallel
                    // workers naturally interleave finalization.
                    if (n % 20 == 0)
                    {
                        GC.Collect();
                        GC.WaitForPendingFinalizers();
                    }
                }
                finally
                {
                    activeProgress.TryRemove(progressKey, out _);
                }
            });
        }
        finally
        {
            progressReporter?.Dispose();
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();

        // Sort entries by path so parallel completion order doesn't make
        // diffs noisy across runs, then annotate expectation-aware result
        // status before printing or serializing summaries.
        var sortedEntries = entries.OrderBy(e => e.path).ThenBy(e => e.pageNumber).ToList();
        ApplyCorpusExpectations(sortedEntries, expectationManifest);

        var counts = new Dictionary<string, int>();
        foreach (var e in sortedEntries)
        {
            counts.TryGetValue(e.status, out var c);
            counts[e.status] = c + 1;
        }

        Console.Out.WriteLine();
        foreach (var kv in counts.OrderByDescending(kv => kv.Value))
            Console.Out.WriteLine($"  {kv.Value,4}  {kv.Key}");
        if (expectationManifest is not null)
        {
            Console.Out.WriteLine("  result counts:");
            foreach (var kv in CountBy(sortedEntries.Select(entry => entry.resultStatus)).OrderByDescending(kv => kv.Value))
                Console.Out.WriteLine($"  {kv.Value,4}  {kv.Key}");
        }
        Console.Out.WriteLine($"  total processed: {entries.Count}");
        Console.Out.WriteLine($"  peak RSS: {peakBytes / 1024 / 1024} MB");
        var oracleCacheReport = oracleCache?.CreateReport() ?? CorpusOracleCacheReport.CreateDisabled();
        if (oracleCacheReport.enabled)
        {
            Console.Out.WriteLine(
                $"  oracle cache: {oracleCacheReport.hits} hits, {oracleCacheReport.misses} misses, " +
                $"{oracleCacheReport.writes} writes, {oracleCacheReport.errors} errors");
        }
        var exciseRenderCacheReport = exciseRenderCache?.CreateReport() ?? CorpusRenderCacheReport.CreateDisabled();
        if (exciseRenderCacheReport.enabled)
        {
            Console.Out.WriteLine(
                $"  excise render cache: {exciseRenderCacheReport.hits} hits, {exciseRenderCacheReport.misses} misses, " +
                $"{exciseRenderCacheReport.writes} writes, {exciseRenderCacheReport.errors} errors");
        }

        var report = new
        {
            generatedUtc = DateTime.UtcNow.ToString("o"),
            corpus = corpusDir,
            chunkIndex,
            chunkTotal,
            pageMode = PageModeName(pageMode),
            pageManifest = pageManifest is null ? null : new { pdfs = pageManifest.Count },
            passwordManifest = passwordManifest is null ? null : new { pdfs = passwordManifest.Count },
            expectationManifest = expectationManifest is null ? null : new { entries = expectationManifest.Count },
            extraOracles = ExtraOraclesName(extraOracles),
            counts,
            resultCounts = CountBy(sortedEntries.Select(entry => entry.resultStatus)),
            resultCategoryCounts = CountBy(sortedEntries.Select(GetCorpusResultCategory)),
            summary = BuildCorpusScanSummary(sortedEntries),
            total = entries.Count,
            pdfs = pdfs.Count,
            workItems = workItems.Count,
            largePdfShardPages = largePdfShardPages > 0 ? largePdfShardPages : (int?)null,
            peakRssBytes = peakBytes,
            oracleCache = oracleCacheReport,
            exciseRenderCache = exciseRenderCacheReport,
            entries = sortedEntries,
        };
        var json = System.Text.Json.JsonSerializer.Serialize(report,
            new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        File.WriteAllText(outputPath, json);
        Console.Out.WriteLine($"  wrote {outputPath}");
        return true;
    }

    /// <summary>
    /// Largest file first (then by path, so the order is the same on every run). The scan is dynamically
    /// scheduled and its results are sorted on write, so the order changes only WHEN each document is scanned:
    /// the 2026-10-17 full tier spent its last 5 minutes at 3,709 of 3,712 work items on one 160-page book
    /// working alone, because the alphabetically last file was the biggest.
    /// </summary>
    internal static IReadOnlyList<CorpusPdf> OrderLargestFirst(IReadOnlyList<CorpusPdf> items) =>
        items.OrderByDescending(i => { try { return new FileInfo(i.FullPath).Length; } catch (IOException) { return 0L; } })
             .ThenBy(i => i.WorkItemKey ?? i.RelativePath, StringComparer.Ordinal)
             .ToList();

    private static IReadOnlyList<CorpusPdf> ExpandCorpusWorkItems(
        IReadOnlyList<CorpusPdf> pdfs,
        IReadOnlyDictionary<string, IReadOnlySet<int>>? pageManifest,
        int largePdfShardPages)
    {
        if (pageManifest is null || largePdfShardPages <= 0)
            return pdfs;

        var workItems = new List<CorpusPdf>(pdfs.Count);
        foreach (var pdf in pdfs)
        {
            if (!pageManifest.TryGetValue(pdf.RelativePath, out var selectedPages) ||
                selectedPages.Count <= largePdfShardPages)
            {
                workItems.Add(pdf);
                continue;
            }

            var orderedPages = selectedPages.OrderBy(page => page).ToArray();
            for (var offset = 0; offset < orderedPages.Length; offset += largePdfShardPages)
            {
                var shardPages = orderedPages
                    .Skip(offset)
                    .Take(largePdfShardPages)
                    .ToHashSet();
                var firstPage = orderedPages[offset];
                var lastPage = orderedPages[Math.Min(offset + largePdfShardPages, orderedPages.Length) - 1];
                workItems.Add(pdf with
                {
                    SelectedPages = shardPages,
                    WorkItemKey = $"{pdf.RelativePath} pages {firstPage}-{lastPage}",
                });
            }
        }

        return workItems;
    }

    internal readonly record struct CorpusPdf(
        string FullPath,
        string RelativePath,
        IReadOnlySet<int>? SelectedPages = null,
        string? WorkItemKey = null);

    internal readonly record struct CorpusPageKey(string Path, int PageNumber);

    internal readonly record struct CorpusExpectedOutcome(
        string ExpectedStatus,
        string ExpectedErrorContains,
        string Note,
        string ExpectedResultStatus = "",
        string ExpectedResultCategory = "",
        string ExpectedResultReason = "");

    internal static IReadOnlyList<CorpusPdf> DiscoverCorpusPdfs(
        string corpusDir,
        int chunkIndex,
        int chunkTotal,
        IEnumerable<string>? includeRelativePaths = null)
    {
        HashSet<string>? include = includeRelativePaths is null
            ? null
            : new HashSet<string>(
                includeRelativePaths.Select(NormalizeManifestPath),
                StringComparer.Ordinal);

        // Keep this ordinal order in sync with scripts/run-exploratory-corpus.sh
        // isolated recovery for the flat pdf.js corpus. Culture-sensitive sorting
        // can select a different chunk slice and silently duplicate/miss PDFs in
        // merged reports. Use relative paths so nested corpora such as veraPDF
        // and Isartor keep stable, unique report paths.
        return Directory.EnumerateFiles(corpusDir, "*.pdf", SearchOption.AllDirectories)
            .Select(path => new CorpusPdf(path, NormalizeCorpusRelativePath(corpusDir, path)))
            .Where(pdf => include is null || include.Contains(pdf.RelativePath))
            .OrderBy(p => p.RelativePath, StringComparer.Ordinal)
            .Select((pdf, idx) => (pdf, idx))
            .Where(t => t.idx % chunkTotal == chunkIndex)
            .Select(t => t.pdf)
            .ToList();
    }

    private static string NormalizeCorpusRelativePath(string corpusDir, string pdfPath)
    {
        var relative = Path.GetRelativePath(corpusDir, pdfPath);
        return NormalizeManifestPath(relative);
    }

    private static IReadOnlyList<CorpusScanEntry> ScanOnePdf(
        string relPath, string pdfPath, int dpi,
        double maxDiffFraction, double maxMae, int oracleTimeoutMs,
        CorpusPageMode pageMode,
        CorpusExtraOracles extraOracles,
        IReadOnlySet<int>? selectedPages = null,
        CorpusScanProgress? progress = null,
        string? userPassword = null,
        OracleRenderCache? oracleCache = null,
        ExciseRenderCache? exciseRenderCache = null,
        Action<CorpusScanEntry>? publish = null)
    {
        // `publish` makes each page durable AS IT COMPLETES (#879).
        //
        // Without it this method returns its whole list only when the entire
        // PDF is done, so the shared collection the incremental writer
        // snapshots stays EMPTY for the duration. On a work item covering ~730
        // pages of the 10,000-page Isartor fixture that meant a chunk could
        // reach page 4,209 and still have "0 page results" durable — the exact
        // shape the incremental writer was added to prevent, one level further
        // in. Publishing per page is what actually delivers "an error on a
        // later page must not hide the results of the earlier ones".
        // EVERY entry this method produces must go through `publish`, because
        // the caller now treats the published stream as the record and ignores
        // the returned list. An early-return path that skipped it would drop
        // those entries entirely.
        IReadOnlyList<CorpusScanEntry> PublishAll(CorpusScanEntry[] produced)
        {
            foreach (var e in produced)
                publish?.Invoke(e);
            return produced;
        }

        PdfDocument? doc = null;
        int pageCount;
        var pdfStopwatch = Stopwatch.StartNew();
        try
        {
            progress?.Update("open", 0, "PdfDocument.Open");
            doc = userPassword is null
                ? PdfDocument.Open(pdfPath)
                : PdfDocument.Open(pdfPath, new PdfOpenOptions { UserPassword = userPassword });
            pageCount = doc.PageCount;
            if (pageCount == 0)
            {
                pdfStopwatch.Stop();
                return PublishAll(new[]
                {
                    new CorpusScanEntry
                    {
                        path = relPath,
                        pageNumber = 0,
                        pageCount = 0,
                        status = "EMPTY_DOC",
                        elapsedMs = pdfStopwatch.ElapsedMilliseconds,
                    },
                });
            }
        }
        catch (Exception ex)
        {
            return PublishAll(new[]
            {
                new CorpusScanEntry
                {
                    path = relPath,
                    pageNumber = 0,
                    status = ClassifyCorpusFailure(ex, CorpusFailurePhase.Open),
                    errorPhase = "open",
                    errorType = ex.GetType().Name,
                    errorMessage = Trunc(ex.Message, 200),
                    elapsedMs = pdfStopwatch.ElapsedMilliseconds,
                },
            });
        }

        using (doc)
        {
            var renderer = new SkiaRenderer();
            var entries = new List<CorpusScanEntry>();
            if (selectedPages is not null)
            {
                foreach (var invalidPage in selectedPages.Where(page => page > pageCount).OrderBy(page => page))
                {
                    var outOfRange = new CorpusScanEntry
                    {
                        path = relPath,
                        pageNumber = invalidPage,
                        pageCount = pageCount,
                        status = "INVALID_PAGE_NUMBER",
                        errorPhase = "page-select",
                        errorType = "ManifestPageOutOfRange",
                        errorMessage =
                            $"Page manifest requested page {invalidPage}, but the document has {pageCount} page(s).",
                    };
                    entries.Add(outOfRange);
                    publish?.Invoke(outOfRange);
                }
            }

            foreach (var pageNumber in SelectCorpusPages(pageCount, pageMode, selectedPages))
            {
                progress?.Update("page", pageNumber, $"page {pageNumber}/{pageCount}");
                var pageEntry = ScanOnePage(relPath, pdfPath, doc, renderer, pageNumber, dpi,
                    maxDiffFraction, maxMae, oracleTimeoutMs, extraOracles, progress, userPassword, oracleCache,
                    exciseRenderCache);
                entries.Add(pageEntry);
                // Durable immediately, not when the whole document finishes.
                publish?.Invoke(pageEntry);
            }
            pdfStopwatch.Stop();
            foreach (var entry in entries)
                entry.pdfElapsedMs = pdfStopwatch.ElapsedMilliseconds;
            return entries;
        }
    }
}
