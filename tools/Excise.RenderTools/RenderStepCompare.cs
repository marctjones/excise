using System.Collections.Concurrent;
using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Excise.ReferenceTools;
using SkiaSharp;

namespace Excise.RenderTools;

/// <summary>
/// Before/after comparison of two excise CLI builds for one step of a renderer change
/// (#2386): which contracted corpus pages changed pixels, whether each changed page moved
/// toward or away from the independent renderers, and render time on the fixed
/// reference-performance pages.
///
/// <para>Both builds run as subprocesses, so the tool never measures its own renderer and
/// the base build can be any commit. The oracles are the judge of a changed page; the two
/// excise builds are never compared against each other for correctness, only for change.</para>
/// </summary>
partial class Program
{
    static Command CreateRenderStepCompareCommand()
    {
        var baseCliOption = new Option<FileInfo>("--base-cli")
        {
            Description = "excise CLI of the commit before the step (an executable, or excise.dll run with dotnet).",
            Required = true,
        };
        var headCliOption = new Option<FileInfo>("--head-cli")
        {
            Description = "excise CLI of the commit with the step.",
            Required = true,
        };
        var baseLabelOption = new Option<string>("--base-label") { DefaultValueFactory = _ => "base" };
        var headLabelOption = new Option<string>("--head-label") { DefaultValueFactory = _ => "head" };
        var corpusOption = new Option<DirectoryInfo>("--corpus")
        {
            Description = "Corpus root the contract paths are relative to.",
            DefaultValueFactory = _ => new DirectoryInfo("test-pdfs"),
        };
        var contractsOption = new Option<DirectoryInfo>("--contracts")
        {
            Description = "Rendering-quality contracts; their pages are the page set.",
            DefaultValueFactory = _ => new DirectoryInfo("test-pdfs/rendering-contracts"),
        };
        var pathContainsOption = new Option<string?>("--contract-path-contains")
        {
            Description = "Only contracts whose PDF path contains this text.",
        };
        var maxPagesOption = new Option<int>("--max-pages-per-pdf")
        {
            Description = "Contracted pages to diff per PDF, lowest page numbers first; 0 = all.",
            DefaultValueFactory = _ => 0,
        };
        var dpiOption = new Option<int>("--dpi")
        {
            Description = "DPI for the pixel diff and the oracle distances.",
            DefaultValueFactory = _ => 96,
        };
        var oraclesOption = new Option<string>("--oracles")
        {
            Description = "Oracles judging changed pages: mutool, pdftocairo, pdfium, ghostscript (comma-separated).",
            DefaultValueFactory = _ => "mutool,pdftocairo,pdfium",
        };
        var fixturesOption = new Option<FileInfo>("--timing-fixtures")
        {
            Description = "Reference-performance fixture manifest timed on both builds.",
            DefaultValueFactory = _ => new FileInfo("tests/reference-performance/fixtures.json"),
        };
        var runsOption = new Option<int>("--runs")
        {
            Description = "Timed runs per fixture and build, interleaved base/head.",
            DefaultValueFactory = _ => 5,
        };
        var includeHeavyOption = new Option<bool>("--include-heavy") { Description = "Time the heavy fixtures too." };
        var skipDiffOption = new Option<bool>("--skip-diff") { Description = "Timing only." };
        var skipTimingOption = new Option<bool>("--skip-timing") { Description = "Pixel diff and oracle distances only." };
        var parallelOption = new Option<int>("--parallel")
        {
            Description = "Concurrent render processes in the diff phase; 0 = half the cores. Timing is always serial.",
            DefaultValueFactory = _ => 0,
        };
        var timeoutOption = new Option<int>("--timeout-ms")
        {
            Description = "Per-page render timeout.",
            DefaultValueFactory = _ => 60_000,
        };
        var keepImagesOption = new Option<int>("--keep-images")
        {
            Description = "Changed pages whose base/head/diff PNGs are kept, pages needing review first.",
            DefaultValueFactory = _ => 60,
        };
        var outputOption = new Option<DirectoryInfo>("--output-dir", "-o")
        {
            DefaultValueFactory = _ => new DirectoryInfo("logs/render-step/latest"),
        };

        var command = new Command("render-step-compare",
            "Compare two excise CLI builds: corpus pixel diff, oracle distance of changed pages, render time (#2386)")
        {
            baseCliOption, headCliOption, baseLabelOption, headLabelOption, corpusOption, contractsOption,
            pathContainsOption, maxPagesOption, dpiOption, oraclesOption, fixturesOption, runsOption,
            includeHeavyOption, skipDiffOption, skipTimingOption, parallelOption, timeoutOption, keepImagesOption,
            outputOption,
        };
        command.SetAction(parseResult =>
        {
            try
            {
                var oracleNames = ParseStepOracles(parseResult.GetValue(oraclesOption) ?? "");
                var options = new StepCompareOptions(
                    StepCli.From(parseResult.GetValue(baseCliOption)!, parseResult.GetValue(baseLabelOption) ?? "base"),
                    StepCli.From(parseResult.GetValue(headCliOption)!, parseResult.GetValue(headLabelOption) ?? "head"),
                    parseResult.GetValue(corpusOption)!.FullName,
                    parseResult.GetValue(contractsOption)!.FullName,
                    parseResult.GetValue(pathContainsOption),
                    Math.Max(0, parseResult.GetValue(maxPagesOption)),
                    Math.Max(18, parseResult.GetValue(dpiOption)),
                    oracleNames,
                    parseResult.GetValue(fixturesOption)!.FullName,
                    Math.Max(1, parseResult.GetValue(runsOption)),
                    parseResult.GetValue(includeHeavyOption),
                    parseResult.GetValue(skipDiffOption),
                    parseResult.GetValue(skipTimingOption),
                    parseResult.GetValue(parallelOption) is > 0 and var p ? p : Math.Max(1, Environment.ProcessorCount / 2),
                    Math.Max(1_000, parseResult.GetValue(timeoutOption)),
                    Math.Max(0, parseResult.GetValue(keepImagesOption)),
                    parseResult.GetValue(outputOption)!.FullName);
                var report = RunRenderStepCompare(options);
                WriteRenderStepReport(report, options.OutputDir);
                Console.WriteLine(StepSummaryLine(report));
                Console.WriteLine("Report: " + Path.Combine(options.OutputDir, "render-step.md"));
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Error: " + ex.Message);
                Environment.ExitCode = 1;
            }
        });
        return command;
    }

    internal static IReadOnlyList<string> ParseStepOracles(string value)
    {
        var known = new[] { "mutool", "pdftocairo", "pdfium", "ghostscript" };
        var names = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(n => n.ToLowerInvariant() switch { "poppler" => "pdftocairo", "gs" => "ghostscript", var x => x })
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var unknown = names.Where(n => n != "none" && !known.Contains(n)).ToArray();
        if (unknown.Length > 0)
            throw new ArgumentException($"Unknown oracle(s) {string.Join(", ", unknown)}. Use {string.Join(", ", known)} or none.");
        return names.Where(n => n != "none").ToArray();
    }

    internal sealed record StepCli(string FileName, IReadOnlyList<string> PrefixArgs, string Path, string Label)
    {
        public static StepCli From(FileInfo file, string label)
        {
            if (!file.Exists) throw new FileNotFoundException($"excise CLI not found: {file.FullName}");
            return file.Extension.Equals(".dll", StringComparison.OrdinalIgnoreCase)
                ? new StepCli("dotnet", new[] { file.FullName }, file.FullName, label)
                : new StepCli(file.FullName, Array.Empty<string>(), file.FullName, label);
        }
    }

    internal sealed record StepCompareOptions(
        StepCli Base, StepCli Head, string CorpusDir, string ContractsDir, string? PathContains, int MaxPagesPerPdf,
        int Dpi, IReadOnlyList<string> Oracles, string FixturesPath, int Runs, bool IncludeHeavy, bool SkipDiff,
        bool SkipTiming, int Parallel, int TimeoutMs, int KeepImages, string OutputDir);

    internal sealed record StepPage(string RelativePath, string FullPath, int PageNumber, string? Password)
    {
        public string Key => RelativePath + "#" + PageNumber.ToString(CultureInfo.InvariantCulture);
        public string FileStem
        {
            get
            {
                var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(RelativePath)))[..8].ToLowerInvariant();
                var name = System.IO.Path.GetFileNameWithoutExtension(RelativePath);
                if (name.Length > 40) name = name[..40];
                return $"{name}-{hash}-p{PageNumber}";
            }
        }
    }

    internal static StepCompareReport RunRenderStepCompare(StepCompareOptions options)
    {
        Directory.CreateDirectory(options.OutputDir);
        var report = new StepCompareReport
        {
            generatedUtc = DateTimeOffset.UtcNow.ToString("O"),
            baseLabel = options.Base.Label,
            headLabel = options.Head.Label,
            baseCli = options.Base.Path,
            headCli = options.Head.Path,
            dpi = options.Dpi,
            oracles = options.Oracles.Where(IsStepOracleAvailable).ToArray(),
            missingOracles = options.Oracles.Where(o => !IsStepOracleAvailable(o)).ToArray(),
            runtimeDescription = RuntimeInformation.FrameworkDescription,
        };

        if (!options.SkipDiff)
        {
            var pages = ResolveStepPages(options, report);
            report.pages = RunStepDiff(options, pages, report.oracles);
        }
        if (!options.SkipTiming)
            report.timing = RunStepTiming(options, report);
        return report;
    }

    private static List<StepPage> ResolveStepPages(StepCompareOptions options, StepCompareReport report)
    {
        var contracts = RenderingQualityContractSet.Load(options.ContractsDir);
        if (!string.IsNullOrWhiteSpace(options.PathContains))
            contracts = contracts.Filter(new RenderingQualityContractFilter(options.PathContains, null, null, null));
        var passwords = MergePasswordManifests(
            ResolveDefaultPasswordManifest(null, optOut: false), contracts.CreatePasswordManifest());
        var pages = new List<StepPage>();
        foreach (var (relative, pageNumbers) in contracts.CreatePageManifest().OrderBy(kvp => kvp.Key, StringComparer.Ordinal))
        {
            var full = Path.Combine(options.CorpusDir, relative);
            if (!File.Exists(full))
            {
                report.missingPdfs++;
                continue;
            }
            IEnumerable<int> ordered = pageNumbers.OrderBy(p => p);
            if (options.MaxPagesPerPdf > 0) ordered = ordered.Take(options.MaxPagesPerPdf);
            string? password = null;
            passwords?.TryGetValue(relative, out password);
            pages.AddRange(ordered.Select(p => new StepPage(relative, full, p, password)));
        }
        if (pages.Count == 0)
            throw new InvalidDataException(
                $"No contracted page resolved to a PDF under {options.CorpusDir} ({report.missingPdfs} contracted PDFs missing). "
                + "Fetch the corpora (scripts/check-test-prereqs.sh) or pass --corpus.");
        return pages;
    }

    // ---- diff phase ----------------------------------------------------------------------

    private const int StepChunkPages = 25;

    private static List<StepPageResult> RunStepDiff(StepCompareOptions options, IReadOnlyList<StepPage> pages, IReadOnlyList<string> oracles)
    {
        var work = Path.Combine(options.OutputDir, "work");
        if (Directory.Exists(work)) Directory.Delete(work, recursive: true);
        var baseDir = Directory.CreateDirectory(Path.Combine(work, "base")).FullName;
        var headDir = Directory.CreateDirectory(Path.Combine(work, "head")).FullName;
        var chunks = pages.GroupBy(p => p.FullPath, StringComparer.Ordinal)
            .SelectMany(g => g.Chunk(StepChunkPages))
            .ToArray();

        var results = new ConcurrentBag<StepPageResult>();
        var done = 0;
        var sw = Stopwatch.StartNew();
        Parallel.ForEach(chunks, new ParallelOptions { MaxDegreeOfParallelism = options.Parallel }, chunk =>
        {
            var baseOut = RenderStepChunk(options.Base, chunk, baseDir, options.Dpi, options.TimeoutMs);
            var headOut = RenderStepChunk(options.Head, chunk, headDir, options.Dpi, options.TimeoutMs);
            foreach (var page in chunk)
                results.Add(CompareStepPage(page, baseOut[page.Key], headOut[page.Key], options, oracles));
            var n = Interlocked.Add(ref done, chunk.Length);
            Console.Error.WriteLine($"render-step: {n}/{pages.Count} pages ({sw.Elapsed.TotalSeconds:0}s)");
        });

        var ordered = results.OrderBy(r => StepVerdictRank(r.verdict)).ThenByDescending(r => r.changedPixelFraction ?? 0)
            .ThenBy(r => r.path, StringComparer.Ordinal).ThenBy(r => r.page).ToList();
        KeepStepImages(ordered, options, baseDir, headDir);
        Directory.Delete(work, recursive: true);
        return ordered;
    }

    /// <summary>
    /// Renders a chunk of one PDF's pages in one process with <c>excise batch</c> (every CLI
    /// since the automation API has it), so a 6,000-page corpus does not pay .NET startup
    /// 12,000 times. A page the batch did not produce (a hang that hit the chunk timeout, a
    /// crash) is retried alone with <c>excise render</c> under the per-page timeout.
    /// </summary>
    private static Dictionary<string, StepRender> RenderStepChunk(StepCli cli, StepPage[] chunk, string outDir, int dpi, int timeoutMs)
    {
        var outputs = chunk.ToDictionary(p => p.Key, p => Path.Combine(outDir, p.FileStem + ".png"), StringComparer.Ordinal);
        var workflowPath = Path.Combine(outDir, chunk[0].FileStem + ".workflow.json");
        var steps = chunk.Select(p => new Dictionary<string, object?>
        {
            ["id"] = "p" + p.PageNumber.ToString(CultureInfo.InvariantCulture),
            ["command"] = "render.page",
            ["input"] = p.FullPath,
            ["output"] = outputs[p.Key],
            ["page"] = p.PageNumber,
            ["dpi"] = dpi,
            ["password"] = p.Password,
            ["ignorePermissions"] = true,
        }).ToArray();
        File.WriteAllText(workflowPath, JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["schemaVersion"] = 1,
            ["stopOnError"] = false,
            ["steps"] = steps,
        }));
        // A chunk normally takes well under a second a page; this bounds a hang without
        // waiting the full per-page timeout for every page behind it.
        var chunkTimeout = Math.Min(timeoutMs * chunk.Length, timeoutMs + 10_000 * chunk.Length);
        RunProcess(cli.FileName, cli.PrefixArgs.Concat(new[] { "batch", workflowPath, "--json" }).ToArray(), chunkTimeout);
        File.Delete(workflowPath);

        var result = new Dictionary<string, StepRender>(StringComparer.Ordinal);
        foreach (var page in chunk)
        {
            var output = outputs[page.Key];
            if (File.Exists(output))
            {
                result[page.Key] = new StepRender(output, null);
                continue;
            }
            var args = cli.PrefixArgs.Concat(new[]
            {
                "render", page.FullPath, "--page", page.PageNumber.ToString(CultureInfo.InvariantCulture),
                "--dpi", dpi.ToString(CultureInfo.InvariantCulture), "--output", output, "--ignore-permissions",
            }).Concat(page.Password is null ? Array.Empty<string>() : new[] { "--password", page.Password }).ToArray();
            var single = RunProcess(cli.FileName, args, timeoutMs);
            result[page.Key] = File.Exists(output)
                ? new StepRender(output, null)
                : new StepRender(null, single.TimedOut ? "TIMEOUT" : FirstLine(single.StandardError) ?? FirstLine(single.StandardOutput) ?? "no output");
        }
        return result;
    }

    private static string? FirstLine(string? text)
        => string.IsNullOrWhiteSpace(text) ? null : text.Trim().Split('\n')[0].Trim();

    private sealed record StepRender(string? PngPath, string? Error);

    private static StepPageResult CompareStepPage(StepPage page, StepRender baseRender, StepRender headRender,
        StepCompareOptions options, IReadOnlyList<string> oracles)
    {
        var result = new StepPageResult
        {
            path = page.RelativePath,
            page = page.PageNumber,
            fileStem = page.FileStem,
            baseError = baseRender.Error,
            headError = headRender.Error,
        };
        if (baseRender.PngPath is null || headRender.PngPath is null)
        {
            result.verdict = baseRender.PngPath is null && headRender.PngPath is null ? "BOTH_FAILED"
                : baseRender.PngPath is null ? "BASE_FAILED" : "HEAD_FAILED";
            return result;
        }

        using var baseBitmap = SKBitmap.Decode(baseRender.PngPath);
        using var headBitmap = SKBitmap.Decode(headRender.PngPath);
        if (baseBitmap is null || headBitmap is null)
        {
            result.verdict = baseBitmap is null ? "BASE_FAILED" : "HEAD_FAILED";
            return result;
        }
        result.width = baseBitmap.Width;
        result.height = baseBitmap.Height;
        var baseRgba = StepImage.From(baseBitmap, baseBitmap.Width, baseBitmap.Height);
        var sizeChanged = headBitmap.Width != baseBitmap.Width || headBitmap.Height != baseBitmap.Height;
        if (sizeChanged) result.headSize = $"{headBitmap.Width}x{headBitmap.Height}";
        var headRgba = StepImage.From(headBitmap, baseBitmap.Width, baseBitmap.Height);

        var change = StepImage.Diff(baseRgba, headRgba);
        result.changedPixels = change.ChangedPixels;
        result.changedPixelFraction = (double)change.ChangedPixels / Math.Max(1, baseRgba.Width * baseRgba.Height);
        result.visiblyChangedPixels = change.VisiblyChangedPixels;
        result.maxChannelDelta = change.MaxDelta;
        if (change.ChangedPixels == 0 && !sizeChanged)
        {
            result.verdict = "UNCHANGED";
            return result;
        }
        result.changeBox = change.Box is { } b ? $"{b.Left},{b.Top},{b.Right},{b.Bottom}" : null;

        var region = StepImage.Inflate(change.Box ?? new SKRectI(0, 0, baseRgba.Width, baseRgba.Height), 4, baseRgba.Width, baseRgba.Height);
        var judged = new List<StepOracleDistance>();
        foreach (var oracle in oracles)
        {
            var rendered = RenderStepOracle(oracle, page, options.Dpi, options.TimeoutMs);
            using var bitmap = rendered.Bitmap;
            if (bitmap is null)
            {
                judged.Add(new StepOracleDistance { oracle = oracle, status = rendered.Status, error = rendered.ErrorMessage });
                continue;
            }
            var reference = StepImage.From(bitmap, baseRgba.Width, baseRgba.Height);
            var distance = new StepOracleDistance
            {
                oracle = oracle,
                status = "OK",
                baseRegionMae = StepImage.MeanAbsoluteError(baseRgba, reference, region),
                headRegionMae = StepImage.MeanAbsoluteError(headRgba, reference, region),
                basePageMae = StepImage.MeanAbsoluteError(baseRgba, reference, null),
                headPageMae = StepImage.MeanAbsoluteError(headRgba, reference, null),
            };
            distance.direction = StepDirection(distance.baseRegionMae, distance.headRegionMae);
            judged.Add(distance);
        }
        result.oracles = judged;
        result.verdict = StepPageVerdict(judged.Where(d => d.status == "OK").Select(d => d.direction!).ToArray(), sizeChanged);
        return result;
    }

    /// <summary>
    /// A changed region's mean absolute error against one oracle must move by 2% and by
    /// 0.05/255 before it counts as a direction: a re-quantised antialiasing edge moves
    /// both sides by noise.
    /// </summary>
    internal static string StepDirection(double baseMae, double headMae)
    {
        var delta = headMae - baseMae;
        var threshold = Math.Max(0.05, 0.02 * baseMae);
        return delta < -threshold ? "TOWARD" : delta > threshold ? "AWAY" : "SAME";
    }

    /// <summary>
    /// #2386: every changed page must move toward mutool, pdftocairo and PDFium. TOWARD_ALL is
    /// that; anything with an AWAY needs a look.
    /// </summary>
    internal static string StepPageVerdict(IReadOnlyList<string> directions, bool sizeChanged)
    {
        if (sizeChanged) return "SIZE_CHANGED";
        if (directions.Count == 0) return "CHANGED_NO_ORACLE";
        var toward = directions.Count(d => d == "TOWARD");
        var away = directions.Count(d => d == "AWAY");
        if (away > 0) return toward > 0 ? "MIXED" : "AWAY";
        if (toward == directions.Count) return "TOWARD_ALL";
        return toward > 0 ? "TOWARD_SOME" : "SAME_DISTANCE";
    }

    internal static int StepVerdictRank(string? verdict) => verdict switch
    {
        "HEAD_FAILED" => 0,
        "AWAY" => 1,
        "MIXED" => 2,
        "SIZE_CHANGED" => 3,
        "CHANGED_NO_ORACLE" => 4,
        "SAME_DISTANCE" => 5,
        "TOWARD_SOME" => 6,
        "TOWARD_ALL" => 7,
        "BASE_FAILED" => 8,
        "BOTH_FAILED" => 9,
        _ => 10,
    };

    private static bool StepNeedsReview(string? verdict) => StepVerdictRank(verdict) <= 5;

    private static bool IsStepOracleAvailable(string oracle) => oracle switch
    {
        "mutool" => MutoolReferenceRenderer.IsAvailable,
        "pdftocairo" => PdftocairoReferenceRenderer.IsAvailable,
        "pdfium" => PdfiumNativeReferenceRenderer.IsAvailable,
        "ghostscript" => GhostscriptReferenceRenderer.IsAvailable,
        _ => false,
    };

    private static ReferenceRenderResult RenderStepOracle(string oracle, StepPage page, int dpi, int timeoutMs) => oracle switch
    {
        "mutool" => MutoolReferenceRenderer.TryRenderPage(page.FullPath, page.PageNumber, dpi, timeoutMs, page.Password),
        "pdftocairo" => PdftocairoReferenceRenderer.TryRenderPage(page.FullPath, page.PageNumber, dpi, timeoutMs, page.Password),
        // Annotations drawn, as the other oracles and excise draw them (#1020).
        "pdfium" => PdfiumNativeReferenceRenderer.TryRenderPage(page.FullPath, page.PageNumber, dpi, page.Password, renderAnnotations: true),
        "ghostscript" => GhostscriptReferenceRenderer.TryRenderPage(page.FullPath, page.PageNumber, dpi, timeoutMs, page.Password),
        _ => new ReferenceRenderResult(null, "UNKNOWN_ORACLE", oracle, 0),
    };

    private static void KeepStepImages(List<StepPageResult> ordered, StepCompareOptions options, string baseDir, string headDir)
    {
        var imagesDir = Path.Combine(options.OutputDir, "images");
        if (Directory.Exists(imagesDir)) Directory.Delete(imagesDir, recursive: true);
        var kept = 0;
        foreach (var page in ordered)
        {
            if (kept >= options.KeepImages) break;
            if (page.verdict is "UNCHANGED" or "BOTH_FAILED" or "BASE_FAILED" or "HEAD_FAILED") continue;
            Directory.CreateDirectory(imagesDir);
            var basePng = Path.Combine(baseDir, page.fileStem + ".png");
            var headPng = Path.Combine(headDir, page.fileStem + ".png");
            if (!File.Exists(basePng) || !File.Exists(headPng)) continue;
            File.Copy(basePng, Path.Combine(imagesDir, page.fileStem + ".base.png"), overwrite: true);
            File.Copy(headPng, Path.Combine(imagesDir, page.fileStem + ".head.png"), overwrite: true);
            using var b = SKBitmap.Decode(basePng);
            using var h = SKBitmap.Decode(headPng);
            if (b is not null && h is not null)
                StepImage.WriteDiff(StepImage.From(b, b.Width, b.Height), StepImage.From(h, b.Width, b.Height),
                    Path.Combine(imagesDir, page.fileStem + ".diff.png"));
            page.images = "images/" + page.fileStem + ".{base,head,diff}.png";
            kept++;
        }
    }

    // ---- timing phase --------------------------------------------------------------------

    private static List<StepTimingResult> RunStepTiming(StepCompareOptions options, StepCompareReport report)
    {
        var manifest = JsonSerializer.Deserialize<ReferencePerformanceManifest>(File.ReadAllText(options.FixturesPath), BenchmarkJsonOptions)
            ?? throw new InvalidDataException("Timing fixture manifest is empty or invalid.");
        var root = FindRepositoryRoot() ?? Directory.GetCurrentDirectory();
        var results = new List<StepTimingResult>();
        var tmp = Directory.CreateDirectory(Path.Combine(options.OutputDir, "timing-work")).FullName;
        foreach (var fixture in manifest.fixtures.Where(f => options.IncludeHeavy || !f.heavy))
        {
            var path = Path.IsPathRooted(fixture.path) ? fixture.path : Path.Combine(root, fixture.path);
            var row = new StepTimingResult { fixture = fixture.id, page = fixture.page, dpi = fixture.dpi, cohort = fixture.cohort };
            results.Add(row);
            if (!File.Exists(path))
            {
                row.status = "MISSING_FIXTURE";
                continue;
            }
            var baseRuns = new List<StepTimedRun>();
            var headRuns = new List<StepTimedRun>();
            // ABBA: alternate which build goes first, so drift in machine load during the
            // run lands on both sides instead of on whichever build ran second.
            for (var run = 0; run < options.Runs; run++)
            {
                var order = run % 2 == 0 ? new[] { false, true } : new[] { true, false };
                foreach (var isHead in order)
                {
                    var cli = isHead ? options.Head : options.Base;
                    (isHead ? headRuns : baseRuns).Add(TimeStepRender(cli, path, fixture.page, fixture.dpi, options.TimeoutMs, tmp));
                }
            }
            row.baseRenderMs = MedianOf(baseRuns.Select(r => r.RenderMs));
            row.headRenderMs = MedianOf(headRuns.Select(r => r.RenderMs));
            row.baseWallMs = MedianOf(baseRuns.Select(r => (double?)r.WallMs));
            row.headWallMs = MedianOf(headRuns.Select(r => (double?)r.WallMs));
            row.basePeakRssBytes = Median(baseRuns.Select(r => r.PeakRss));
            row.headPeakRssBytes = Median(headRuns.Select(r => r.PeakRss));
            row.renderRatio = row.baseRenderMs is > 0 && row.headRenderMs is not null ? row.headRenderMs / row.baseRenderMs : null;
            row.baseRuntimeMode = baseRuns.Select(r => r.Mode).FirstOrDefault(m => m is not null);
            row.headRuntimeMode = headRuns.Select(r => r.Mode).FirstOrDefault(m => m is not null);
            var failures = baseRuns.Concat(headRuns).Where(r => r.Error is not null).Select(r => r.Error!).Distinct().ToArray();
            row.status = failures.Length == 0 ? "OK" : "ERROR";
            row.error = failures.Length == 0 ? null : string.Join("; ", failures);
        }
        Directory.Delete(tmp, recursive: true);
        var modes = results.SelectMany(r => new[] { r.baseRuntimeMode, r.headRuntimeMode }).Where(m => m is not null).Distinct().ToArray();
        if (modes.Length > 1)
            report.warnings.Add($"The two builds report different codegen modes ({string.Join(", ", modes)}); their render times are not comparable.");
        return results;
    }

    private sealed record StepTimedRun(double? RenderMs, long WallMs, long? PeakRss, string? Mode, string? Error);

    private static StepTimedRun TimeStepRender(StepCli cli, string path, int page, int dpi, int timeoutMs, string tmp)
    {
        var output = Path.Combine(tmp, Guid.NewGuid().ToString("N") + ".png");
        var args = cli.PrefixArgs.Concat(new[]
        {
            "render", path, "--page", page.ToString(CultureInfo.InvariantCulture), "--dpi", dpi.ToString(CultureInfo.InvariantCulture),
            "--output", output, "--json", "--ignore-permissions",
        }).ToArray();
        var sw = Stopwatch.StartNew();
        var result = RunProcess(cli.FileName, args, timeoutMs);
        sw.Stop();
        if (File.Exists(output)) File.Delete(output);
        if (result.ExitCode != 0)
            return new StepTimedRun(null, sw.ElapsedMilliseconds, null, null,
                cli.Label + ": " + (result.TimedOut ? "TIMEOUT" : FirstLine(result.StandardError) ?? "exit " + result.ExitCode));
        var phases = TryReadCliPhaseTimings(result.StandardOutput);
        return new StepTimedRun(phases.render, sw.ElapsedMilliseconds, result.PeakWorkingSetBytes, phases.runtimeMode, null);
    }

    // ---- report --------------------------------------------------------------------------

    internal static string StepSummaryLine(StepCompareReport report)
    {
        var sb = new StringBuilder($"render-step {report.baseLabel} -> {report.headLabel}:");
        if (report.pages is { } pages)
        {
            sb.Append(CultureInfo.InvariantCulture, $" {pages.Count} pages, {pages.Count(p => p.verdict is not ("UNCHANGED" or "BOTH_FAILED"))} changed");
            sb.Append(CultureInfo.InvariantCulture, $", {pages.Count(p => StepNeedsReview(p.verdict))} need review");
            var failed = pages.Count(p => p.verdict == "BOTH_FAILED");
            if (failed > 0) sb.Append(CultureInfo.InvariantCulture, $", {failed} failed in both builds");
        }
        if (report.timing is { } timing)
        {
            var ratios = timing.Where(t => t.renderRatio is not null).Select(t => t.renderRatio!.Value).OrderBy(r => r).ToArray();
            if (ratios.Length > 0)
                sb.Append(CultureInfo.InvariantCulture, $"; render time head/base median {ratios[(ratios.Length - 1) / 2]:0.00}x over {ratios.Length} fixtures");
        }
        return sb.ToString();
    }

    private static void WriteRenderStepReport(StepCompareReport report, string outputDir)
    {
        Directory.CreateDirectory(outputDir);
        File.WriteAllText(Path.Combine(outputDir, "render-step.json"), JsonSerializer.Serialize(report, BenchmarkJsonOptions));
        File.WriteAllText(Path.Combine(outputDir, "render-step.md"), BuildRenderStepMarkdown(report));
    }

    internal static string BuildRenderStepMarkdown(StepCompareReport report)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine(inv, $"# Render step: `{report.baseLabel}` → `{report.headLabel}`");
        sb.AppendLine();
        sb.AppendLine(inv, $"- {report.summary}");
        sb.AppendLine(inv, $"- Generated {report.generatedUtc}; {report.runtimeDescription}; both builds run as subprocesses.");
        var missing = report.missingOracles.Count > 0 ? $" (not available: {string.Join(", ", report.missingOracles)})" : "";
        sb.AppendLine(inv, $"- Oracles: {(report.oracles.Count == 0 ? "none" : string.Join(", ", report.oracles))}{missing}");
        foreach (var warning in report.warnings) sb.AppendLine(inv, $"- **Warning:** {warning}");
        sb.AppendLine();

        if (report.pages is { } pages)
        {
            sb.AppendLine(inv, $"## Pixel diff at {report.dpi} dpi");
            sb.AppendLine();
            sb.AppendLine("A changed page is judged by its changed region (the bounding box of changed pixels plus 4 px) against each oracle:");
            sb.AppendLine("mean absolute error per channel, base → head. #2386 asks every changed page to move toward all of them.");
            if (report.missingPdfs > 0)
                sb.AppendLine(inv, $"{report.missingPdfs} contracted PDFs are not on disk and were skipped.");
            sb.AppendLine();
            sb.AppendLine("| Verdict | Pages |");
            sb.AppendLine("|---|---:|");
            foreach (var group in pages.GroupBy(p => p.verdict).OrderBy(g => StepVerdictRank(g.Key)))
                sb.AppendLine(inv, $"| {group.Key} | {group.Count()} |");
            sb.AppendLine(inv, $"| **total** | {pages.Count} |");
            sb.AppendLine();

            var changed = pages.Where(p => p.verdict is not ("UNCHANGED" or "BOTH_FAILED")).ToArray();
            if (changed.Length > 0)
            {
                var oracleNames = changed.SelectMany(p => p.oracles).Select(o => o.oracle).Distinct().ToArray();
                sb.AppendLine("| Page | Verdict | Changed px | Max Δ | " + string.Join(" | ", oracleNames) + " | Images |");
                sb.AppendLine("|---|---|---:|---:|" + string.Concat(oracleNames.Select(_ => "---|")) + "---|");
                foreach (var p in changed.Take(300))
                {
                    var cells = oracleNames.Select(name =>
                    {
                        var d = p.oracles.FirstOrDefault(o => o.oracle == name);
                        if (d is null) return "";
                        if (d.status != "OK") return d.status;
                        var mark = d.direction switch { "TOWARD" => "✓", "AWAY" => "✗", _ => "=" };
                        return string.Format(inv, "{0:0.00}→{1:0.00} {2}", d.baseRegionMae, d.headRegionMae, mark);
                    });
                    var error = p.headError ?? p.baseError;
                    string line =
                        $"| `{p.path}` p{p.page} | {p.verdict}{(p.headSize is null ? "" : " (head " + p.headSize + ")")}{(error is null ? "" : ": " + error.Replace('|', '/'))} | "
                        + $"{(p.changedPixelFraction is { } f ? f.ToString("P2", inv) : "")} | {p.maxChannelDelta?.ToString(inv) ?? ""} | "
                        + string.Join(" | ", cells) + $" | {p.images ?? ""} |";
                    sb.AppendLine(line);
                }
                if (changed.Length > 300) sb.AppendLine(inv, $"\n{changed.Length - 300} more changed pages are in render-step.json.");
                sb.AppendLine();
            }
        }

        if (report.timing is { } timing)
        {
            sb.AppendLine("## Render time");
            sb.AppendLine();
            sb.AppendLine("Median of interleaved fresh-process runs. `render ms` is the CLI's own in-process figure (no .NET startup);");
            sb.AppendLine("both builds are measured in the same minutes, so the ratio holds where the absolute numbers drift.");
            sb.AppendLine();
            sb.AppendLine("| Fixture | Cohort | DPI | base render ms | head render ms | head/base | base RSS MiB | head RSS MiB | Status |");
            sb.AppendLine("|---|---|---:|---:|---:|---:|---:|---:|---|");
            foreach (var t in timing)
                sb.AppendLine(
                    $"| `{t.fixture}` | {t.cohort} | {t.dpi} | {Fmt(t.baseRenderMs)} | {Fmt(t.headRenderMs)} | "
                    + $"{(t.renderRatio is { } r ? r.ToString("0.00", inv) + "x" : "")} | {ToMib(t.basePeakRssBytes)} | {ToMib(t.headPeakRssBytes)} | "
                    + $"{t.status}{(t.error is null ? "" : ": " + t.error.Replace('|', '/'))} |");
            sb.AppendLine();
        }
        return sb.ToString();
    }

    internal sealed class StepCompareReport
    {
        public int schemaVersion { get; set; } = 1;
        public string generatedUtc { get; set; } = "";
        public string baseLabel { get; set; } = "";
        public string headLabel { get; set; } = "";
        public string baseCli { get; set; } = "";
        public string headCli { get; set; } = "";
        public int dpi { get; set; }
        public IReadOnlyList<string> oracles { get; set; } = Array.Empty<string>();
        public IReadOnlyList<string> missingOracles { get; set; } = Array.Empty<string>();
        public string runtimeDescription { get; set; } = "";
        public int missingPdfs { get; set; }
        public List<string> warnings { get; set; } = new();
        public string summary => StepSummaryLine(this);
        public List<StepPageResult>? pages { get; set; }
        public List<StepTimingResult>? timing { get; set; }
    }

    internal sealed class StepPageResult
    {
        public string path { get; set; } = "";
        public int page { get; set; }
        public string verdict { get; set; } = "";
        public string fileStem { get; set; } = "";
        public int? width { get; set; }
        public int? height { get; set; }
        public string? headSize { get; set; }
        public long? changedPixels { get; set; }
        public double? changedPixelFraction { get; set; }
        public long? visiblyChangedPixels { get; set; }
        public int? maxChannelDelta { get; set; }
        public string? changeBox { get; set; }
        public string? baseError { get; set; }
        public string? headError { get; set; }
        public string? images { get; set; }
        public List<StepOracleDistance> oracles { get; set; } = new();
    }

    internal sealed class StepOracleDistance
    {
        public string oracle { get; set; } = "";
        public string status { get; set; } = "";
        public string? error { get; set; }
        public double baseRegionMae { get; set; }
        public double headRegionMae { get; set; }
        public double basePageMae { get; set; }
        public double headPageMae { get; set; }
        public string? direction { get; set; }
    }

    internal sealed class StepTimingResult
    {
        public string fixture { get; set; } = "";
        public string cohort { get; set; } = "";
        public int page { get; set; }
        public int dpi { get; set; }
        public string status { get; set; } = "";
        public string? error { get; set; }
        public double? baseRenderMs { get; set; }
        public double? headRenderMs { get; set; }
        public double? renderRatio { get; set; }
        public double? baseWallMs { get; set; }
        public double? headWallMs { get; set; }
        public long? basePeakRssBytes { get; set; }
        public long? headPeakRssBytes { get; set; }
        public string? baseRuntimeMode { get; set; }
        public string? headRuntimeMode { get; set; }
    }
}

/// <summary>An opaque RGBA image composited on white, for the step comparison's own pixel loops.</summary>
internal sealed class StepImage
{
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required byte[] Rgba { get; init; }

    /// <summary>Draws <paramref name="source"/> over white at the target size (oracles render a pixel wider or narrower).</summary>
    public static StepImage From(SKBitmap source, int width, int height)
    {
        var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        using var target = new SKBitmap(info);
        using (var canvas = new SKCanvas(target))
        {
            canvas.Clear(SKColors.White);
            using var image = SKImage.FromBitmap(source);
            canvas.DrawImage(image, new SKRect(0, 0, width, height), new SKSamplingOptions(SKFilterMode.Linear));
        }
        return new StepImage { Width = width, Height = height, Rgba = target.GetPixelSpan().ToArray() };
    }

    public sealed record Change(long ChangedPixels, long VisiblyChangedPixels, int MaxDelta, SKRectI? Box);

    /// <summary>Visibly changed: a channel moved more than 64/255, DifferentialMetrics' tolerance.</summary>
    public static Change Diff(StepImage a, StepImage b)
    {
        long changed = 0, visible = 0;
        var max = 0;
        int left = int.MaxValue, top = int.MaxValue, right = -1, bottom = -1;
        for (var y = 0; y < a.Height; y++)
        {
            var row = y * a.Width * 4;
            for (var x = 0; x < a.Width; x++)
            {
                var i = row + x * 4;
                var d = Math.Max(Math.Abs(a.Rgba[i] - b.Rgba[i]), Math.Max(Math.Abs(a.Rgba[i + 1] - b.Rgba[i + 1]), Math.Abs(a.Rgba[i + 2] - b.Rgba[i + 2])));
                if (d == 0) continue;
                changed++;
                if (d > 64) visible++;
                if (d > max) max = d;
                if (x < left) left = x;
                if (x > right) right = x;
                if (y < top) top = y;
                if (y > bottom) bottom = y;
            }
        }
        return new Change(changed, visible, max, changed == 0 ? null : new SKRectI(left, top, right + 1, bottom + 1));
    }

    public static SKRectI Inflate(SKRectI box, int by, int width, int height)
        => new(Math.Max(0, box.Left - by), Math.Max(0, box.Top - by), Math.Min(width, box.Right + by), Math.Min(height, box.Bottom + by));

    /// <summary>Mean absolute error per channel in 0..255, over <paramref name="region"/> or the whole image.</summary>
    public static double MeanAbsoluteError(StepImage a, StepImage b, SKRectI? region)
    {
        var r = region ?? new SKRectI(0, 0, a.Width, a.Height);
        long sum = 0, count = 0;
        for (var y = r.Top; y < r.Bottom; y++)
        {
            var row = y * a.Width * 4;
            for (var x = r.Left; x < r.Right; x++)
            {
                var i = row + x * 4;
                sum += Math.Abs(a.Rgba[i] - b.Rgba[i]) + Math.Abs(a.Rgba[i + 1] - b.Rgba[i + 1]) + Math.Abs(a.Rgba[i + 2] - b.Rgba[i + 2]);
                count += 3;
            }
        }
        return count == 0 ? 0 : (double)sum / count;
    }

    /// <summary>Head in grey, pixels that changed in red (darker in base) or blue (darker in head).</summary>
    public static void WriteDiff(StepImage baseImage, StepImage head, string path)
    {
        var info = new SKImageInfo(head.Width, head.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        using var bitmap = new SKBitmap(info);
        var pixels = new byte[head.Rgba.Length];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var baseLuma = (baseImage.Rgba[i] + baseImage.Rgba[i + 1] + baseImage.Rgba[i + 2]) / 3;
            var headLuma = (head.Rgba[i] + head.Rgba[i + 1] + head.Rgba[i + 2]) / 3;
            var same = baseImage.Rgba[i] == head.Rgba[i] && baseImage.Rgba[i + 1] == head.Rgba[i + 1] && baseImage.Rgba[i + 2] == head.Rgba[i + 2];
            if (same)
            {
                var faded = (byte)(192 + headLuma / 4);
                pixels[i] = pixels[i + 1] = pixels[i + 2] = faded;
            }
            else if (baseLuma <= headLuma)
            {
                pixels[i] = 220; pixels[i + 1] = 30; pixels[i + 2] = 30;
            }
            else
            {
                pixels[i] = 30; pixels[i + 1] = 60; pixels[i + 2] = 230;
            }
            pixels[i + 3] = 255;
        }
        Marshal.Copy(pixels, 0, bitmap.GetPixels(), pixels.Length);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        using var stream = File.Create(path);
        data.SaveTo(stream);
    }
}
