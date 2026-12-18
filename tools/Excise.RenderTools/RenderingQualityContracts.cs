using System.CommandLine;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Excise.RenderTools;

partial class Program
{
    private const string RenderingQualityUnknown = "UNKNOWN";
    private const string PassOneReviewNotApplicable = "NOT_PASS_ONE";
    private const string PassOneReviewAccepted = "ACCEPTED_PASS_ONE";
    private const string PassOneReviewUnreviewed = "UNREVIEWED_PASS_ONE";
    private const string PassOneReviewRejected = "REJECTED_PASS_ONE";

    // #1519. Until 2026-09-16 this flag only relabelled uncontracted pages and
    // the scan's exit code was `missingContractPages == 0` — so an expectation
    // departure, a quality FAIL, a MISSING_CONTENT or an EXCISE_SIDE_GAP all
    // exited 0 while the row's note claimed it "fails on departure". The flag
    // is now what ARMS the verdict; see EvaluateRenderingQualityVerdict.
    private const string StrictContractsOptionDescription =
        "Gate the run on the contracts: a page departing from its pinned " +
        "ExpectedRawStatus, a scanned page with no contract, a contract page " +
        "that was never scanned, a release/quality FAIL, or a raw " +
        "EXCISE_SIDE_GAP each make the command exit non-zero (#1519). " +
        "Without it the scan only reports.";

    /// <summary>
    /// The keys for encrypted contract pages (#2258). Without them every encrypted page reports
    /// PASSWORD_REQUIRED and is judged against its contract without any renderer seeing it.
    /// Explicit file wins; otherwise tests/corpus-passwords.tsv, looked up from the working directory
    /// and then the tool's own location, so a worktree run finds its own copy.
    /// </summary>
    internal static IReadOnlyDictionary<string, string>? ResolveDefaultPasswordManifest(FileInfo? explicitFile, bool optOut)
    {
        if (optOut)
            return null;
        if (explicitFile is not null)
            return LoadCorpusPasswordManifest(explicitFile);
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, "tests", "corpus-passwords.tsv");
                if (File.Exists(candidate))
                    return LoadCorpusPasswordManifest(new FileInfo(candidate));
            }
        }
        Console.Error.WriteLine("tests/corpus-passwords.tsv not found; encrypted pages will report PASSWORD_REQUIRED. Pass --password-manifest or --no-password-manifest.");
        return null;
    }

    internal static IReadOnlyDictionary<string, string>? MergePasswordManifests(
        IReadOnlyDictionary<string, string>? manifest,
        IReadOnlyDictionary<string, string>? contractPasswords)
    {
        if (manifest is null) return contractPasswords;
        if (contractPasswords is null) return manifest;
        var merged = new Dictionary<string, string>(manifest, StringComparer.Ordinal);
        foreach (var (path, password) in contractPasswords)
            merged[path] = password;
        return merged;
    }

    static Command CreateRenderQualityScanCommand()
    {
        var corpusArg = new Argument<DirectoryInfo>("corpus") { Description = "Directory of PDFs to scan" };
        var outputOption = new Option<FileInfo>("--output")
        {
            Description = "Output JSON path",
            Required = true,
        };
        var contractsOption = new Option<DirectoryInfo>("--contracts")
        {
            Description = "Directory containing per-PDF rendering quality contract JSON files",
            DefaultValueFactory = _ => new DirectoryInfo("test-pdfs/rendering-contracts"),
        };
        var passwordManifestOption = new Option<FileInfo?>("--password-manifest")
        {
            Description = "TSV of corpus-relative PDF passwords (path<TAB>userPassword). Defaults to tests/corpus-passwords.tsv found from the working directory or the tool's location (#2258); a password written in a contract wins over the manifest.",
        };
        var noPasswordManifestOption = new Option<bool>("--no-password-manifest")
        {
            Description = "Do not read any password manifest: encrypted pages report PASSWORD_REQUIRED without being rendered.",
            DefaultValueFactory = _ => false,
        };
        var contractPathContainsOption = new Option<string?>("--contract-path-contains")
        {
            Description = "Only scan contracts whose normalized PDF path contains this text.",
        };
        var contractRootCauseOption = new Option<string?>("--contract-root-cause")
        {
            Description = "Only scan contracts/pages whose root-cause value contains this text.",
        };
        var contractOwnerOption = new Option<string?>("--contract-owner")
        {
            Description = "Only scan contracts whose Owner contains this text.",
        };
        var contractIssueOption = new Option<int?>("--contract-issue")
        {
            Description = "Only scan contracts/pages linked to this GitHub issue number.",
        };
        var pageModeOption = new Option<string>("--page-mode")
        {
            Description = "Pages to compare: first, sample, or all.",
            DefaultValueFactory = _ => "all",
        };
        var extraOraclesOption = new Option<string>("--oracles")
        {
            Description = "Reference oracles: none, ghostscript, pdfbox, pdfium, or all (comma-separated).",
            DefaultValueFactory = _ => "all",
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
            Description = "Concurrent PDFs. 0 = auto (ProcessorCount/2).",
            DefaultValueFactory = _ => 0,
        };
        var perPdfTimeoutOption = new Option<int>("--pdf-timeout-ms")
        {
            Description = "Timeout budget per PDF/oracle render.",
            DefaultValueFactory = _ => 120_000,
        };
        var strictContractsOption = new Option<bool>("--strict-contracts")
        {
            Description = StrictContractsOptionDescription,
            DefaultValueFactory = _ => false,
        };
        var rawOutputOption = new Option<FileInfo?>("--raw-output")
        {
            Description = "Optional path for the underlying raw corpus-scan report.",
        };
        var oracleCacheDirOption = new Option<DirectoryInfo?>("--oracle-cache-dir")
        {
            Description = "Directory for cached third-party oracle PNGs.",
        };
        var noOracleCacheOption = new Option<bool>("--no-oracle-cache")
        {
            Description = "Disable the third-party oracle render cache.",
            DefaultValueFactory = _ => false,
        };
        var exciseRenderCacheDirOption = new Option<DirectoryInfo?>("--excise-render-cache-dir")
        {
            Description = "Directory for cached excise-rendered PNGs.",
        };
        var oraclePolicyOption = new Option<string>("--oracle-policy")
        {
            Description = "escalate (default: extra oracles only on primary disagreement) or always (every oracle on every page).",
            DefaultValueFactory = _ => "escalate",
        };
        var progressIntervalOption = new Option<int>("--progress-interval-seconds")
        {
            Description = "Emit raw corpus-scan heartbeat progress every N seconds. 0 disables heartbeat output.",
            DefaultValueFactory = _ => 30,
        };
        var progressOutputOption = new Option<FileInfo?>("--progress-output")
        {
            Description = "Optional JSON sidecar for heartbeat progress. Defaults to <raw-output>.progress.json when heartbeat is enabled.",
        };
        var incrementalRawOutputOption = new Option<bool>("--incremental-raw-output")
        {
            Description = "Rewrite --raw-output with completed page results on each heartbeat so interrupted long runs leave usable data.",
            DefaultValueFactory = _ => false,
        };
        var largePdfShardPagesOption = new Option<int>("--large-pdf-shard-pages")
        {
            Description = "Split page-manifest PDFs with more than N selected pages into independent work items. 0 disables sharding.",
            DefaultValueFactory = _ => 0,
        };

        var command = new Command(
            "render-quality-scan",
            "Render corpus PDFs with contract-driven quality/release classification")
        {
            corpusArg,
            outputOption,
            contractsOption,
            passwordManifestOption,
            noPasswordManifestOption,
            contractPathContainsOption,
            contractRootCauseOption,
            contractOwnerOption,
            contractIssueOption,
            pageModeOption,
            extraOraclesOption,
            dpiOption,
            diffPctOption,
            maxMaeOption,
            parallelOption,
            perPdfTimeoutOption,
            strictContractsOption,
            rawOutputOption,
            oracleCacheDirOption,
            noOracleCacheOption,
            exciseRenderCacheDirOption,
            oraclePolicyOption,
            progressIntervalOption,
            progressOutputOption,
            incrementalRawOutputOption,
            largePdfShardPagesOption,
        };

        command.SetAction(parseResult =>
        {
            var corpus = parseResult.GetValue(corpusArg)!;
            var output = parseResult.GetValue(outputOption)!;
            var contracts = parseResult.GetValue(contractsOption)!;
            var passwordManifestFile = parseResult.GetValue(passwordManifestOption);
            var noPasswordManifest = parseResult.GetValue(noPasswordManifestOption);
            var contractPathContains = parseResult.GetValue(contractPathContainsOption);
            var contractRootCause = parseResult.GetValue(contractRootCauseOption);
            var contractOwner = parseResult.GetValue(contractOwnerOption);
            var contractIssue = parseResult.GetValue(contractIssueOption);
            var pageModeRaw = parseResult.GetValue(pageModeOption) ?? "all";
            var extraOraclesRaw = parseResult.GetValue(extraOraclesOption) ?? "all";
            AlwaysRunAllOracles = string.Equals(
                parseResult.GetValue(oraclePolicyOption), "always", StringComparison.OrdinalIgnoreCase);
            var dpi = parseResult.GetValue(dpiOption);
            var maxDiffFraction = parseResult.GetValue(diffPctOption);
            var maxMae = parseResult.GetValue(maxMaeOption);
            var parallel = parseResult.GetValue(parallelOption);
            var pdfTimeoutMs = parseResult.GetValue(perPdfTimeoutOption);
            var strictContracts = parseResult.GetValue(strictContractsOption);
            var rawOutput = parseResult.GetValue(rawOutputOption);
            var oracleCacheDir = parseResult.GetValue(oracleCacheDirOption);
            var noOracleCache = parseResult.GetValue(noOracleCacheOption);
            var exciseRenderCacheDir = parseResult.GetValue(exciseRenderCacheDirOption);
            var progressIntervalSeconds = parseResult.GetValue(progressIntervalOption);
            var progressOutput = parseResult.GetValue(progressOutputOption);
            var incrementalRawOutput = parseResult.GetValue(incrementalRawOutputOption);
            var largePdfShardPages = parseResult.GetValue(largePdfShardPagesOption);

            if (parallel <= 0) parallel = Math.Max(1, Environment.ProcessorCount / 2);
            if (!TryParseCorpusPageMode(pageModeRaw, out var pageMode))
            {
                Console.Error.WriteLine($"Bad --page-mode '{pageModeRaw}'. Use first, sample, or all.");
                Environment.ExitCode = 1;
                return;
            }
            if (!TryParseCorpusExtraOracles(extraOraclesRaw, out var extraOracles, out var extraOracleError))
            {
                Console.Error.WriteLine(extraOracleError);
                Environment.ExitCode = 1;
                return;
            }
            if (!corpus.Exists)
            {
                Console.Error.WriteLine($"Corpus not found: {corpus.FullName}");
                Environment.ExitCode = 1;
                return;
            }
            if (!contracts.Exists)
            {
                Console.Error.WriteLine($"Rendering quality contracts not found: {contracts.FullName}");
                Environment.ExitCode = 1;
                return;
            }

            try
            {
                var keys = ResolveDefaultPasswordManifest(passwordManifestFile, noPasswordManifest);
                var ok = RunRenderQualityScan(
                    corpus.FullName,
                    contracts.FullName,
                    output.FullName,
                    rawOutput?.FullName,
                    dpi,
                    maxDiffFraction,
                    maxMae,
                    parallel,
                    pdfTimeoutMs,
                    pageMode,
                    extraOracles,
                    strictContracts,
                    noOracleCache ? null : ResolveCorpusOracleCacheDir(oracleCacheDir),
                    exciseRenderCacheDir,
                    progressIntervalSeconds,
                    progressOutput?.FullName,
                    incrementalRawOutput,
                    largePdfShardPages,
                    new RenderingQualityContractFilter(
                        contractPathContains,
                        contractRootCause,
                        contractOwner,
                        contractIssue),
                    keys);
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

    static Command CreateRenderQualityClassifyCommand()
    {
        var rawReportArg = new Argument<FileInfo>("raw-report") { Description = "Existing corpus-scan JSON report" };
        var outputOption = new Option<FileInfo>("--output")
        {
            Description = "Output quality JSON path",
            Required = true,
        };
        var contractsOption = new Option<DirectoryInfo>("--contracts")
        {
            Description = "Directory containing per-PDF rendering quality contract JSON files",
            DefaultValueFactory = _ => new DirectoryInfo("test-pdfs/rendering-contracts"),
        };
        var strictContractsOption = new Option<bool>("--strict-contracts")
        {
            Description = StrictContractsOptionDescription,
            DefaultValueFactory = _ => false,
        };

        var command = new Command(
            "render-quality-classify",
            "Apply rendering quality contracts to an existing raw corpus-scan JSON report")
        {
            rawReportArg,
            outputOption,
            contractsOption,
            strictContractsOption,
        };

        command.SetAction(parseResult =>
        {
            var rawReport = parseResult.GetValue(rawReportArg)!;
            var output = parseResult.GetValue(outputOption)!;
            var contracts = parseResult.GetValue(contractsOption)!;
            var strictContracts = parseResult.GetValue(strictContractsOption);

            if (!rawReport.Exists)
            {
                Console.Error.WriteLine($"Raw corpus report not found: {rawReport.FullName}");
                Environment.ExitCode = 1;
                return;
            }
            if (!contracts.Exists)
            {
                Console.Error.WriteLine($"Rendering quality contracts not found: {contracts.FullName}");
                Environment.ExitCode = 1;
                return;
            }

            try
            {
                var ok = RunRenderQualityClassify(
                    rawReport.FullName,
                    contracts.FullName,
                    output.FullName,
                    strictContracts);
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

    internal static bool RunRenderQualityScan(
        string corpusDir,
        string contractsDir,
        string outputPath,
        string? rawOutputPath,
        int dpi,
        double maxDiffFraction,
        double maxMae,
        int parallel,
        int pdfTimeoutMs,
        CorpusPageMode pageMode,
        CorpusExtraOracles extraOracles,
        bool strictContracts,
        DirectoryInfo? oracleCacheDir,
        DirectoryInfo? exciseRenderCacheDir,
        int progressIntervalSeconds = 30,
        string? progressOutputPath = null,
        bool incrementalRawOutput = false,
        int largePdfShardPages = 0,
        RenderingQualityContractFilter? contractFilter = null,
        IReadOnlyDictionary<string, string>? manifestPasswords = null)
    {
        var contractSet = RenderingQualityContractSet.Load(contractsDir);
        if (contractFilter is { IsEmpty: false })
        {
            contractSet = contractSet.Filter(contractFilter);
            if (contractSet.Contracts.Count == 0)
            {
                Console.Error.WriteLine("No rendering quality contracts matched the requested filter.");
                return false;
            }
        }
        var pageManifest = contractSet.CreatePageManifest();
        var passwordManifest = MergePasswordManifests(manifestPasswords, contractSet.CreatePasswordManifest());
        var expectations = contractSet.CreateExpectationManifest();
        var rawPath = string.IsNullOrWhiteSpace(rawOutputPath)
            ? Path.Combine(
                Path.GetDirectoryName(outputPath) ?? Directory.GetCurrentDirectory(),
                Path.GetFileNameWithoutExtension(outputPath) + ".raw-corpus-scan.json")
            : rawOutputPath;

        var scanOk = RunCorpusScan(
            corpusDir,
            rawPath,
            chunkIndex: 0,
            chunkTotal: 1,
            dpi,
            maxDiffFraction,
            maxMae,
            parallel,
            pdfTimeoutMs,
            pageMode,
            extraOracles,
            pageManifest,
            passwordManifest,
            expectations,
            oracleCacheDir,
            exciseRenderCacheDir,
            progressIntervalSeconds,
            progressOutputPath,
            incrementalRawOutput,
            largePdfShardPages);
        if (!scanOk)
            return false;

        var rawReport = LoadCorpusScanReport(rawPath);
        // RunCorpusScan already applied these to the live entries, and they
        // round-trip through the raw JSON. Re-applying keeps the verdict's
        // inputs computed by the SAME code path as render-quality-classify's,
        // rather than resting on the raw report's field fidelity (#1519).
        ApplyCorpusExpectations(rawReport.entries, expectations);
        ApplyRenderingQualityContracts(rawReport.entries, contractSet, strictContracts);
        var report = BuildRenderingQualityReport(rawReport, contractSet, contractsDir, strictContracts);
        var json = JsonSerializer.Serialize(report, RenderingQualityJsonOptions);
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        File.WriteAllText(outputPath, json);
        Console.Out.WriteLine($"  wrote quality report {outputPath}");
        PrintRenderingQualitySummary(report.summary);
        return ReportRenderingQualityVerdict(report, strictContracts);
    }

    internal static bool RunRenderQualityClassify(
        string rawReportPath,
        string contractsDir,
        string outputPath,
        bool strictContracts)
    {
        var contractSet = RenderingQualityContractSet.Load(contractsDir);
        var rawReport = LoadCorpusScanReport(rawReportPath);
        ApplyCorpusExpectations(rawReport.entries, contractSet.CreateExpectationManifest());
        ApplyRenderingQualityContracts(rawReport.entries, contractSet, strictContracts);
        var report = BuildRenderingQualityReport(rawReport, contractSet, contractsDir, strictContracts);
        var json = JsonSerializer.Serialize(report, RenderingQualityJsonOptions);
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        File.WriteAllText(outputPath, json);
        Console.Out.WriteLine($"  wrote quality report {outputPath}");
        PrintRenderingQualitySummary(report.summary);
        return ReportRenderingQualityVerdict(report, strictContracts);
    }

    internal static void ApplyRenderingQualityContracts(
        IReadOnlyList<CorpusScanEntry> entries,
        RenderingQualityContractSet contracts,
        bool strictContracts)
    {
        foreach (var entry in entries)
        {
            var contract = contracts.FindPage(entry.path, entry.pageNumber);
            entry.releaseStatus = "PASS";
            entry.qualityStatus = InferQualityStatus(entry, contract, strictContracts);
            entry.pixelAgreement = InferPixelAgreement(entry, contract);
            entry.referenceSituation = InferReferenceSituation(entry);
            entry.targetBasis = contract?.Target?.Mode ?? InferTargetBasis(entry);
            entry.targetRenderer = contract?.Target?.Primary;
            entry.rootCause = contract?.RootCause ?? entry.resultCategory ?? RenderingQualityUnknown;
            entry.improvementPriority = contract?.ImprovementPriority ?? InferImprovementPriority(entry);
            entry.confidence = contract?.Confidence ?? InferConfidence(entry);
            entry.trackedBy = contract?.Issue is null ? null : $"#{contract.Issue.Value}";
            entry.qualityReason = contract?.QualityReason
                ?? contract?.Notes
                ?? entry.resultReason
                ?? entry.expectedNote;

            var page = contract?.Page;
            if (page is not null)
            {
                entry.releaseStatus = string.IsNullOrWhiteSpace(page.ReleaseStatus) ? "PASS" : page.ReleaseStatus;
                entry.qualityStatus = string.IsNullOrWhiteSpace(page.QualityStatus) ? entry.qualityStatus : page.QualityStatus;
                entry.pixelAgreement = NormalizeContractPixelAgreement(
                    entry,
                    string.IsNullOrWhiteSpace(page.PixelAgreement) ? entry.pixelAgreement : page.PixelAgreement,
                    contract);
                entry.referenceSituation = string.IsNullOrWhiteSpace(page.ReferenceSituation) ? entry.referenceSituation : page.ReferenceSituation;
                entry.targetBasis = page.Target?.Mode ?? entry.targetBasis;
                entry.targetRenderer = page.Target?.Primary ?? entry.targetRenderer;
                entry.rootCause = string.IsNullOrWhiteSpace(page.RootCause) ? entry.rootCause : page.RootCause;
                entry.improvementPriority = string.IsNullOrWhiteSpace(page.ImprovementPriority) ? entry.improvementPriority : page.ImprovementPriority;
                entry.confidence = string.IsNullOrWhiteSpace(page.Confidence) ? entry.confidence : page.Confidence;
                entry.qualityReason = page.QualityReason ?? page.Notes ?? entry.qualityReason;
                if (page.Issue is not null)
                    entry.trackedBy = $"#{page.Issue.Value}";
            }

            if (contract is null)
            {
                entry.contractStatus = "MISSING";
                if (strictContracts)
                {
                    entry.releaseStatus = "NEEDS_REVIEW";
                    entry.qualityStatus = "NEEDS_REVIEW";
                    entry.qualityReason = "No rendering quality contract covers this scanned page.";
                }
            }
            else
            {
                entry.contractStatus = "APPLIED";
            }

            entry.passOneReviewStatus = InferPassOneReviewStatus(entry, contract);
            if (entry.status == "PASS_ONE" && entry.passOneReviewStatus == PassOneReviewUnreviewed)
            {
                entry.releaseStatus = "NEEDS_REVIEW";
                entry.qualityStatus = "NEEDS_REVIEW";
                entry.qualityReason = string.IsNullOrWhiteSpace(entry.qualityReason)
                    ? DescribeUnreviewedPassOne(entry)
                    : entry.qualityReason;
            }
        }
    }

    private static string InferQualityStatus(CorpusScanEntry entry, RenderingQualityPageMatch? contract, bool strictContracts)
    {
        if (contract is null && strictContracts)
            return "NEEDS_REVIEW";

        return entry.status switch
        {
            "PASS" => "PIXEL_EXACT",
            "PASS_ONE" => "MATCHES_ACCEPTED_REFERENCE",
            // Same semantics as ALL_ORACLES_REFUSED, reached the other way:
            // excise refused and no oracle rendered it either (#907).
            "ALL_ORACLES_REFUSED" or "AGREED_REFUSAL" => "REFERENCE_REFUSAL_ACCEPTED",
            // An oracle rendered a page excise refused. The one class that is
            // unambiguously an excise defect, so it must never infer as
            // accepted.
            "EXCISE_SIDE_GAP" => "FAIL",
            "RECOVERED_MALFORMED_CONTENT" => "NON_RENDERABLE_ACCEPTED",
            "MALFORMED_PDF" or "EMPTY_DOC" or "PASSWORD_REQUIRED" or "RESOURCE_LIMIT" or "INVALID_PAGE_GEOMETRY" =>
                "NON_RENDERABLE_ACCEPTED",
            "DIFF" => "FAIL",
            _ => string.Equals(entry.resultStatus, "PASS", StringComparison.Ordinal)
                ? "GOOD_ENOUGH"
                : "FAIL",
        };
    }

    private static string InferPixelAgreement(CorpusScanEntry entry, RenderingQualityPageMatch? contract)
    {
        if (entry.status == "PASS")
            return "MATCHES_ALL_REQUIRED";

        if (entry.status == "PASS_ONE")
        {
            if (!string.IsNullOrWhiteSpace(contract?.Target?.Primary)
                && string.Equals(entry.bestOracle, contract.Target.Primary, StringComparison.Ordinal))
                return "MATCHES_TARGET";

            if (entry.agreeingOracles == 1)
                return "MATCHES_ONE_REFERENCE";

            return "MATCHES_SOME";
        }

        if (entry.status == "DIFF")
            return "MATCHES_NONE";

        return "NOT_COMPARABLE";
    }

    private static string NormalizeContractPixelAgreement(
        CorpusScanEntry entry,
        string proposed,
        RenderingQualityPageMatch? contract)
    {
        if (entry.status == "PASS_ONE" && proposed == "MATCHES_NONE")
            return InferPixelAgreement(entry, contract);

        if (entry.status == "PASS" && proposed != "MATCHES_ALL_REQUIRED")
            return "MATCHES_ALL_REQUIRED";

        if (entry.status == "DIFF" && proposed is not "MATCHES_NONE" and not "NOT_COMPARABLE")
            return "MATCHES_NONE";

        return proposed;
    }

    private static string InferReferenceSituation(CorpusScanEntry entry)
    {
        if (entry.status is "ALL_ORACLES_REFUSED" or "AGREED_REFUSAL")
            return "REFS_REFUSE";

        if (entry.comparedOracles is null or 0)
            return "REFS_INCOMPLETE";

        if (entry.oracleDisagreeingPairs is > 0)
            return "REFS_DISAGREE";

        return "REFS_AGREE";
    }

    private static string InferTargetBasis(CorpusScanEntry entry)
        => entry.status switch
        {
            "MALFORMED_PDF" or "EMPTY_DOC" or "PASSWORD_REQUIRED" or "INVALID_PAGE_GEOMETRY" => "MALFORMED_INPUT_POLICY",
            "RESOURCE_LIMIT" or "TIMEOUT" => "RESOURCE_POLICY",
            "ALL_ORACLES_REFUSED" or "AGREED_REFUSAL" => "QUALITY_STANDARD",
            "PASS_ONE" => "REFERENCE_DISAGREEMENT",
            _ => "REFERENCE_CONSENSUS",
        };

    private static string InferImprovementPriority(CorpusScanEntry entry)
        => entry.status switch
        {
            "DIFF" or "EXCISE_SIDE_GAP" => "P1",
            "PASS_ONE" or "MISSING_CONTENT" => "P2",
            _ => "NONE",
        };

    private static string InferConfidence(CorpusScanEntry entry)
        => entry.status switch
        {
            "PASS" => "HIGH",
            "PASS_ONE" => entry.comparedOracles >= 3 ? "MEDIUM" : "LOW",
            _ => "MEDIUM",
        };

    private static string InferPassOneReviewStatus(CorpusScanEntry entry, RenderingQualityPageMatch? contract)
    {
        if (entry.status != "PASS_ONE")
            return PassOneReviewNotApplicable;

        if (entry.releaseStatus is "BLOCKED" or "FAIL" || entry.qualityStatus == "FAIL")
            return PassOneReviewRejected;

        if (contract is null)
            return PassOneReviewUnreviewed;

        var explicitReviewStatus = contract.ReviewStatus;
        if (string.Equals(explicitReviewStatus, "REVIEWED", StringComparison.Ordinal))
            return PassOneReviewAccepted;
        if (string.Equals(explicitReviewStatus, "GENERATED", StringComparison.Ordinal) ||
            string.Equals(explicitReviewStatus, "NEEDS_REVIEW", StringComparison.Ordinal))
            return PassOneReviewUnreviewed;

        if (LooksLikeGeneratedBaseline(contract))
            return PassOneReviewUnreviewed;

        if (LooksLikeOutlierPassOne(entry))
            return PassOneReviewUnreviewed;

        if (contract.Target is null)
            return PassOneReviewUnreviewed;

        if (string.IsNullOrWhiteSpace(contract.QualityReason) && string.IsNullOrWhiteSpace(contract.Notes))
            return PassOneReviewUnreviewed;

        return PassOneReviewAccepted;
    }

    private static bool LooksLikeOutlierPassOne(CorpusScanEntry entry)
    {
        if (entry.status != "PASS_ONE")
            return false;

        var comparedOracles = entry.comparedOracles.GetValueOrDefault();
        if (comparedOracles < 3)
            return false;

        var agreeingOracles = entry.agreeingOracles.GetValueOrDefault();
        var oraclePairs = entry.oracleComparisonPairs.GetValueOrDefault();
        var disagreeingPairs = entry.oracleDisagreeingPairs.GetValueOrDefault();
        var rank = entry.exciseReferenceCenterRank.GetValueOrDefault();

        // Hard suspect: excise matches exactly one renderer while the references
        // agree with each other. This is not a reviewed target match.
        if (agreeingOracles == 1 && oraclePairs > 0 && disagreeingPairs == 0)
            return true;

        // Softer suspect: excise's matching renderer is at the edge of a
        // multi-reference comparison. This catches cases such as FreeCulture
        // where excise tracks MuPDF while Poppler/Ghostscript cluster elsewhere.
        if (agreeingOracles <= 1 && rank >= 3)
            return true;

        return false;
    }

    private static string DescribeUnreviewedPassOne(CorpusScanEntry entry)
    {
        if (LooksLikeOutlierPassOne(entry))
        {
            return "Raw PASS_ONE matches only a non-consensus or outlier reference renderer; choose the target by visual/spec review before accepting.";
        }

        return "Raw PASS_ONE has not been assigned a reviewed target decision.";
    }

    private static bool LooksLikeGeneratedBaseline(RenderingQualityPageMatch contract)
    {
        static bool ContainsGeneratedMarker(string? value)
            => !string.IsNullOrWhiteSpace(value)
               && (value.Contains("Baseline", StringComparison.OrdinalIgnoreCase) ||
                   value.Contains("Auto-classified", StringComparison.OrdinalIgnoreCase) ||
                   value.Contains("promote to a reviewed contract", StringComparison.OrdinalIgnoreCase));

        return string.Equals(contract.RootCause, "FULL_CORPUS_BASELINE", StringComparison.Ordinal) ||
               ContainsGeneratedMarker(contract.QualityReason) ||
               ContainsGeneratedMarker(contract.Notes) ||
               ContainsGeneratedMarker(contract.Target?.Reason);
    }

    private static RenderingQualityReport BuildRenderingQualityReport(
        CorpusScanReport rawReport,
        RenderingQualityContractSet contracts,
        string contractsDir,
        bool strictContracts)
    {
        var entries = rawReport.entries
            .OrderBy(entry => entry.path, StringComparer.Ordinal)
            .ThenBy(entry => entry.pageNumber)
            .ToArray();

        var reportEntries = entries
            .Select(RenderingQualityReportEntry.FromCorpusEntry)
            .ToArray();

        // #1519 coverage: which contract pages did this scan actually reach?
        // Resolved through the contract set's own lookup order so a pdfjs
        // path-prefix fallback counts as covered rather than reading as both
        // "scanned page with no contract" and "contract page never scanned".
        var coveredContractPages = new HashSet<CorpusPageKey>();
        foreach (var entry in entries)
        {
            if (contracts.TryResolvePage(entry.path, entry.pageNumber, out var key, out _))
                coveredContractPages.Add(key);
        }

        // A wall-budget timeout emits ONE synthetic TIMEOUT entry for the PDF
        // and no entry at all for its remaining pages, so a slow machine can
        // reach the coverage check. That still has to fail (#1527: a page that
        // did not run must not read as passing, and the TIMEOUT page departs
        // from its pin anyway) — but it must not look like a stale pin. So the
        // PDFs that timed out are named, and their unscanned pages say so.
        var timedOutPdfs = new HashSet<string>(
            entries
                .Where(entry => string.Equals(entry.status, "TIMEOUT", StringComparison.Ordinal))
                .Select(entry => NormalizeManifestPath(entry.path)),
            StringComparer.Ordinal);

        var unscannedContractPageRefs = contracts.PageKeys
            .Where(key => !coveredContractPages.Contains(key))
            .OrderBy(key => key.Path, StringComparer.Ordinal)
            .ThenBy(key => key.PageNumber)
            .Select(key => $"{key.Path}#p{key.PageNumber}  pinned but not scanned"
                           + (timedOutPdfs.Contains(key.Path)
                               ? " — its PDF hit the per-PDF wall budget, so this is load, not a stale pin"
                               : " — absent from the corpus, beyond its page count, or a stale pin"))
            .ToArray();

        var expectationFailures = reportEntries
            .Where(entry => string.Equals(entry.expectationResult, "FAIL", StringComparison.Ordinal))
            .ToArray();
        var missingContracts = reportEntries
            .Where(entry => string.Equals(entry.contractStatus, "MISSING", StringComparison.Ordinal))
            .ToArray();
        // Counted SEPARATELY from missingContracts on purpose: FindPage
        // normalizes the path (and falls back across the pdfjs/ prefix) while
        // TryGetCorpusExpectation does not normalize, so the two lookups can
        // disagree about the same page.
        //
        // The 2026-09-15 full run reported exactly one page here and the
        // mechanism is NOT yet explained. Two theories were checked and BOTH
        // are ruled out for pdfjs/bug1978317.pdf, the page the session handoff
        // named: its PDF carries no /Pages, no /Catalog and one object with an
        // indirect /Length pointing at an object that does not exist, so the
        // open fails and the entry is emitted at pageNumber 0 (Program.cs's
        // open-failure path) — SelectCorpusPages' page-0 -> page-1 promotion
        // needs a successful open with pageCount > 0 and is never reached. And
        // both lookups then use the same ("pdfjs/bug1978317.pdf", 0) key, with
        // NormalizeManifestPath a no-op on a macOS-relative path. So do not
        // "fix" a lookup on this reasoning: read the offending entry's path /
        // pageNumber / status / contractStatus / expectationResult out of the
        // raw scan JSON first. Until then both terms fail and each names its
        // pages, which is the whole point of #1519.
        // Excludes the MISSING pages on purpose: a page with no contract also
        // has no expectation, so without the filter every uncontracted page
        // would fire BOTH terms and the second one's remedy ("the two lookups
        // disagreed") would be false in the common case.
        var unpinnedPages = reportEntries
            .Where(entry => !string.Equals(entry.contractStatus, "MISSING", StringComparison.Ordinal))
            .Where(entry => string.IsNullOrWhiteSpace(entry.expectationResult)
                            || string.Equals(entry.expectationResult, RenderingQualityUnknown, StringComparison.Ordinal))
            .ToArray();
        var exciseSideGaps = reportEntries
            .Where(entry => string.Equals(entry.rawStatus, "EXCISE_SIDE_GAP", StringComparison.Ordinal))
            .ToArray();
        var unreviewedPassOne = reportEntries
            .Where(entry => entry.passOneReviewStatus == PassOneReviewUnreviewed)
            .ToArray();

        return new RenderingQualityReport
        {
            generatedUtc = DateTime.UtcNow.ToString("o"),
            corpus = rawReport.corpus,
            contracts = contractsDir,
            strictContracts = strictContracts,
            summary = new RenderingQualitySummary
            {
                pagesScanned = entries.Length,
                pdfsScanned = entries.Select(entry => entry.path).Distinct(StringComparer.Ordinal).Count(),
                contractFiles = contracts.Contracts.Count,
                contractPages = contracts.PageKeys.Count,
                missingContractPages = missingContracts.Length,
                expectationFailurePages = expectationFailures.Length,
                unpinnedScannedPages = unpinnedPages.Length,
                unscannedContractPages = unscannedContractPageRefs.Length,
                exciseSideGapPages = exciseSideGaps.Length,
                unreviewedPassOnePages = unreviewedPassOne.Length,
                rawStatusCounts = CountBy(entries.Select(entry => entry.status)),
                releaseStatusCounts = CountBy(entries.Select(entry => entry.releaseStatus ?? RenderingQualityUnknown)),
                qualityStatusCounts = CountBy(entries.Select(entry => entry.qualityStatus ?? RenderingQualityUnknown)),
                pixelAgreementCounts = CountBy(entries.Select(entry => entry.pixelAgreement ?? RenderingQualityUnknown)),
                referenceSituationCounts = CountBy(entries.Select(entry => entry.referenceSituation ?? RenderingQualityUnknown)),
                perceptualStatusCounts = CountBy(entries.Select(entry => entry.perceptualStatus ?? RenderingQualityUnknown)),
                fontAwareStatusCounts = CountBy(entries.Select(entry => entry.fontAwareStatus ?? RenderingQualityUnknown)),
                targetBasisCounts = CountBy(entries.Select(entry => entry.targetBasis ?? RenderingQualityUnknown)),
                targetRendererCounts = CountBy(entries.Select(entry => entry.targetRenderer ?? "none")),
                rootCauseCounts = CountBy(entries.Select(entry => entry.rootCause ?? RenderingQualityUnknown)),
                improvementPriorityCounts = CountBy(entries.Select(entry => entry.improvementPriority ?? RenderingQualityUnknown)),
                confidenceCounts = CountBy(entries.Select(entry => entry.confidence ?? RenderingQualityUnknown)),
                passOneReviewStatusCounts = CountBy(entries.Select(entry => entry.passOneReviewStatus ?? PassOneReviewNotApplicable)),
                expectationResultCounts = CountBy(entries.Select(entry => entry.expectationResult ?? RenderingQualityUnknown)),
            },
            failures = reportEntries
                .Where(entry => entry.releaseStatus is "BLOCKED" or "FAIL" || entry.qualityStatus == "FAIL")
                .ToArray(),
            expectationFailures = expectationFailures,
            missingContracts = missingContracts,
            unpinnedPages = unpinnedPages,
            exciseSideGaps = exciseSideGaps,
            unscannedContractPageRefs = unscannedContractPageRefs,
            needsReview = reportEntries
                .Where(entry => entry.releaseStatus == "NEEDS_REVIEW" || entry.qualityStatus == "NEEDS_REVIEW")
                .ToArray(),
            unreviewedPassOne = unreviewedPassOne,
            rejectedPassOne = reportEntries
                .Where(entry => entry.passOneReviewStatus == PassOneReviewRejected)
                .ToArray(),
            acceptedLimitations = reportEntries
                .Where(entry => entry.qualityStatus == "ACCEPTED_LIMITATION")
                .ToArray(),
            referenceDisagreements = reportEntries
                .Where(entry => entry.referenceSituation == "REFS_DISAGREE")
                .ToArray(),
            passOneTriage = BuildPassOneTriage(reportEntries),
            entries = reportEntries,
        };
    }

    private static IReadOnlyList<RenderingQualityPassOneTriageCluster> BuildPassOneTriage(
        IReadOnlyList<RenderingQualityReportEntry> entries)
    {
        return entries
            .Where(entry => entry.rawStatus == "PASS_ONE")
            .GroupBy(entry => new
            {
                entry.passOneReviewStatus,
                entry.rootCause,
                entry.targetBasis,
                targetRenderer = entry.targetRenderer ?? "none",
                entry.referenceSituation,
                entry.visualHumanImpact,
                entry.visualCategory,
                bestOracle = entry.bestOracle ?? "none",
                entry.contractStatus,
            })
            .Select(group => new RenderingQualityPassOneTriageCluster
            {
                passOneReviewStatus = group.Key.passOneReviewStatus,
                rootCause = group.Key.rootCause,
                targetBasis = group.Key.targetBasis,
                targetRenderer = group.Key.targetRenderer,
                referenceSituation = group.Key.referenceSituation,
                visualHumanImpact = group.Key.visualHumanImpact,
                visualCategory = group.Key.visualCategory,
                bestOracle = group.Key.bestOracle,
                contractStatus = group.Key.contractStatus,
                count = group.Count(),
                pdfCount = group.Select(entry => entry.path).Distinct(StringComparer.Ordinal).Count(),
                representativePages = group
                    .OrderBy(entry => entry.path, StringComparer.Ordinal)
                    .ThenBy(entry => entry.pageNumber)
                    .Take(12)
                    .Select(entry => new RenderingQualityPageRef
                    {
                        path = entry.path,
                        pageNumber = entry.pageNumber,
                        qualityStatus = entry.qualityStatus,
                        diffFraction = entry.diffFraction,
                        mae = entry.mae,
                        comparedOracles = entry.comparedOracles,
                        agreeingOracles = entry.agreeingOracles,
                        oracleComparisonPairs = entry.oracleComparisonPairs,
                        oracleDisagreeingPairs = entry.oracleDisagreeingPairs,
                        referenceCenterAgreement = entry.referenceCenterAgreement,
                        exciseReferenceCenterRank = entry.exciseReferenceCenterRank,
                    })
                    .ToArray(),
            })
            .OrderBy(cluster => PassOneReviewRank(cluster.passOneReviewStatus))
            .ThenByDescending(cluster => cluster.count)
            .ThenBy(cluster => cluster.rootCause, StringComparer.Ordinal)
            .ThenBy(cluster => cluster.targetBasis, StringComparer.Ordinal)
            .ToArray();
    }

    private static int PassOneReviewRank(string? status)
        => status switch
        {
            PassOneReviewRejected => 0,
            PassOneReviewUnreviewed => 1,
            PassOneReviewAccepted => 2,
            _ => 3,
        };

    /// <summary>
    /// The exit-code rule for <c>render-quality-scan</c> and
    /// <c>render-quality-classify</c> (#1519).
    ///
    /// Before this existed both commands returned
    /// <c>!strictContracts || summary.missingContractPages == 0</c>: one
    /// bookkeeping term, so the row could not go red for any rendering defect
    /// while its manifest note claimed "--strict-contracts fails on departure".
    /// The report already held every signal; nothing consulted it.
    ///
    /// ⚠️ The load-bearing term is <see cref="RenderingQualitySummary.expectationFailurePages"/>,
    /// NOT <c>failures</c>. A contract's pinned <c>QualityStatus</c> /
    /// <c>ReleaseStatus</c> OVERWRITE the runtime-inferred ones in
    /// <see cref="ApplyRenderingQualityContracts"/>, and on 2026-09-16 all
    /// 4,971 page contracts pinned <c>ReleaseStatus: PASS</c> and none pinned
    /// <c>QualityStatus: FAIL</c> — so <c>failures</c> is empty by
    /// construction for every contracted page and gating on it alone would be
    /// a second gate that cannot go red. The expectation comparison is
    /// un-maskable because there the pin IS the expectation.
    ///
    /// <see cref="RenderingQualitySummary.exciseSideGapPages"/> reads the RAW
    /// status for the same reason: by the time the quality status is built the
    /// pin has already replaced it. An EXCISE_SIDE_GAP is the one class that is
    /// unambiguously an excise defect (an oracle rendered a page excise
    /// refused), so it fails even when a contract pins it — re-pinning it is
    /// the one escape CLAUDE.md forbids.
    /// </summary>
    internal static RenderingQualityVerdict EvaluateRenderingQualityVerdict(
        RenderingQualityReport report,
        bool strictContracts)
    {
        if (!strictContracts)
            return new RenderingQualityVerdict(true, false, Array.Empty<RenderingQualityViolation>());

        var summary = report.summary;
        var violations = new List<RenderingQualityViolation>();

        void Add(int count, string headline, string remedy, IEnumerable<string> pages)
        {
            if (count > 0)
                violations.Add(new RenderingQualityViolation(count, headline, remedy, pages.ToArray()));
        }

        // A scan of nothing is not a passing scan (#1527: "the theory data
        // collapsed" must never read as green). Zero pages with a non-empty
        // contract set means the corpus did not resolve.
        if (summary.pagesScanned == 0)
        {
            violations.Add(new RenderingQualityViolation(
                1,
                "0 pages were scanned",
                "The corpus did not resolve any of the contracted PDFs. Check --corpus, "
                + "and remember corpora must be COPIED into a worktree, never symlinked.",
                Array.Empty<string>()));
        }

        Add(summary.expectationFailurePages,
            "page(s) departed from their pinned ExpectedRawStatus",
            "A status change is not automatically bad — a page moving DIFF -> PASS is an "
            + "improvement. Triage it, then re-pin the contract to accept it. Never re-pin an "
            + "EXCISE_SIDE_GAP or an untriaged MISSING_CONTENT: that excuses an excise-side defect.",
            report.expectationFailures.Select(DescribePageRef));

        Add(summary.missingContractPages,
            "scanned page(s) have no contract",
            "Add a contract page for each, or narrow the scan. A scanned page nobody pinned "
            + "cannot depart from anything, so it is invisible to every other check.",
            report.missingContracts.Select(DescribePageRef));

        Add(summary.unpinnedScannedPages,
            "scanned page(s) HAVE a contract but matched no expectation",
            "The contract lookup found this page and the expectation lookup did not, so its raw "
            + "status was compared against nothing. Pages with no contract at all are the "
            + "previous term, not this one.",
            report.unpinnedPages.Select(DescribePageRef));

        Add(summary.unscannedContractPages,
            "contract page(s) were never scanned",
            "The pages that DID run may all have matched, which is why this used to read as a "
            + "clean sweep. Causes: an under-downloaded corpus (re-run the matching "
            + "scripts/download-*.sh), a per-PDF timeout that dropped unfinished pages, or "
            + "classifying a FILTERED raw report against the whole contract directory — in that "
            + "last case point --contracts at the subset that produced the report.",
            report.unscannedContractPageRefs);

        Add(summary.exciseSideGapPages,
            "page(s) classified EXCISE_SIDE_GAP — an oracle rendered what excise refused",
            "This is the one class that is unambiguously an excise defect. File it and fix it; "
            + "pinning it is not an option (CLAUDE.md: pinning MISSING_CONTENT/EXCISE_SIDE_GAP "
            + "would excuse an excise-side gap).",
            report.exciseSideGaps.Select(DescribePageRef));

        Add(report.failures.Count,
            "page(s) carry a release or quality FAIL",
            "Backstop check. Reachable only for a page whose contract pins no QualityStatus / "
            + "ReleaseStatus, since a pin overwrites the inferred status — so a green here is "
            + "NOT evidence of quality.",
            report.failures.Select(DescribePageRef));

        // Reported, deliberately NOT gated: unreviewedPassOne is a triage
        // backlog, not a rendering defect, and a 2h28m row that reds on
        // paperwork is a row people learn to accept.
        //
        // ⚠️ "Reported" means exactly that. scripts/report_gates.py reads the
        // count out of this report and prints it with a prior-run delta in the
        // IMPROVE line — it is NOT a floor and it does NOT fail the row if it
        // grows. Claiming otherwise would be the same kind of statement #1519
        // was filed about. Giving it a real floor is a separate mechanism and
        // a separate decision.
        return new RenderingQualityVerdict(violations.Count == 0, true, violations);
    }

    private static string DescribePageRef(RenderingQualityReportEntry entry)
    {
        var detail = entry.expectationFailure
                     ?? (string.IsNullOrWhiteSpace(entry.expectedRawStatus)
                         ? entry.rawStatus
                         : $"pinned {entry.expectedRawStatus}, got {entry.rawStatus}");
        return $"{entry.path}#p{entry.pageNumber}  {detail}";
    }

    internal static bool ReportRenderingQualityVerdict(
        RenderingQualityReport report,
        bool strictContracts)
    {
        var verdict = EvaluateRenderingQualityVerdict(report, strictContracts);
        Console.Out.WriteLine();
        if (!verdict.Gated)
        {
            Console.Out.WriteLine(
                "Rendering quality verdict: NOT GATED — pass --strict-contracts to make "
                + "contract departures fail this command (#1519).");
            return verdict.Ok;
        }

        if (verdict.Ok)
        {
            Console.Out.WriteLine(
                "✓ Rendering quality verdict: PASS — every scanned page matched its contract, "
                + "and every contract page was scanned.");
            Console.Out.WriteLine(
                "  This means \"no worse than the checked-in pins\", not \"good enough\": the "
                + "pins were set at whatever the behaviour was.");
            return true;
        }

        Console.Error.WriteLine("✗ Rendering quality verdict: FAIL (--strict-contracts)");
        foreach (var violation in verdict.Violations)
        {
            Console.Error.WriteLine();
            Console.Error.WriteLine($"  ✗ {violation.Count} {violation.Headline}");
            foreach (var page in violation.Pages.Take(RenderingQualityVerdictPageListCap))
                Console.Error.WriteLine($"      {page}");
            if (violation.Pages.Count > RenderingQualityVerdictPageListCap)
            {
                Console.Error.WriteLine(
                    $"      … {violation.Pages.Count - RenderingQualityVerdictPageListCap} more "
                    + "(the full list is in the report JSON)");
            }
            Console.Error.WriteLine($"    {violation.Remedy}");
        }

        return false;
    }

    private const int RenderingQualityVerdictPageListCap = 20;

    internal sealed record RenderingQualityViolation(
        int Count,
        string Headline,
        string Remedy,
        IReadOnlyList<string> Pages);

    internal sealed record RenderingQualityVerdict(
        bool Ok,
        bool Gated,
        IReadOnlyList<RenderingQualityViolation> Violations);

    private static void PrintRenderingQualitySummary(RenderingQualitySummary summary)
    {
        Console.Out.WriteLine();
        Console.Out.WriteLine("Rendering quality summary:");
        Console.Out.WriteLine($"  pages scanned: {summary.pagesScanned}");
        Console.Out.WriteLine($"  contract pages: {summary.contractPages}");
        // #1519: print the exit code's terms, so a red is readable from the
        // step log without opening the report JSON.
        Console.Out.WriteLine(
            $"  verdict terms: {summary.expectationFailurePages} expectation departure(s), "
            + $"{summary.missingContractPages} scanned page(s) with no contract, "
            + $"{summary.unpinnedScannedPages} unpinned, "
            + $"{summary.unscannedContractPages} contract page(s) not scanned, "
            + $"{summary.exciseSideGapPages} excise-side gap(s)");
        Console.Out.WriteLine(
            $"  reported, not gated: {summary.unreviewedPassOnePages} unreviewed PASS_ONE");
        PrintCountGroup("  quality", summary.qualityStatusCounts);
        PrintCountGroup("  pass-one review", summary.passOneReviewStatusCounts);
        PrintCountGroup("  pixel agreement", summary.pixelAgreementCounts);
        PrintCountGroup("  reference situation", summary.referenceSituationCounts);
        PrintCountGroup("  perceptual (#2189, reported, not gated)", summary.perceptualStatusCounts);
        PrintCountGroup("  font-aware (#2189 phase 2, reported, not gated)", summary.fontAwareStatusCounts);
        PrintCountGroup("  release", summary.releaseStatusCounts);
        PrintCountGroup("  expectations", summary.expectationResultCounts);
    }

    private static void PrintCountGroup(string label, IReadOnlyDictionary<string, int> counts)
    {
        Console.Out.WriteLine(label + ":");
        foreach (var kv in counts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal))
            Console.Out.WriteLine($"    {kv.Value,5}  {kv.Key}");
    }

    private static CorpusScanReport LoadCorpusScanReport(string path)
    {
        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<CorpusScanReport>(stream, RenderingQualityJsonOptions)
               ?? throw new InvalidDataException($"Could not read corpus scan report: {path}");
    }

    private static readonly JsonSerializerOptions RenderingQualityJsonOptions = new()
    {
        PropertyNamingPolicy = null,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    internal sealed class RenderingQualityContractSet
    {
        public IReadOnlyList<RenderingQualityPdfContract> Contracts { get; init; } = Array.Empty<RenderingQualityPdfContract>();
        private Dictionary<CorpusPageKey, RenderingQualityPageMatch> PageContracts { get; init; } = new();

        public static RenderingQualityContractSet Load(string contractsDir)
        {
            var files = Directory
                .EnumerateFiles(contractsDir, "*.json", SearchOption.AllDirectories)
                .Where(path => !Path.GetFileName(path).StartsWith('_'))
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToArray();

            var contracts = new List<RenderingQualityPdfContract>();
            var pageContracts = new Dictionary<CorpusPageKey, RenderingQualityPageMatch>();
            foreach (var file in files)
            {
                using var stream = File.OpenRead(file);
                var contract = JsonSerializer.Deserialize<RenderingQualityPdfContract>(stream, RenderingQualityJsonOptions)
                               ?? throw new InvalidDataException($"Empty rendering contract: {file}");
                contract.ContractFile = file;
                contract.Path = NormalizeManifestPath(contract.Path);
                contract.Validate();
                contracts.Add(contract);

                foreach (var page in contract.ExpandPages())
                {
                    var key = new CorpusPageKey(contract.Path, page.PageNumber);
                    if (pageContracts.ContainsKey(key))
                        throw new InvalidDataException($"Duplicate rendering contract for {contract.Path} page {page.PageNumber}");

                    pageContracts[key] = new RenderingQualityPageMatch(contract, page);
                }
            }

            return new RenderingQualityContractSet
            {
                Contracts = contracts,
                PageContracts = pageContracts,
            };
        }

        public RenderingQualityContractSet Filter(RenderingQualityContractFilter filter)
        {
            if (filter.IsEmpty)
                return this;

            var pageContracts = PageContracts
                .Where(kvp => filter.Matches(kvp.Value))
                .ToDictionary(kvp => kvp.Key, kvp => kvp.Value);
            var contracts = pageContracts.Values
                .Select(match => match.Contract)
                .DistinctBy(contract => contract.ContractFile ?? contract.Path)
                .OrderBy(contract => contract.ContractFile ?? contract.Path, StringComparer.Ordinal)
                .ToArray();

            return new RenderingQualityContractSet
            {
                Contracts = contracts,
                PageContracts = pageContracts,
            };
        }

        /// <summary>
        /// Every contracted page, keyed. Used by the contract/manifest
        /// agreement check (#977), which needs the pages one by one rather
        /// than as a manifest.
        /// </summary>
        public IEnumerable<KeyValuePair<CorpusPageKey, RenderingQualityPageMatch>> EnumeratePages()
            => PageContracts;

        public IReadOnlyDictionary<string, IReadOnlySet<int>> CreatePageManifest()
        {
            return PageContracts
                .GroupBy(kvp => kvp.Key.Path, StringComparer.Ordinal)
                .ToDictionary(
                    group => group.Key,
                    group => (IReadOnlySet<int>)group.Select(kvp => kvp.Key.PageNumber).ToHashSet(),
                    StringComparer.Ordinal);
        }

        public IReadOnlyDictionary<string, string>? CreatePasswordManifest()
        {
            var passwords = Contracts
                .Where(contract => !string.IsNullOrWhiteSpace(contract.Password))
                .ToDictionary(contract => contract.Path, contract => contract.Password!, StringComparer.Ordinal);
            return passwords.Count == 0 ? null : passwords;
        }

        public IReadOnlyDictionary<CorpusPageKey, CorpusExpectedOutcome> CreateExpectationManifest()
        {
            return PageContracts.ToDictionary(
                kvp => kvp.Key,
                kvp =>
                {
                    var page = kvp.Value.Page;
                    var contract = kvp.Value.Contract;
                    return new CorpusExpectedOutcome(
                        string.IsNullOrWhiteSpace(page.ExpectedRawStatus)
                            ? "*"
                            : page.ExpectedRawStatus,
                        page.ExpectedErrorContains ?? string.Empty,
                        page.Notes ?? contract.Notes ?? string.Empty,
                        page.ReleaseStatus ?? "PASS",
                        page.RootCause ?? contract.RootCause ?? string.Empty,
                        page.QualityReason ?? page.Notes ?? contract.QualityReason ?? contract.Notes ?? string.Empty);
                });
        }

        /// <summary>Every page a contract pins, for the #1519 coverage check.</summary>
        public IReadOnlyCollection<CorpusPageKey> PageKeys => PageContracts.Keys;

        public RenderingQualityPageMatch? FindPage(string path, int pageNumber)
            => TryResolvePage(path, pageNumber, out _, out var match) ? match : null;

        /// <summary>
        /// The single lookup order shared by <see cref="FindPage"/> and the
        /// #1519 coverage check, which needs the KEY a scanned page resolved
        /// to (not just the match) so it can subtract the scanned pages from
        /// <see cref="PageKeys"/>. Two copies of this fallback chain would be
        /// exactly the drift CLAUDE.md's "one walk, many sinks" is about.
        /// </summary>
        public bool TryResolvePage(
            string path,
            int pageNumber,
            out CorpusPageKey key,
            out RenderingQualityPageMatch? match)
        {
            var normalized = NormalizeManifestPath(path);
            const string pdfjsPrefix = "pdfjs/";

            var candidates = new List<string>(3) { normalized };
            if (!normalized.Contains('/', StringComparison.Ordinal))
                candidates.Add(pdfjsPrefix + normalized);
            if (normalized.StartsWith(pdfjsPrefix, StringComparison.Ordinal))
                candidates.Add(normalized[pdfjsPrefix.Length..]);

            foreach (var candidate in candidates)
            {
                var probe = new CorpusPageKey(candidate, pageNumber);
                if (PageContracts.TryGetValue(probe, out var found))
                {
                    key = probe;
                    match = found;
                    return true;
                }
            }

            key = new CorpusPageKey(normalized, pageNumber);
            match = null;
            return false;
        }
    }

    internal sealed record RenderingQualityPageMatch(
        RenderingQualityPdfContract Contract,
        RenderingQualityPageContract Page)
    {
        public RenderingQualityTarget? Target => Page.Target ?? Contract.Target;
        public string? RootCause => Page.RootCause ?? Contract.RootCause;
        public string? ImprovementPriority => Page.ImprovementPriority ?? Contract.ImprovementPriority;
        public string? Confidence => Page.Confidence ?? Contract.Confidence;
        public int? Issue => Page.Issue ?? Contract.Issue;
        public string? Notes => Page.Notes ?? Contract.Notes;
        public string? QualityReason => Page.QualityReason ?? Contract.QualityReason;
        public string? ReviewStatus => Page.ReviewStatus ?? Contract.ReviewStatus;
    }

    internal sealed record RenderingQualityContractFilter(
        string? PathContains,
        string? RootCauseContains,
        string? OwnerContains,
        int? Issue)
    {
        public bool IsEmpty =>
            string.IsNullOrWhiteSpace(PathContains) &&
            string.IsNullOrWhiteSpace(RootCauseContains) &&
            string.IsNullOrWhiteSpace(OwnerContains) &&
            Issue is null;

        public bool Matches(RenderingQualityPageMatch match)
        {
            if (!Contains(match.Contract.Path, PathContains))
                return false;
            if (!Contains(match.RootCause, RootCauseContains))
                return false;
            if (!Contains(match.Contract.Owner, OwnerContains))
                return false;
            if (Issue is { } issue && match.Issue != issue)
                return false;

            return true;
        }

        private static bool Contains(string? value, string? expected)
            => string.IsNullOrWhiteSpace(expected) ||
               (!string.IsNullOrWhiteSpace(value) &&
                value.Contains(expected, StringComparison.OrdinalIgnoreCase));
    }

    internal sealed class RenderingQualityPdfContract
    {
        private static readonly HashSet<string> KnownRawStatuses = new(StringComparer.Ordinal)
        {
            "*",
            "PASS",
            "PASS_ONE",
            "DIFF",
            "COMPARE_ERROR",
            "ALL_ORACLES_REFUSED",
            "RECOVERED_MALFORMED_CONTENT",
            "DECODE_ERROR",
            "MALFORMED_PDF",
            "EMPTY_DOC",
            "PASSWORD_REQUIRED",
            "RESOURCE_LIMIT",
            "INVALID_PAGE_GEOMETRY",
            "TIMEOUT",
            "UNSUPPORTED_COMPRESSION",
            "UNSUPPORTED_ENCRYPTED",
            // Statuses the corpus scan emits and the expectation manifests
            // already pin, which this vocabulary had never been taught. A
            // contract could therefore not be written for any page carrying
            // one — MISSING_CONTENT has been unspellable here since #883
            // introduced it, and Load() rejects the whole contract directory
            // on the first attempt.
            "MISSING_CONTENT",
            "EXCISE_ONLY",
            // #907: a refusal classified from the oracle evidence rather than
            // from excise's opinion of itself.
            "AGREED_REFUSAL",
            "EXCISE_SIDE_GAP",
        };

        private static readonly HashSet<string> KnownReleaseStatuses = new(StringComparer.Ordinal)
        {
            "PASS",
            "FAIL",
            "BLOCKED",
            "NEEDS_REVIEW",
        };

        private static readonly HashSet<string> KnownQualityStatuses = new(StringComparer.Ordinal)
        {
            "PIXEL_EXACT",
            "TARGET_MATCH",
            "MATCHES_ACCEPTED_REFERENCE",
            "REFERENCE_REFUSAL_ACCEPTED",
            "GOOD_ENOUGH",
            "EXCISE_BETTER_THAN_REFS",
            "ACCEPTED_LIMITATION",
            "LOWER_QUALITY_ACCEPTABLE",
            "NON_RENDERABLE_ACCEPTED",
            "FAIL",
            "NEEDS_REVIEW",
        };

        private static readonly HashSet<string> KnownPixelAgreements = new(StringComparer.Ordinal)
        {
            "MATCHES_ALL_REQUIRED",
            "MATCHES_TARGET",
            "MATCHES_SOME",
            "MATCHES_ONE_REFERENCE",
            "MATCHES_NONE",
            "NOT_COMPARABLE",
        };

        private static readonly HashSet<string> KnownReferenceSituations = new(StringComparer.Ordinal)
        {
            "REFS_AGREE",
            "REFS_DISAGREE",
            "REFS_REFUSE",
            "REFS_INCOMPLETE",
            "REFS_WRONG_OR_LOSSY",
            "NOT_APPLICABLE",
        };

        private static readonly HashSet<string> KnownTargetModes = new(StringComparer.Ordinal)
        {
            "ACCEPTED_REFERENCE",
            "PDF_FONT_DICTIONARY_WITH_REFERENCE_EVIDENCE",
            "PREPRESS_REFERENCE_WITH_ALTONA_SEMANTICS",
            "REFERENCE_RENDERER",
            "REFERENCE_CONSENSUS",
            "REFERENCE_CONSENSUS_FIXED",
            "REFERENCE_DISAGREEMENT",
            "PDF_SPEC",
            "QUALITY_STANDARD",
            "RESOURCE_POLICY",
            "REFERENCE_REFUSAL",
            "MALFORMED_INPUT_POLICY",
        };

        private static readonly HashSet<string> KnownReviewStatuses = new(StringComparer.Ordinal)
        {
            "REVIEWED",
            "GENERATED",
            "NEEDS_REVIEW",
        };

        private static readonly HashSet<string> KnownImprovementPriorities = new(StringComparer.Ordinal)
        {
            "P0",
            "P1",
            "P2",
            "NONE",
            "DONE",
        };

        private static readonly HashSet<string> KnownConfidenceValues = new(StringComparer.Ordinal)
        {
            "HIGH",
            "MEDIUM",
            "LOW",
        };

        [JsonIgnore]
        public string? ContractFile { get; set; }
        public string Path { get; set; } = "";
        public string? Source { get; set; }
        public string? Password { get; set; }
        public string? Owner { get; set; }
        public int? Issue { get; set; }
        public string? RootCause { get; set; }
        public RenderingQualityTarget? Target { get; set; }
        public string? ReviewStatus { get; set; }
        public string? ImprovementPriority { get; set; }
        public string? Confidence { get; set; }
        public string? QualityReason { get; set; }
        public string? Notes { get; set; }
        public Dictionary<string, RenderingQualityPageContract> Pages { get; set; } = new(StringComparer.Ordinal);

        public void Validate()
        {
            if (string.IsNullOrWhiteSpace(Path))
                throw new InvalidDataException($"{ContractFile}: path is required");
            if (Pages.Count == 0)
                throw new InvalidDataException($"{ContractFile}: at least one page contract is required");
            ValidateKnownValue(nameof(ReviewStatus), ReviewStatus, KnownReviewStatuses);
            ValidateKnownValue(nameof(ImprovementPriority), ImprovementPriority, KnownImprovementPriorities);
            ValidateKnownValue(nameof(Confidence), Confidence, KnownConfidenceValues);
            ValidateTarget("Target", Target);
            foreach (var page in ExpandPages())
            {
                if (page.PageNumber < 0)
                    throw new InvalidDataException($"{ContractFile}: page numbers must be non-negative");
                ValidatePage(page);
            }
        }

        private void ValidatePage(RenderingQualityPageContract page)
        {
            var prefix = $"page {page.PageNumber}";
            ValidateKnownValue($"{prefix} ExpectedRawStatus", page.ExpectedRawStatus, KnownRawStatuses);
            ValidateKnownValue($"{prefix} ReleaseStatus", page.ReleaseStatus, KnownReleaseStatuses);
            ValidateKnownValue($"{prefix} QualityStatus", page.QualityStatus, KnownQualityStatuses);
            ValidateKnownValue($"{prefix} PixelAgreement", page.PixelAgreement, KnownPixelAgreements);
            ValidateKnownValue($"{prefix} ReferenceSituation", page.ReferenceSituation, KnownReferenceSituations);
            ValidateKnownValue($"{prefix} ReviewStatus", page.ReviewStatus, KnownReviewStatuses);
            ValidateKnownValue($"{prefix} ImprovementPriority", page.ImprovementPriority, KnownImprovementPriorities);
            ValidateKnownValue($"{prefix} Confidence", page.Confidence, KnownConfidenceValues);
            ValidateTarget($"{prefix} Target", page.Target);

            if (page.ExpectedRawStatus is "PASS" or "PASS_ONE" &&
                page.PixelAgreement is "MATCHES_NONE" or "NOT_COMPARABLE")
            {
                throw new InvalidDataException(
                    $"{ContractFile}: {prefix} PixelAgreement {page.PixelAgreement} is incompatible with ExpectedRawStatus {page.ExpectedRawStatus}.");
            }

            if (page.QualityStatus == "FAIL" && page.ReleaseStatus == "PASS")
            {
                throw new InvalidDataException(
                    $"{ContractFile}: {prefix} QualityStatus FAIL must not use ReleaseStatus PASS.");
            }

            if (page.QualityStatus is "PIXEL_EXACT" or "TARGET_MATCH" or "MATCHES_ACCEPTED_REFERENCE" &&
                page.PixelAgreement is "MATCHES_NONE" or "NOT_COMPARABLE")
            {
                throw new InvalidDataException(
                    $"{ContractFile}: {prefix} PixelAgreement {page.PixelAgreement} is incompatible with QualityStatus {page.QualityStatus}.");
            }

            if (page.PixelAgreement == "NOT_COMPARABLE" &&
                page.QualityStatus is "PIXEL_EXACT" or "TARGET_MATCH" or "MATCHES_ACCEPTED_REFERENCE" or "GOOD_ENOUGH")
            {
                throw new InvalidDataException(
                    $"{ContractFile}: {prefix} PixelAgreement NOT_COMPARABLE is incompatible with QualityStatus {page.QualityStatus}.");
            }
        }

        private void ValidateKnownValue(string name, string? value, IReadOnlySet<string> knownValues)
        {
            if (string.IsNullOrWhiteSpace(value) || knownValues.Contains(value))
                return;

            throw new InvalidDataException(
                $"{ContractFile}: {name} '{value}' is not in the rendering quality vocabulary.");
        }

        private void ValidateTarget(string name, RenderingQualityTarget? target)
        {
            if (target is null)
                return;

            ValidateKnownValue($"{name}.Mode", target.Mode, KnownTargetModes);
        }

        public IEnumerable<RenderingQualityPageContract> ExpandPages()
        {
            foreach (var kvp in Pages)
            {
                foreach (var pageNumber in ExpandPageKey(kvp.Key))
                {
                    var page = kvp.Value.Clone();
                    page.PageNumber = pageNumber;
                    yield return page;
                }
            }
        }

        private static IEnumerable<int> ExpandPageKey(string raw)
        {
            var key = raw.Trim();
            if (int.TryParse(key, out var single))
            {
                yield return single;
                yield break;
            }

            var parts = key.Split('-', 2);
            if (parts.Length == 2
                && int.TryParse(parts[0], out var start)
                && int.TryParse(parts[1], out var end)
                && start <= end)
            {
                for (var page = start; page <= end; page++)
                    yield return page;
                yield break;
            }

            throw new InvalidDataException($"Invalid page key '{raw}'. Use an integer or range like '2-5'.");
        }
    }

    internal sealed class RenderingQualityPageContract
    {
        [JsonIgnore]
        public int PageNumber { get; set; }
        public string? ExpectedRawStatus { get; set; }
        public string? ExpectedErrorContains { get; set; }
        public string? ReleaseStatus { get; set; }
        public string? QualityStatus { get; set; }
        public string? PixelAgreement { get; set; }
        public string? ReferenceSituation { get; set; }
        public string? RootCause { get; set; }
        public RenderingQualityTarget? Target { get; set; }
        public RenderingQualityGoal? QualityGoal { get; set; }
        public string? ReviewStatus { get; set; }
        public string? ImprovementPriority { get; set; }
        public string? Confidence { get; set; }
        public int? Issue { get; set; }
        public string? QualityReason { get; set; }
        public string? Notes { get; set; }

        public RenderingQualityPageContract Clone()
            => new()
            {
                PageNumber = PageNumber,
                ExpectedRawStatus = ExpectedRawStatus,
                ExpectedErrorContains = ExpectedErrorContains,
                ReleaseStatus = ReleaseStatus,
                QualityStatus = QualityStatus,
                PixelAgreement = PixelAgreement,
                ReferenceSituation = ReferenceSituation,
                RootCause = RootCause,
                Target = Target,
                QualityGoal = QualityGoal,
                ReviewStatus = ReviewStatus,
                ImprovementPriority = ImprovementPriority,
                Confidence = Confidence,
                Issue = Issue,
                QualityReason = QualityReason,
                Notes = Notes,
            };
    }

    internal sealed class RenderingQualityTarget
    {
        public string Mode { get; set; } = "REFERENCE_CONSENSUS";
        public string? Primary { get; set; }
        public IReadOnlyList<string> AcceptableAlternates { get; set; } = Array.Empty<string>();
        public string? Reason { get; set; }
    }

    internal sealed class RenderingQualityGoal
    {
        public string Type { get; set; } = "semantic";
        public IReadOnlyList<string> Must { get; set; } = Array.Empty<string>();
        public IReadOnlyList<string> Allowed { get; set; } = Array.Empty<string>();
        public IReadOnlyList<string> Forbidden { get; set; } = Array.Empty<string>();
    }

    internal sealed class CorpusScanReport
    {
        public string generatedUtc { get; set; } = "";
        public string corpus { get; set; } = "";
        public Dictionary<string, int> counts { get; set; } = new(StringComparer.Ordinal);
        public CorpusScanEntry[] entries { get; set; } = Array.Empty<CorpusScanEntry>();
    }

    internal sealed class RenderingQualityReport
    {
        public string generatedUtc { get; set; } = "";
        public string corpus { get; set; } = "";
        public string contracts { get; set; } = "";
        public bool strictContracts { get; set; }
        public RenderingQualitySummary summary { get; set; } = new();
        public IReadOnlyList<RenderingQualityReportEntry> failures { get; set; } = Array.Empty<RenderingQualityReportEntry>();
        // #1519: the named pages behind each verdict term. missingContractPages
        // used to be a bare count, which is why a red on it could not be
        // triaged from the log.
        public IReadOnlyList<RenderingQualityReportEntry> expectationFailures { get; set; } = Array.Empty<RenderingQualityReportEntry>();
        public IReadOnlyList<RenderingQualityReportEntry> missingContracts { get; set; } = Array.Empty<RenderingQualityReportEntry>();
        public IReadOnlyList<RenderingQualityReportEntry> unpinnedPages { get; set; } = Array.Empty<RenderingQualityReportEntry>();
        public IReadOnlyList<RenderingQualityReportEntry> exciseSideGaps { get; set; } = Array.Empty<RenderingQualityReportEntry>();
        public IReadOnlyList<string> unscannedContractPageRefs { get; set; } = Array.Empty<string>();
        public IReadOnlyList<RenderingQualityReportEntry> needsReview { get; set; } = Array.Empty<RenderingQualityReportEntry>();
        public IReadOnlyList<RenderingQualityReportEntry> unreviewedPassOne { get; set; } = Array.Empty<RenderingQualityReportEntry>();
        public IReadOnlyList<RenderingQualityReportEntry> rejectedPassOne { get; set; } = Array.Empty<RenderingQualityReportEntry>();
        public IReadOnlyList<RenderingQualityReportEntry> acceptedLimitations { get; set; } = Array.Empty<RenderingQualityReportEntry>();
        public IReadOnlyList<RenderingQualityReportEntry> referenceDisagreements { get; set; } = Array.Empty<RenderingQualityReportEntry>();
        public IReadOnlyList<RenderingQualityPassOneTriageCluster> passOneTriage { get; set; } = Array.Empty<RenderingQualityPassOneTriageCluster>();
        public IReadOnlyList<RenderingQualityReportEntry> entries { get; set; } = Array.Empty<RenderingQualityReportEntry>();
    }

    internal sealed class RenderingQualitySummary
    {
        public int pagesScanned { get; set; }
        public int pdfsScanned { get; set; }
        public int contractFiles { get; set; }
        public int contractPages { get; set; }
        public int missingContractPages { get; set; }
        // #1519: the terms the exit code is made of. Each was derivable from
        // entries[] before and none of them was.
        public int expectationFailurePages { get; set; }
        public int unpinnedScannedPages { get; set; }
        public int unscannedContractPages { get; set; }
        public int exciseSideGapPages { get; set; }
        public int unreviewedPassOnePages { get; set; }
        public Dictionary<string, int> rawStatusCounts { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> releaseStatusCounts { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> qualityStatusCounts { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> pixelAgreementCounts { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> referenceSituationCounts { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> perceptualStatusCounts { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> fontAwareStatusCounts { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> targetBasisCounts { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> targetRendererCounts { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> rootCauseCounts { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> improvementPriorityCounts { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> confidenceCounts { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> passOneReviewStatusCounts { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> expectationResultCounts { get; set; } = new(StringComparer.Ordinal);
    }

    internal sealed class RenderingQualityPassOneTriageCluster
    {
        public string passOneReviewStatus { get; set; } = "";
        public string rootCause { get; set; } = "";
        public string targetBasis { get; set; } = "";
        public string targetRenderer { get; set; } = "";
        public string referenceSituation { get; set; } = "";
        public string? visualHumanImpact { get; set; }
        public string? visualCategory { get; set; }
        public string bestOracle { get; set; } = "";
        public string? contractStatus { get; set; }
        public int count { get; set; }
        public int pdfCount { get; set; }
        public IReadOnlyList<RenderingQualityPageRef> representativePages { get; set; } = Array.Empty<RenderingQualityPageRef>();
    }

    internal sealed class RenderingQualityPageRef
    {
        public string path { get; set; } = "";
        public int pageNumber { get; set; }
        public string qualityStatus { get; set; } = "";
        public double diffFraction { get; set; }
        public double mae { get; set; }
        public int? comparedOracles { get; set; }
        public int? agreeingOracles { get; set; }
        public int? oracleComparisonPairs { get; set; }
        public int? oracleDisagreeingPairs { get; set; }
        public bool? referenceCenterAgreement { get; set; }
        public int? exciseReferenceCenterRank { get; set; }
    }

    internal sealed class RenderingQualityReportEntry
    {
        public string path { get; set; } = "";
        public int pageNumber { get; set; }
        public string rawStatus { get; set; } = "";
        public string releaseStatus { get; set; } = "";
        public string qualityStatus { get; set; } = "";
        public string pixelAgreement { get; set; } = "";
        public string referenceSituation { get; set; } = "";
        public string targetBasis { get; set; } = "";
        public string? targetRenderer { get; set; }
        public string rootCause { get; set; } = "";
        public string improvementPriority { get; set; } = "";
        public string confidence { get; set; } = "";
        public string passOneReviewStatus { get; set; } = "";
        public string? trackedBy { get; set; }
        public string? bestOracle { get; set; }
        public string? visualHumanImpact { get; set; }
        public string? visualCategory { get; set; }
        public double diffFraction { get; set; }
        public double mae { get; set; }
        public int? comparedOracles { get; set; }
        public int? agreeingOracles { get; set; }
        // The pool the MISSING_CONTENT majority voted over (#976). Below three
        // it cannot reach a verdict, and this report is where someone would look
        // to find out that it did not.
        public int? comparableOracles { get; set; }
        public int? oracleComparisonPairs { get; set; }
        public int? oracleDisagreeingPairs { get; set; }
        public bool? referenceCenterAgreement { get; set; }
        public int? exciseReferenceCenterRank { get; set; }
        public string? qualityReason { get; set; }
        public string? contractStatus { get; set; }
        public string? expectedRawStatus { get; set; }
        public string? expectationResult { get; set; }
        public string? expectationFailure { get; set; }

        public static RenderingQualityReportEntry FromCorpusEntry(CorpusScanEntry entry)
            => new()
            {
                path = entry.path,
                pageNumber = entry.pageNumber,
                rawStatus = entry.status,
                releaseStatus = entry.releaseStatus ?? RenderingQualityUnknown,
                qualityStatus = entry.qualityStatus ?? RenderingQualityUnknown,
                pixelAgreement = entry.pixelAgreement ?? RenderingQualityUnknown,
                referenceSituation = entry.referenceSituation ?? RenderingQualityUnknown,
                targetBasis = entry.targetBasis ?? RenderingQualityUnknown,
                targetRenderer = entry.targetRenderer,
                rootCause = entry.rootCause ?? RenderingQualityUnknown,
                improvementPriority = entry.improvementPriority ?? RenderingQualityUnknown,
                confidence = entry.confidence ?? RenderingQualityUnknown,
                passOneReviewStatus = entry.passOneReviewStatus ?? PassOneReviewNotApplicable,
                trackedBy = entry.trackedBy,
                bestOracle = entry.bestOracle,
                visualHumanImpact = entry.visualHumanImpact,
                visualCategory = entry.visualCategory,
                diffFraction = entry.diffFraction,
                mae = entry.mae,
                comparedOracles = entry.comparedOracles,
                agreeingOracles = entry.agreeingOracles,
                comparableOracles = entry.comparableOracles,
                oracleComparisonPairs = entry.oracleComparisonPairs,
                oracleDisagreeingPairs = entry.oracleDisagreeingPairs,
                referenceCenterAgreement = entry.referenceCenterAgreement,
                exciseReferenceCenterRank = entry.exciseReferenceCenterRank,
                qualityReason = entry.qualityReason,
                contractStatus = entry.contractStatus,
                expectedRawStatus = entry.expectedStatus,
                expectationResult = entry.expectationResult,
                expectationFailure = entry.expectationFailure,
            };
    }
}
