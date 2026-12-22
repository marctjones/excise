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
using SkiaSharp;

namespace Excise.RenderTools;

partial class Program
{
    private static bool IsPassing(
        (double diff, double mae)? metrics,
        double maxDiffFraction,
        double maxMae)
    {
        if (metrics is not { } value)
            return false;

        return value.diff <= maxDiffFraction && value.mae <= maxMae;
    }

    private static string Trunc(string s, int n) =>
        s.Length <= n ? s : s.Substring(0, n) + "…";

    private static string? TruncNullable(string? value, int length)
        => string.IsNullOrEmpty(value) ? value : Trunc(value, length);

    internal static string BuildOracleDiagnostic(CorpusScanEntry entry)
    {
        var parts = new List<string>
        {
            FormatOracleDiagnostic("mutool", entry.mutoolStatus, entry.mutoolError),
            FormatOracleDiagnostic("pdftocairo", entry.cairoStatus, entry.cairoError),
        };
        if (entry.ghostscriptStatus != null)
            parts.Add(FormatOracleDiagnostic("ghostscript", entry.ghostscriptStatus, entry.ghostscriptError));
        if (entry.pdfboxStatus != null)
            parts.Add(FormatOracleDiagnostic("pdfbox", entry.pdfboxStatus, entry.pdfboxError));
        if (entry.pdfiumStatus != null)
            parts.Add(FormatOracleDiagnostic("pdfium", entry.pdfiumStatus, entry.pdfiumError));
        if (entry.appleStatus != null)
            parts.Add(FormatOracleDiagnostic("apple", entry.appleStatus, entry.appleError));
        return string.Join("; ", parts);
    }

    private static void ApplyRenderDiagnostics(CorpusScanEntry entry, IReadOnlyList<string> diagnostics)
    {
        if (diagnostics.Count == 0)
            return;

        entry.diagnostic = AppendDiagnostic(
            entry.diagnostic,
            "excise=" + string.Join("; ", diagnostics.Select(d => Trunc(d, 200))));
    }

    private static bool HasRecoveredMalformedContentDiagnostic(CorpusScanEntry entry)
        => entry.diagnostic?.Contains(
            ContentStreamReadWarning.ImageOnlyFilterInContentStreamCode,
            StringComparison.Ordinal) == true;

    internal static bool TryApplyRecoveredMalformedContentShortCircuit(
        CorpusScanEntry entry,
        Stopwatch pageStopwatch)
    {
        if (!HasRecoveredMalformedContentDiagnostic(entry))
            return false;

        pageStopwatch.Stop();
        entry.status = "RECOVERED_MALFORMED_CONTENT";
        entry.errorPhase = "render";
        entry.errorType = "RecoveredMalformedContent";
        entry.diagnostic = AppendDiagnostic(
            entry.diagnostic,
            "Skipped reference oracles because excise recovered malformed page content.");
        entry.elapsedMs = pageStopwatch.ElapsedMilliseconds;
        return true;
    }

    private static string AppendDiagnostic(string? existing, string detail)
    {
        if (string.IsNullOrWhiteSpace(existing))
            return detail;
        if (string.IsNullOrWhiteSpace(detail))
            return existing;
        return $"{existing}; {detail}";
    }

    private static string FormatOracleDiagnostic(string name, string? status, string? error)
        => $"{name}={status ?? "UNKNOWN"}" + FormatOracleError(error);

    private static string FormatOracleError(string? error)
        => string.IsNullOrWhiteSpace(error) ? "" : $" ({error})";

    internal enum CorpusFailurePhase
    {
        Open,
        Render,
    }

    private sealed class CorpusScanProgress
    {
        private readonly object _gate = new();
        private readonly string _path;
        private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
        private string _phase = "queued";
        private string _detail = "waiting to start";
        private int _pageNumber;
        private DateTime _updatedUtc = DateTime.UtcNow;

        public CorpusScanProgress(string path)
        {
            _path = path;
        }

        public void Update(string phase, int pageNumber, string detail)
        {
            lock (_gate)
            {
                _phase = phase;
                _pageNumber = pageNumber;
                _detail = detail;
                _updatedUtc = DateTime.UtcNow;
            }
        }

        public ProgressSnapshot Snapshot()
        {
            lock (_gate)
            {
                return new ProgressSnapshot(
                    _path,
                    _phase,
                    _pageNumber,
                    _detail,
                    _updatedUtc.ToString("o"),
                    _stopwatch.ElapsedMilliseconds);
            }
        }

        public readonly record struct ProgressSnapshot(
            string Path,
            string Phase,
            int PageNumber,
            string Detail,
            string UpdatedUtc,
            long ElapsedMs);
    }

    private static IDisposable? StartCorpusScanProgressReporter(
        int totalPdfs,
        System.Collections.Concurrent.ConcurrentBag<CorpusScanEntry> entries,
        System.Collections.Concurrent.ConcurrentDictionary<string, CorpusScanProgress> activeProgress,
        Func<int> getProcessedPdfs,
        Func<long> getPeakRssBytes,
        Action<long> observePeakRssBytes,
        Stopwatch scanStopwatch,
        int intervalSeconds,
        string? progressOutputPath,
        int chunkIndex,
        int chunkTotal,
        CorpusPageMode pageMode,
        CorpusExtraOracles extraOracles,
        string? incrementalOutputPath,
        string corpusDir,
        IReadOnlyDictionary<string, IReadOnlySet<int>>? pageManifest,
        IReadOnlyDictionary<string, string>? passwordManifest,
        IReadOnlyDictionary<CorpusPageKey, CorpusExpectedOutcome>? expectationManifest)
    {
        if (intervalSeconds <= 0)
            return null;

        var gate = new object();
        void Tick()
        {
            if (!System.Threading.Monitor.TryEnter(gate))
                return;
            try
            {
                WriteCorpusScanProgressSnapshot(
                    totalPdfs,
                    entries,
                    activeProgress,
                    getProcessedPdfs(),
                    getPeakRssBytes(),
                    observePeakRssBytes,
                    scanStopwatch,
                    progressOutputPath,
                    chunkIndex,
                    chunkTotal,
                    pageMode,
                    extraOracles,
                    incrementalOutputPath,
                    corpusDir,
                    pageManifest,
                    passwordManifest,
                    expectationManifest);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"warning: corpus progress heartbeat failed: {ex.Message}");
            }
            finally
            {
                System.Threading.Monitor.Exit(gate);
            }
        }

        var timer = new System.Threading.Timer(
            _ => Tick(),
            null,
            TimeSpan.FromSeconds(intervalSeconds),
            TimeSpan.FromSeconds(intervalSeconds));

        // Disposing a Timer does NOT wait for a tick that is already running,
        // so a late tick could write its partial snapshot AFTER the final,
        // complete report had been written — leaving a finished chunk's slice
        // marked partial=true with all its entries present. Observed on
        // pdfium chunk 8: 24 entries, same as its complete siblings, yet
        // flagged partial, which then made update-corpus-expectations.sh
        // refuse the whole report.
        //
        // Taking the same gate the tick holds guarantees any in-flight write
        // has finished before Dispose returns.
        return new ProgressReporterHandle(timer, gate);
    }

    /// <summary>
    /// Stops the heartbeat and waits for any in-flight tick, so the final
    /// report cannot be clobbered by a late partial write.
    /// </summary>
    private sealed class ProgressReporterHandle : IDisposable
    {
        private readonly System.Threading.Timer _timer;
        private readonly object _gate;

        public ProgressReporterHandle(System.Threading.Timer timer, object gate)
        {
            _timer = timer;
            _gate = gate;
        }

        public void Dispose()
        {
            _timer.Dispose();
            lock (_gate) { }   // barrier: returns only once no tick is running
        }
    }

    private static void WriteCorpusScanProgressSnapshot(
        int totalPdfs,
        System.Collections.Concurrent.ConcurrentBag<CorpusScanEntry> entries,
        System.Collections.Concurrent.ConcurrentDictionary<string, CorpusScanProgress> activeProgress,
        int processedPdfs,
        long peakRssBytes,
        Action<long> observePeakRssBytes,
        Stopwatch scanStopwatch,
        string? progressOutputPath,
        int chunkIndex,
        int chunkTotal,
        CorpusPageMode pageMode,
        CorpusExtraOracles extraOracles,
        string? incrementalOutputPath,
        string corpusDir,
        IReadOnlyDictionary<string, IReadOnlySet<int>>? pageManifest,
        IReadOnlyDictionary<string, string>? passwordManifest,
        IReadOnlyDictionary<CorpusPageKey, CorpusExpectedOutcome>? expectationManifest)
    {
        var currentRss = Environment.WorkingSet;
        observePeakRssBytes(currentRss);
        if (currentRss > peakRssBytes)
            peakRssBytes = currentRss;

        var snapshots = activeProgress.Values
            .Select(progress => progress.Snapshot())
            .OrderBy(snapshot => snapshot.Path, StringComparer.Ordinal)
            .ToArray();
        var completedEntries = entries.ToArray();
        var statusCounts = CountBy(completedEntries.Select(entry => entry.status));
        var elapsed = scanStopwatch.Elapsed;
        var activeText = snapshots.Length == 0
            ? "none"
            : string.Join("; ", snapshots.Select(snapshot =>
                $"{snapshot.Path} p{snapshot.PageNumber} {snapshot.Phase} ({snapshot.ElapsedMs / 1000}s)"));

        Console.Out.WriteLine(
            $"progress {processedPdfs}/{totalPdfs} work items, {completedEntries.Length} page results, " +
            $"active: {activeText}, elapsed {elapsed:hh\\:mm\\:ss}, peak RSS {peakRssBytes / 1024 / 1024} MB");
        Console.Out.Flush();

        if (string.IsNullOrWhiteSpace(progressOutputPath))
            return;

        var report = new
        {
            generatedUtc = DateTime.UtcNow.ToString("o"),
            chunkIndex,
            chunkTotal,
            pageMode = PageModeName(pageMode),
            extraOracles = ExtraOraclesName(extraOracles),
            elapsedMs = scanStopwatch.ElapsedMilliseconds,
            totalWorkItems = totalPdfs,
            processedWorkItems = processedPdfs,
            activePdfs = snapshots.Length,
            pageResults = completedEntries.Length,
            peakRssBytes,
            statusCounts,
            active = snapshots.Select(snapshot => new
            {
                path = snapshot.Path,
                pageNumber = snapshot.PageNumber,
                phase = snapshot.Phase,
                detail = snapshot.Detail,
                updatedUtc = snapshot.UpdatedUtc,
                elapsedMs = snapshot.ElapsedMs,
            }).ToArray(),
        };
        WriteJsonAtomically(progressOutputPath, report);

        if (!string.IsNullOrWhiteSpace(incrementalOutputPath))
        {
            var sortedEntries = completedEntries
                .OrderBy(entry => entry.path, StringComparer.Ordinal)
                .ThenBy(entry => entry.pageNumber)
                .ToList();
            ApplyCorpusExpectations(sortedEntries, expectationManifest);
            var partialReport = new
            {
                generatedUtc = DateTime.UtcNow.ToString("o"),
                partial = true,
                completed = false,
                corpus = corpusDir,
                chunkIndex,
                chunkTotal,
                pageMode = PageModeName(pageMode),
                pageManifest = pageManifest is null ? null : new { pdfs = pageManifest.Count },
                passwordManifest = passwordManifest is null ? null : new { pdfs = passwordManifest.Count },
                expectationManifest = expectationManifest is null ? null : new { entries = expectationManifest.Count },
                extraOracles = ExtraOraclesName(extraOracles),
                counts = CountBy(sortedEntries.Select(entry => entry.status)),
                resultCounts = CountBy(sortedEntries.Select(entry => entry.resultStatus)),
                resultCategoryCounts = CountBy(sortedEntries.Select(GetCorpusResultCategory)),
                summary = BuildCorpusScanSummary(sortedEntries),
                total = sortedEntries.Count,
                workItems = totalPdfs,
                processedWorkItems = processedPdfs,
                activePdfs = snapshots.Length,
                peakRssBytes,
                entries = sortedEntries,
            };
            WriteJsonAtomically(incrementalOutputPath, partialReport);
        }
    }

    private static void WriteJsonAtomically(string outputPath, object report)
    {
        var directory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        var tempPath = outputPath + ".tmp";
        var json = System.Text.Json.JsonSerializer.Serialize(report,
            new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, outputPath, overwrite: true);
    }

    private static void ObservePeakBytes(ref long peakBytes, long observedBytes)
    {
        while (true)
        {
            var current = System.Threading.Interlocked.Read(ref peakBytes);
            if (observedBytes <= current)
                return;

            if (System.Threading.Interlocked.CompareExchange(ref peakBytes, observedBytes, current) == current)
                return;
        }
    }

    internal static string ClassifyCorpusFailure(Exception ex, CorpusFailurePhase phase)
    {
        if (ex is Excise.Rendering.InvalidPageGeometryException)
            return "INVALID_PAGE_GEOMETRY";

        if (ex is Excise.Rendering.RenderResourceLimitException)
            return "RESOURCE_LIMIT";

        if (phase == CorpusFailurePhase.Open)
        {
            if (ex is PdfEncryptionNotSupportedException)
                return IsPasswordRequiredFailure(ex) ? "PASSWORD_REQUIRED" : "UNSUPPORTED_ENCRYPTED";

            if (ex is InvalidDataException && IsCompressionFailure(ex))
                return "UNSUPPORTED_COMPRESSION";

            if (ex is PdfParseException or InvalidDataException or OverflowException or FormatException)
                return "MALFORMED_PDF";

            return "PARSE_ERROR";
        }

        if (IsDecodeFailure(ex))
            return "DECODE_ERROR";

        return "RENDER_ERROR";
    }

    private static bool IsDecodeFailure(Exception ex)
    {
        for (Exception? current = ex; current != null; current = current.InnerException)
        {
            if (current is PdfParseException or InvalidDataException)
                return true;

            if (current is NotSupportedException &&
                current.Message.Contains("filter", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        var stack = ex.StackTrace ?? string.Empty;
        return stack.Contains("StreamDecompressor", StringComparison.Ordinal)
            || stack.Contains(".Filters.", StringComparison.Ordinal);
    }

    private static bool IsCompressionFailure(Exception ex)
    {
        for (Exception? current = ex; current != null; current = current.InnerException)
        {
            var message = current.Message;
            if (message.Contains("compression", StringComparison.OrdinalIgnoreCase)
                || message.Contains("compressed", StringComparison.OrdinalIgnoreCase)
                || message.Contains("deflate", StringComparison.OrdinalIgnoreCase)
                || message.Contains("zlib", StringComparison.OrdinalIgnoreCase)
                || message.Contains("unsupported filter", StringComparison.OrdinalIgnoreCase)
                || message.Contains("unsupported stream", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsPasswordRequiredFailure(Exception ex)
    {
        for (Exception? current = ex; current != null; current = current.InnerException)
        {
            var message = current.Message;
            if (message.Contains("password verification failed", StringComparison.OrdinalIgnoreCase)
                || message.Contains("requires a non-empty user password", StringComparison.OrdinalIgnoreCase)
                || message.Contains("requiring a non-empty user password", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    internal static void ApplyCorpusExpectations(
        IReadOnlyList<CorpusScanEntry> entries,
        IReadOnlyDictionary<CorpusPageKey, CorpusExpectedOutcome>? expectations)
    {
        foreach (var entry in entries)
        {
            entry.resultStatus = IsPassingRawStatus(entry.status) ? "PASS" : entry.status;

            if (expectations is null ||
                !TryGetCorpusExpectation(expectations, entry, out var expectation))
            {
                continue;
            }

            entry.expectedStatus = expectation.ExpectedStatus;
            entry.expectedErrorContains = expectation.ExpectedErrorContains;
            entry.expectedNote = expectation.Note;
            entry.expectedResultStatus = expectation.ExpectedResultStatus;
            entry.expectedResultCategory = expectation.ExpectedResultCategory;
            entry.expectedResultReason = expectation.ExpectedResultReason;

            if (!ExpectedStatusMatches(entry.status, expectation.ExpectedStatus))
            {
                entry.expectationResult = "FAIL";
                entry.expectationFailure = $"Expected status {expectation.ExpectedStatus}, got {entry.status}.";
                continue;
            }

            if (!ExpectedErrorMatches(entry, expectation.ExpectedErrorContains))
            {
                entry.expectationResult = "FAIL";
                entry.expectationFailure = $"Expected error text containing '{expectation.ExpectedErrorContains}'.";
                continue;
            }

            entry.expectationResult = "PASS";
            entry.resultStatus = string.IsNullOrWhiteSpace(expectation.ExpectedResultStatus)
                ? "PASS"
                : expectation.ExpectedResultStatus;
            entry.resultCategory = string.IsNullOrWhiteSpace(expectation.ExpectedResultCategory)
                ? InferCorpusResultCategory(entry)
                : expectation.ExpectedResultCategory;
            entry.resultReason = string.IsNullOrWhiteSpace(expectation.ExpectedResultReason)
                ? (string.IsNullOrWhiteSpace(expectation.Note) ? null : expectation.Note)
                : expectation.ExpectedResultReason;
        }
    }

    private static bool ExpectedStatusMatches(string actualStatus, string expectedStatus)
        => string.Equals(expectedStatus, "*", StringComparison.Ordinal) ||
           string.Equals(actualStatus, expectedStatus, StringComparison.Ordinal);

    private static bool TryGetCorpusExpectation(
        IReadOnlyDictionary<CorpusPageKey, CorpusExpectedOutcome> expectations,
        CorpusScanEntry entry,
        out CorpusExpectedOutcome expectation)
        => TryGetCorpusExpectation(expectations, entry.path, entry.pageNumber, out expectation);

    internal static bool TryGetCorpusExpectation(
        IReadOnlyDictionary<CorpusPageKey, CorpusExpectedOutcome> expectations,
        string path,
        int pageNumber,
        out CorpusExpectedOutcome expectation)
    {
        if (expectations.TryGetValue(new CorpusPageKey(path, pageNumber), out expectation))
            return true;

        if (!path.Contains('/', StringComparison.Ordinal) &&
            expectations.TryGetValue(new CorpusPageKey("pdfjs/" + path, pageNumber), out expectation))
        {
            return true;
        }

        const string pdfjsPrefix = "pdfjs/";
        if (path.StartsWith(pdfjsPrefix, StringComparison.Ordinal) &&
            expectations.TryGetValue(new CorpusPageKey(path[pdfjsPrefix.Length..], pageNumber), out expectation))
        {
            return true;
        }

        expectation = default;
        return false;
    }

    internal static bool TryGetCorpusPassword(
        IReadOnlyDictionary<string, string> passwords,
        string path,
        out string password)
    {
        if (passwords.TryGetValue(path, out password!))
            return true;

        if (!path.Contains('/', StringComparison.Ordinal) &&
            passwords.TryGetValue("pdfjs/" + path, out password!))
        {
            return true;
        }

        const string pdfjsPrefix = "pdfjs/";
        if (path.StartsWith(pdfjsPrefix, StringComparison.Ordinal) &&
            passwords.TryGetValue(path[pdfjsPrefix.Length..], out password!))
        {
            return true;
        }

        // The manifest also holds bare file names (itext/pdfium fixtures), which
        // excise's own CorpusPasswords matches by name; do the same, and let a
        // qualified entry match only the end of the path.
        var name = path[(path.LastIndexOf('/') + 1)..];
        foreach (var (key, value) in passwords)
        {
            var k = key.Replace('\\', '/');
            var bare = !k.Contains('/', StringComparison.Ordinal);
            if (bare ? string.Equals(k, name, StringComparison.OrdinalIgnoreCase)
                     : path.EndsWith(k, StringComparison.OrdinalIgnoreCase))
            {
                password = value;
                return true;
            }
        }

        password = string.Empty;
        return false;
    }

    private static bool IsPassingRawStatus(string status)
        => string.Equals(status, "PASS", StringComparison.Ordinal)
           || string.Equals(status, "PASS_ONE", StringComparison.Ordinal);

    private static bool ExpectedErrorMatches(CorpusScanEntry entry, string expectedErrorContains)
    {
        if (string.IsNullOrWhiteSpace(expectedErrorContains))
            return true;

        return (entry.errorMessage?.Contains(expectedErrorContains, StringComparison.Ordinal) ?? false)
               || (entry.diagnostic?.Contains(expectedErrorContains, StringComparison.Ordinal) ?? false);
    }

    private static string InferCorpusResultCategory(CorpusScanEntry entry)
    {
        // #1384 Part A: the two prior names (PASS_ONE_SEMANTIC_OK,
        // ACCEPTED_DEGENERATE_INPUT) both asserted a triage judgement this
        // method never makes -- it relabels a raw status, nothing more. Two
        // PDFium rows read as already-reviewed under the old names and turned
        // out to be real defects (#1381, #1382). These names describe what
        // the code actually did: classified the status, did not review it.
        if (string.Equals(entry.status, "PASS_ONE", StringComparison.Ordinal))
            return "PASS_ONE_UNREVIEWED";

        if (IsPassingRawStatus(entry.status))
            return "PASS";

        return "NON_PASS_UNREVIEWED";
    }

    internal static CorpusScanSummary BuildCorpusScanSummary(IReadOnlyList<CorpusScanEntry> entries)
    {
        var nonPass = entries
            .Where(entry => !string.Equals(entry.status, "PASS", StringComparison.Ordinal))
            .ToArray();

        return new CorpusScanSummary
        {
            statusCounts = CountBy(entries.Select(entry => entry.status)),
            resultStatusCounts = CountBy(entries.Select(GetCorpusResultStatus)),
            resultCategoryCounts = CountBy(entries.Select(GetCorpusResultCategory)),
            nonPassCount = nonPass.Length,
            resultNonPassCount = entries.Count(entry => !string.Equals(GetCorpusResultStatus(entry), "PASS", StringComparison.Ordinal)),
            expectedPassCount = entries.Count(entry => string.Equals(entry.expectationResult, "PASS", StringComparison.Ordinal)),
            expectedFailCount = entries.Count(entry => string.Equals(entry.expectationResult, "FAIL", StringComparison.Ordinal)),
            trueDiffCount = nonPass.Count(entry => string.Equals(entry.status, "DIFF", StringComparison.Ordinal)),
            passOneCount = nonPass.Count(entry => string.Equals(entry.status, "PASS_ONE", StringComparison.Ordinal)),
            localityQuorumShortCount = entries.Count(entry =>
                entry.comparableOracles is { } comparable &&
                comparable < MinComparableOraclesForLocalityMajority),
            localityShortReasonCounts = CountBy(entries
                .Where(entry => entry.comparableOracles is { } comparable &&
                    comparable < MinComparableOraclesForLocalityMajority)
                .Select(entry => NormalizeSummaryValue(entry.localityShortReason))),
            nonPassVisualHumanImpactCounts = CountBy(nonPass.Select(entry => NormalizeSummaryValue(entry.visualHumanImpact))),
            nonPassVisualCategoryCounts = CountBy(nonPass.Select(entry => NormalizeSummaryValue(entry.visualCategory))),
            oracleDisagreementBuckets = CountBy(entries.Select(GetOracleDisagreementBucket)),
            topNonPass = nonPass
                .OrderBy(GetCorpusScanPriorityRank)
                .ThenBy(entry => entry.path, StringComparer.Ordinal)
                .ThenBy(entry => entry.pageNumber)
                .Take(50)
                .Select(ToPriorityEntry)
                .ToArray(),
        };
    }

    private static Dictionary<string, int> CountBy(IEnumerable<string> values)
    {
        return values
            .GroupBy(value => value, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
    }

    private static string NormalizeSummaryValue(string? value)
        => string.IsNullOrWhiteSpace(value) ? "unclassified" : value;

    private static string GetCorpusResultStatus(CorpusScanEntry entry)
        => string.IsNullOrWhiteSpace(entry.resultStatus) || string.Equals(entry.resultStatus, "UNKNOWN", StringComparison.Ordinal)
            ? (IsPassingRawStatus(entry.status) ? "PASS" : entry.status)
            : entry.resultStatus;

    private static string GetCorpusResultCategory(CorpusScanEntry entry)
        => string.IsNullOrWhiteSpace(entry.resultCategory) ? "unclassified" : entry.resultCategory;

    private static string GetOracleDisagreementBucket(CorpusScanEntry entry)
    {
        if (entry.oracleComparisonPairs is not { } pairs || pairs <= 0
            || entry.oracleDisagreeingPairs is not { } disagreeing)
            return "unmeasured";

        if (disagreeing <= 0)
            return "none";

        return disagreeing >= pairs ? "all" : "some";
    }

    /// <summary>
    /// Attributes a comparableOracles shortfall (#989, follow-up to #976) to
    /// one of a handful of causes, purely from the per-oracle status fields
    /// already on the entry — no new rendering, no new comparison.
    ///
    /// "geometry-mismatch" is the CLAUDE.md-documented case: enough oracles
    /// rendered (mutoolStatus/cairoStatus/ghostscriptStatus/pdfboxStatus/
    /// pdfiumStatus all "OK") that comparableOracles could have reached
    /// quorum on render success alone, so the shortfall must be geometry — an
    /// oracle rasterized a different page box (commonly /MediaBox vs
    /// /CropBox) and got no vote. This is NOT a bug to chase: it is not
    /// answerable by tile locality regardless of budget, and measured
    /// instances (5 of 5 checked on the pdf.js corpus, 2026-08-16) confirm
    /// excise sides with the CropBox-honoring majority (mutool, pdfium),
    /// which is the spec-correct rendering, not the odd one out.
    ///
    /// "oracle-timeout" is the one that IS fixable by budget: at least one
    /// oracle hit the wall-clock limit and too few others rendered OK to
    /// reach quorum without it. issue19517.pdf is the measured case — mutool,
    /// pdftocairo and Ghostscript all report TIMEOUT at the same ~15000ms
    /// --pdf-timeout-ms ceiling, and mutool alone finishes in ~32s when run
    /// without that ceiling, so a real verdict exists and the scan just
    /// didn't wait for it.
    /// </summary>
    internal static string DetermineLocalityShortReason(CorpusScanEntry entry, int comparableOracleCount)
    {
        var statuses = new[]
        {
            entry.mutoolStatus, entry.cairoStatus, entry.ghostscriptStatus,
            entry.pdfboxStatus, entry.pdfiumStatus, entry.appleStatus,
        };
        var okCount = statuses.Count(s => string.Equals(s, "OK", StringComparison.Ordinal));
        var timedOut = statuses.Any(s => string.Equals(s, "TIMEOUT", StringComparison.Ordinal));
        var attemptedCount = statuses.Count(s => s != null);

        if (timedOut && okCount < MinComparableOraclesForLocalityMajority)
            return "oracle-timeout";
        if (okCount >= MinComparableOraclesForLocalityMajority)
            return "geometry-mismatch";
        if (attemptedCount < MinComparableOraclesForLocalityMajority)
            return "too-few-oracles-attempted";
        return "oracle-refusal";
    }

    private static int GetCorpusScanPriorityRank(CorpusScanEntry entry)
    {
        // #1397 fix-next ranking bug: three pdf20 pages where excise draws NONE of the
        // reference's ink (missingInkTiles == referenceInkedTiles, a 100% miss) ranked
        // dead last, below EMPTY_DOC and PASSWORD_REQUIRED, because their visualHumanImpact
        // was computed against a BLANK oracle (the min-over-oracles headline elected the
        // one reference that also rendered nothing, #1397 item (a)) and MISSING_CONTENT had
        // no entry in statusRank so it fell to the generic `_ => 4`. A sibling status with
        // the identical shape, EXCISE_SIDE_GAP, already carries the comment "the one class
        // that is unambiguously an excise defect" -- MISSING_CONTENT deserves the same rank,
        // for the same reason.
        //
        // When the tile-locality vote actually ran (referenceInkedTiles > 0), derive
        // impact from the FRACTION OF THE REFERENCE'S OWN INK excise is missing rather than
        // from visualHumanImpact's page-wide diff against a possibly-blank bestOracle. This
        // is the majority-vote number the classifier already computed (#932/#976); it does
        // not depend on which single oracle diffFraction happened to pick.
        static int MissingFractionRank(double frac) => frac switch
        {
            >= 0.5 => 0,
            >= 0.2 => 1,
            > 0 => 2,
            _ => 3,
        };
        var impactRank = (entry.referenceInkedTiles is > 0 && entry.missingInkTiles is not null)
            ? MissingFractionRank((double)entry.missingInkTiles.Value / entry.referenceInkedTiles.Value)
            : entry.visualHumanImpact switch
            {
                "high" => 0,
                "medium" => 1,
                "low" => 2,
                "none" => 3,
                _ => StatusFallbackPriorityRank(entry.status),
            };

        var statusRank = entry.status switch
        {
            "DIFF" => 0,
            // An oracle rendered a page excise refused — the one class that is
            // unambiguously an excise defect (#907).
            "EXCISE_SIDE_GAP" => 0,
            // excise rendered nothing where the reference majority has ink — the same
            // unambiguous shape as EXCISE_SIDE_GAP, just discovered the other direction.
            "MISSING_CONTENT" => 0,
            "TIMEOUT" => 1,
            "RESOURCE_LIMIT" => 1,
            "INVALID_PAGE_GEOMETRY" => 1,
            "MALFORMED_PDF" => 2,
            "DECODE_ERROR" => 2,
            "RENDER_ERROR" => 2,
            "PASS_ONE" => 3,
            _ => 4,
        };

        return impactRank * 10 + statusRank;
    }

    private static int StatusFallbackPriorityRank(string? status) => status switch
    {
        "EXCISE_SIDE_GAP" => 0,
        "TIMEOUT" => 0,
        "RESOURCE_LIMIT" => 0,
        "INVALID_PAGE_GEOMETRY" => 0,
        "MALFORMED_PDF" => 1,
        "DECODE_ERROR" => 1,
        "RENDER_ERROR" => 1,
        "PASS_ONE" => 3,
        _ => 2,
    };

    private static CorpusScanPriorityEntry ToPriorityEntry(CorpusScanEntry entry)
        => new()
        {
            path = entry.path,
            pageNumber = entry.pageNumber,
            status = entry.status,
            visualHumanImpact = entry.visualHumanImpact,
            visualCategory = entry.visualCategory,
            bestOracle = entry.bestOracle,
            diffFraction = entry.diffFraction,
            mae = entry.mae,
            oracleComparisonPairs = entry.oracleComparisonPairs,
            oracleDisagreeingPairs = entry.oracleDisagreeingPairs,
            oracleDisagreementBucket = GetOracleDisagreementBucket(entry),
            oracleMeanMae = entry.oracleMeanMae,
            referenceCenterAgreement = entry.referenceCenterAgreement,
            exciseReferenceCenterScore = entry.exciseReferenceCenterScore,
            oracleMeanCenterScore = entry.oracleMeanCenterScore,
            exciseReferenceCenterRank = entry.exciseReferenceCenterRank,
        };
}
