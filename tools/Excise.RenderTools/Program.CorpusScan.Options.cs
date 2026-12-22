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
    internal sealed class CorpusOracleCacheReport
    {
        public static CorpusOracleCacheReport CreateDisabled() => new();

        public bool enabled { get; set; }
        public string? directory { get; set; }
        public long hits { get; set; }
        public long misses { get; set; }
        public long writes { get; set; }
        public long errors { get; set; }
    }

    internal sealed class CorpusRenderCacheReport
    {
        public static CorpusRenderCacheReport CreateDisabled() => new();

        public bool enabled { get; set; }
        public string? directory { get; set; }
        public long hits { get; set; }
        public long misses { get; set; }
        public long writes { get; set; }
        public long errors { get; set; }
    }

    internal sealed class CorpusScanSummary
    {
        public Dictionary<string, int> statusCounts { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> resultStatusCounts { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> resultCategoryCounts { get; set; } = new(StringComparer.Ordinal);
        public int nonPassCount { get; set; }
        public int resultNonPassCount { get; set; }
        public int expectedPassCount { get; set; }
        public int expectedFailCount { get; set; }
        public int trueDiffCount { get; set; }
        public int passOneCount { get; set; }
        // Pages where the ink-locality check ran but had too few comparable
        // oracles to form a majority, so it returned no blank-page verdict
        // (#976). "How many pages did the MISSING_CONTENT check silently skip"
        // was unknowable before this counter.
        public int localityQuorumShortCount { get; set; }
        // WHY those localityQuorumShortCount pages came up short (#989):
        // geometry-mismatch / oracle-timeout / oracle-refusal /
        // too-few-oracles-attempted, keyed by DetermineLocalityShortReason.
        // "No verdict" used to be one silent bucket; this is the breakdown
        // that says which pages are worth a longer timeout and which are not
        // answerable by this check no matter the budget.
        public Dictionary<string, int> localityShortReasonCounts { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> nonPassVisualHumanImpactCounts { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> nonPassVisualCategoryCounts { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> oracleDisagreementBuckets { get; set; } = new(StringComparer.Ordinal);
        public IReadOnlyList<CorpusScanPriorityEntry> topNonPass { get; set; } = Array.Empty<CorpusScanPriorityEntry>();
    }

    internal sealed class CorpusScanPriorityEntry
    {
        public string path { get; set; } = "";
        public int pageNumber { get; set; }
        public string status { get; set; } = "";
        public string? visualHumanImpact { get; set; }
        public string? visualCategory { get; set; }
        public string? bestOracle { get; set; }
        public double diffFraction { get; set; }
        public double mae { get; set; }
        public int? oracleComparisonPairs { get; set; }
        public int? oracleDisagreeingPairs { get; set; }
        public string oracleDisagreementBucket { get; set; } = "unmeasured";
        public double? oracleMeanMae { get; set; }
        public bool? referenceCenterAgreement { get; set; }
        public double? exciseReferenceCenterScore { get; set; }
        public double? oracleMeanCenterScore { get; set; }
        public int? exciseReferenceCenterRank { get; set; }
    }

    internal enum CorpusPageMode
    {
        First,
        Sample,
        All,
    }

    [Flags]
    internal enum CorpusExtraOracles
    {
        None = 0,
        Ghostscript = 1,
        PdfBox = 2,
        Pdfium = 4,
        /// <summary>Apple's renderer (#2333). Asked for by name; not part of All.</summary>
        Apple = 8,
        All = Ghostscript | PdfBox | Pdfium,
    }

    internal static int ComputeCorpusScanWallBudgetMs(
        int oracleTimeoutMs,
        CorpusPageMode pageMode,
        CorpusExtraOracles extraOracles,
        IReadOnlySet<int>? selectedPages = null)
    {
        var timeout = Math.Max(1_000, oracleTimeoutMs);
        var pages = EstimateCorpusScanPageCount(pageMode, selectedPages);

        // Each page always attempts excise, mutool, and pdftocairo. If the
        // primary references do not both pass, it can also run every enabled
        // escalation oracle. The outer budget is only a stuck-task backstop;
        // individual reference processes have their own stricter timeout and
        // should be allowed to return structured per-oracle TIMEOUT statuses.
        var renderSlotsPerPage = 3 + CountExtraOracles(extraOracles);
        var slackSlots = 2;
        var totalSlots = ((long)pages * renderSlotsPerPage) + slackSlots;
        var budget = totalSlots * timeout;
        return (int)Math.Clamp(budget, timeout * 2L, int.MaxValue);
    }

    private static int EstimateCorpusScanPageCount(
        CorpusPageMode pageMode,
        IReadOnlySet<int>? selectedPages)
    {
        if (selectedPages is not null)
        {
            var count = selectedPages.Count(page => page > 0);
            return Math.Max(1, count);
        }

        return pageMode switch
        {
            CorpusPageMode.Sample => 4,
            CorpusPageMode.All => 64,
            _ => 1,
        };
    }

    private static int CountExtraOracles(CorpusExtraOracles extraOracles)
    {
        var count = 0;
        if (extraOracles.HasFlag(CorpusExtraOracles.Ghostscript)) count++;
        if (extraOracles.HasFlag(CorpusExtraOracles.PdfBox)) count++;
        if (extraOracles.HasFlag(CorpusExtraOracles.Pdfium)) count++;
        if (extraOracles.HasFlag(CorpusExtraOracles.Apple)) count++;
        return count;
    }

    private static bool TryParseCorpusPageMode(string value, out CorpusPageMode mode)
    {
        switch (value.Trim().ToLowerInvariant())
        {
            case "first":
            case "page1":
            case "page-1":
                mode = CorpusPageMode.First;
                return true;
            case "sample":
            case "sampled":
                mode = CorpusPageMode.Sample;
                return true;
            case "all":
            case "all-pages":
                mode = CorpusPageMode.All;
                return true;
            default:
                mode = CorpusPageMode.First;
                return false;
        }
    }

    private static string PageModeName(CorpusPageMode mode) => mode switch
    {
        CorpusPageMode.First => "first",
        CorpusPageMode.Sample => "sample",
        CorpusPageMode.All => "all",
        _ => "first",
    };

    internal static bool TryParseCorpusExtraOracles(
        string value,
        out CorpusExtraOracles extraOracles,
        out string error)
    {
        extraOracles = CorpusExtraOracles.None;
        error = "";

        if (string.IsNullOrWhiteSpace(value))
            return true;

        foreach (var part in value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (part.ToLowerInvariant())
            {
                case "none":
                case "off":
                case "false":
                    extraOracles = CorpusExtraOracles.None;
                    break;
                case "ghostscript":
                case "ghostpdf":
                case "gs":
                    extraOracles |= CorpusExtraOracles.Ghostscript;
                    break;
                case "pdfbox":
                    extraOracles |= CorpusExtraOracles.PdfBox;
                    break;
                case "pdfium":
                    extraOracles |= CorpusExtraOracles.Pdfium;
                    break;
                case "apple":
                    extraOracles |= CorpusExtraOracles.Apple;
                    break;
                case "all":
                case "expanded":
                    extraOracles |= CorpusExtraOracles.All;
                    break;
                default:
                    error = $"Bad --extra-oracles '{value}'. Use none, ghostscript, pdfbox, pdfium, apple, or all.";
                    return false;
            }
        }

        return true;
    }

    private static string ExtraOraclesName(CorpusExtraOracles extraOracles)
    {
        if (extraOracles == CorpusExtraOracles.None)
            return "none";
        if (extraOracles == CorpusExtraOracles.All)
            return "all";

        var names = new List<string>();
        if (extraOracles.HasFlag(CorpusExtraOracles.Ghostscript)) names.Add("ghostscript");
        if (extraOracles.HasFlag(CorpusExtraOracles.PdfBox)) names.Add("pdfbox");
        if (extraOracles.HasFlag(CorpusExtraOracles.Pdfium)) names.Add("pdfium");
        if (extraOracles.HasFlag(CorpusExtraOracles.Apple)) names.Add("apple");
        return string.Join(",", names);
    }

    internal static IReadOnlyDictionary<string, IReadOnlySet<int>>? LoadCorpusPageManifest(FileInfo? manifestFile)
    {
        if (manifestFile is null)
            return null;

        if (!manifestFile.Exists)
            throw new FileNotFoundException("Page manifest not found.", manifestFile.FullName);

        var pagesByPath = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
        var lineNumber = 0;
        foreach (var rawLine in File.ReadLines(manifestFile.FullName))
        {
            lineNumber++;
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;

            var columns = rawLine.Split('\t');
            if (columns.Length < 2)
                throw new InvalidDataException($"{manifestFile.FullName}:{lineNumber}: expected path<TAB>pageNumber");

            if (lineNumber == 1 && columns[0].Equals("path", StringComparison.OrdinalIgnoreCase))
                continue;

            var path = NormalizeManifestPath(columns[0].Trim());
            if (path.Length == 0)
                throw new InvalidDataException($"{manifestFile.FullName}:{lineNumber}: path is empty");

            if (!int.TryParse(columns[1].Trim(), out var pageNumber) || pageNumber < 0)
                throw new InvalidDataException($"{manifestFile.FullName}:{lineNumber}: pageNumber must be a non-negative integer");

            if (!pagesByPath.TryGetValue(path, out var pages))
            {
                pages = new HashSet<int>();
                pagesByPath[path] = pages;
            }
            pages.Add(pageNumber);
        }

        return pagesByPath.ToDictionary(
            kvp => kvp.Key,
            kvp => (IReadOnlySet<int>)kvp.Value,
            StringComparer.Ordinal);
    }

    internal static IReadOnlyDictionary<string, string>? LoadCorpusPasswordManifest(FileInfo? manifestFile)
    {
        if (manifestFile is null)
            return null;

        if (!manifestFile.Exists)
            throw new FileNotFoundException("Password manifest not found.", manifestFile.FullName);

        var passwordsByPath = new Dictionary<string, string>(StringComparer.Ordinal);
        var lineNumber = 0;
        foreach (var rawLine in File.ReadLines(manifestFile.FullName))
        {
            lineNumber++;
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;

            var columns = rawLine.Split('\t');
            if (columns.Length < 2)
                throw new InvalidDataException($"{manifestFile.FullName}:{lineNumber}: expected path<TAB>userPassword");

            if (lineNumber == 1 && columns[0].Equals("path", StringComparison.OrdinalIgnoreCase))
                continue;

            var path = NormalizeManifestPath(columns[0].Trim());
            if (path.Length == 0)
                throw new InvalidDataException($"{manifestFile.FullName}:{lineNumber}: path is empty");

            passwordsByPath[path] = columns[1];
        }

        return passwordsByPath;
    }

    internal static IReadOnlyDictionary<CorpusPageKey, CorpusExpectedOutcome>? LoadCorpusExpectationManifest(FileInfo? manifestFile)
    {
        if (manifestFile is null)
            return null;

        if (!manifestFile.Exists)
            throw new FileNotFoundException("Expectation manifest not found.", manifestFile.FullName);

        var expectations = new Dictionary<CorpusPageKey, CorpusExpectedOutcome>();
        var lineNumber = 0;
        foreach (var rawLine in File.ReadLines(manifestFile.FullName))
        {
            lineNumber++;
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;

            var columns = rawLine.Split('\t');
            if (columns.Length < 3)
                throw new InvalidDataException($"{manifestFile.FullName}:{lineNumber}: expected path<TAB>pageNumber<TAB>expectedStatus");

            if (lineNumber == 1 && columns[0].Equals("path", StringComparison.OrdinalIgnoreCase))
                continue;

            var path = NormalizeManifestPath(columns[0].Trim());
            if (path.Length == 0)
                throw new InvalidDataException($"{manifestFile.FullName}:{lineNumber}: path is empty");

            if (!int.TryParse(columns[1].Trim(), out var pageNumber) || pageNumber < 0)
                throw new InvalidDataException($"{manifestFile.FullName}:{lineNumber}: pageNumber must be a non-negative integer");

            var expectedStatus = columns[2].Trim();
            if (expectedStatus.Length == 0)
                throw new InvalidDataException($"{manifestFile.FullName}:{lineNumber}: expectedStatus is empty");

            var expectedErrorContains = columns.Length > 3 ? columns[3].Trim() : string.Empty;
            var note = columns.Length > 4 ? columns[4].Trim() : string.Empty;
            var expectedResultStatus = columns.Length > 5 ? columns[5].Trim() : string.Empty;
            var expectedResultCategory = columns.Length > 6 ? columns[6].Trim() : string.Empty;
            var expectedResultReason = columns.Length > 7 ? columns[7].Trim() : string.Empty;
            expectations[new CorpusPageKey(path, pageNumber)] = new CorpusExpectedOutcome(
                expectedStatus,
                expectedErrorContains,
                note,
                expectedResultStatus,
                expectedResultCategory,
                expectedResultReason);
        }

        return expectations;
    }

    private static string NormalizeManifestPath(string path)
    {
        return path
            .Trim()
            .Replace(Path.DirectorySeparatorChar, '/')
            .Replace(Path.AltDirectorySeparatorChar, '/');
    }

    internal static IEnumerable<int> SelectCorpusPages(
        int pageCount,
        CorpusPageMode pageMode,
        IReadOnlySet<int>? selectedPages = null)
    {
        if (pageCount <= 0)
            yield break;

        if (selectedPages is not null)
        {
            var emitted = false;
            foreach (var page in selectedPages.Where(page => page > 0 && page <= pageCount).OrderBy(page => page))
            {
                emitted = true;
                yield return page;
            }

            // Page 0 records come from open-time failures or page-count probe
            // failures. If an all-page run can open such a file, render every
            // page so the coverage manifest stays complete; narrower modes still
            // render page 1 to advance focused parser-fix subsets.
            if (!emitted && selectedPages.Contains(0))
            {
                if (pageMode == CorpusPageMode.All)
                {
                    for (var page = 1; page <= pageCount; page++)
                        yield return page;
                }
                else
                {
                    yield return 1;
                }
            }

            yield break;
        }

        if (pageMode == CorpusPageMode.All)
        {
            for (var page = 1; page <= pageCount; page++)
                yield return page;
            yield break;
        }

        if (pageMode == CorpusPageMode.Sample)
        {
            foreach (var page in new[] { 1, 2, 5, 20 })
            {
                if (page <= pageCount)
                    yield return page;
            }
            yield break;
        }

        yield return 1;
    }
}
