using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using Excise.Content.Text;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.TestSupport;
using Xunit;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;

namespace Excise.Rendering.Tests.Differential;

/// <summary>
/// Corpus-wide text-extraction parity report (#645) — the measurement #513
/// needs before it touches the shared font resolver. For every page of every
/// PDF in test-pdfs/smoke (downloaded government forms) and
/// test-pdfs/sample-pdfs (checked-in edge-case fixtures, including the CJK
/// case below), extracts with excise and with mutool and records:
///   - coverage ratio (excise Unicode letter/digit count ÷ mutool's) — catches
///     UNDER-extraction (redaction can't remove what it can't read: #637).
///     Deliberately counted on the RAW extraction via <see cref="char.IsLetterOrDigit(char)"/>,
///     not the ASCII-folded <see cref="Normalize"/> form used for similarity below:
///     folding to ASCII before counting would silently discard every non-Latin
///     character from BOTH sides and hide exactly the failure #645 names —
///     CJK/CID text extracting as empty (see RealWorldSearchTests.CjkFixture_*).
///     A coverage metric that can't see non-Latin loss is not a coverage metric.
///   - content similarity (bigram Jaccard on the ASCII-folded form, same
///     metric as <see cref="TextExtractionDifferentialTests"/>) — catches
///     WRONG content surviving alongside or instead of the real text
///     (marked-content /Artifact leaking into extraction, page 1 of
///     irs-1040-instructions.pdf). Folding is fine here because similarity's
///     job is fuzzy content matching, not counting what exists.
///
/// This test is the GENERATOR, not the gate. It requires mutool and the
/// smoke corpus, both of which CI's PR runners lack (see the Differential
/// exclusion in ci.yml) — exactly the kind of dependency that must never be
/// allowed to define whether the *gate* passes (see the no-self-oracle
/// principle and #619 skip-budget doc). The actual enforcement is
/// scripts/check-extraction-parity.sh, which
/// fails LOUDLY — not silently skips — when
/// mutool or the corpus is unavailable.
/// </summary>
[Trait("Kind", "Oracle")]
public sealed class ExtractionParityTests
{
    private readonly ITestOutputHelper _output;

    public ExtractionParityTests(ITestOutputHelper output)
    {
        _output = output;
    }

    /// <summary>
    /// Pages scoring below this coverage or similarity go into the report's
    /// worklist, ordered worst-first, with the page's font resources attached
    /// so #513-#515 have a blast-radius-ordered starting point.
    /// </summary>
    private const double WorklistThreshold = 0.95;

    [Fact]
    public void PageTextOrderStrategy_KnownFormAndTablePages_RemainRawStream()
    {
        var root = LocateRepoRoot();
        Assert.SkipWhen(root == null,
            "could not locate repo root (excise.sln not found above AppContext.BaseDirectory)");

        // These are the real pages that exposed #947 and the adjacent table
        // false-positive risk. sample-pdfs is checked in; smoke PDFs are
        // downloaded release fixtures and participate whenever present.
        var cases = new (string RelativePath, int Page)[]
        {
            ("test-pdfs/smoke/state-ds82-passport-renewal.pdf", 2),
            ("test-pdfs/smoke/state-ds82-passport-renewal.pdf", 3),
            ("test-pdfs/smoke/state-ds82-passport-renewal.pdf", 4),
            ("test-pdfs/smoke/state-ds82-passport-renewal.pdf", 5),
            ("test-pdfs/smoke/state-ds82-passport-renewal.pdf", 6),
            ("test-pdfs/smoke/irs-1040-instructions.pdf", 13),
            ("test-pdfs/smoke/irs-1040-instructions.pdf", 117),
            ("test-pdfs/smoke/scotus-trump-v-us.pdf", 3),
        };

        // #1538: the smoke corpus is DOWNLOADED (scripts/download-smoke-corpus.sh)
        // and test-pdfs/* is gitignored, so on a checkout that has not fetched
        // it every case was `continue`d and the run fell through to an
        // assertion claiming three "checked-in" files were missing. That points
        // a reader at repository corruption instead of at an un-downloaded
        // corpus — the #1527 shape with the polarity reversed: not a skip with
        // a false reason, but a FAILURE with a false reason, which the #1172
        // gate cannot see at all because the test does not skip.
        //
        // Absent corpus is now a skip whose reason carries the absolute paths
        // that were searched, so check-skip-budget.sh can re-test the claim and
        // fail a skip that lies.
        var present = cases
            .Where(c => File.Exists(Path.Combine(root!, c.RelativePath)))
            .ToList();
        Assert.SkipWhen(
            present.Count == 0,
            TestRepoLayout.AbsenceReason(
                "smoke corpus (run scripts/download-smoke-corpus.sh)",
                cases.Select(c => c.RelativePath).Distinct().ToArray()));

        var examined = 0;
        foreach (var (relativePath, pageNumber) in present)
        {
            var path = Path.Combine(root!, relativePath);

            using var document = PdfDocument.Open(path);
            var page = document.GetPage(pageNumber);
            var cropBox = page.CropBox.Normalize();
            var visible = page.Letters.Where(letter =>
            {
                var glyphBox = letter.GlyphRectangle.Normalize();
                return glyphBox.Top > cropBox.Bottom && glyphBox.Bottom < cropBox.Top;
            }).ToList();

            TextSelectionEngine.DeterminePageTextOrder(visible, out _).Should().Be(
                TextSelectionEngine.PageTextOrderStrategy.RawStream,
                $"#947 pins the conservative whole-page verdict for {relativePath} page {pageNumber}");
            examined++;
        }

        // Every fixture that IS present must have been examined. The old
        // ">= 3 because they are checked in" was false on both counts: none of
        // these are checked in, and the count it demanded could not be met by a
        // checkout that had simply not downloaded them.
        examined.Should().Be(present.Count,
            "every smoke fixture that is present must be examined — a loop that silently "
            + "examines nothing while the files exist is the defect this count guards");
    }

    [Fact]
    public void GenerateExtractionParityReport()
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable,
            "mutool not on PATH — install mupdf-tools to generate the extraction parity report");

        var root = LocateRepoRoot();
        Assert.SkipWhen(root == null, "could not locate repo root (excise.sln not found above AppContext.BaseDirectory)");

        // test-pdfs/smoke: downloaded, gitignored, curated real-world government
        // PDFs (scripts/download-smoke-corpus.sh) — the bulk of the measurement.
        //
        // test-pdfs/sample-pdfs: checked into git (see the gitignore exception
        // for this subfolder), purpose-built edge-case fixtures. Critically,
        // multilingual-noto-cjk.pdf is #645's SECOND named blind spot — the
        // Type0/CIDFontType2 "CJK runs extract as empty" case referenced in
        // RealWorldSearchTests.CjkFixture_Search_FindsLatinWord. Without this
        // directory the smoke corpus (all-ASCII government forms) cannot
        // exercise that failure mode at all, and the coverage number would
        // read clean for a reason that has nothing to do with excise being fixed.
        //
        // FindDirectory searches the local checkout first: a worktree measures its
        // own tracked sample-pdfs, not the main checkout's, which may be at another
        // commit (#1731 renamed a fixture and the baseline was graded against the old one).
        var corpusDirs = new[]
        {
            TestRepoLayout.FindDirectory("test-pdfs", "smoke"),
            TestRepoLayout.FindDirectory("test-pdfs", "sample-pdfs"),
        };

        var pdfPaths = corpusDirs
            .OfType<string>()
            .SelectMany(d => Directory.EnumerateFiles(d, "*.pdf"))
            .OrderBy(p => RepoRelative(p), StringComparer.Ordinal)
            .ToList();
        Assert.SkipWhen(pdfPaths.Count == 0,
            "no corpus PDFs found — run scripts/download-smoke-corpus.sh for test-pdfs/smoke " +
            "(test-pdfs/sample-pdfs is checked into git and should already be present)");

        var pages = new List<PageEntry>();
        foreach (var pdfPath in pdfPaths)
        {
            var relPath = RepoRelative(pdfPath);
            using var doc = PdfDocument.Open(pdfPath);
            for (int pageNumber = 1; pageNumber <= doc.PageCount; pageNumber++)
            {
                pages.Add(ScanPage(relPath, pdfPath, doc, pageNumber));
            }
        }

        long exciseTotal = pages.Sum(p => (long)p.ExciseChars);
        long mutoolTotal = pages.Sum(p => (long)p.MutoolChars);
        double aggregateCoverage = mutoolTotal == 0 ? 1.0 : (double)exciseTotal / mutoolTotal;

        var worklist = pages
            .Where(p => p.MutoolChars >= MinReferenceLength
                     && (p.CoverageRatio < WorklistThreshold || p.Similarity < WorklistThreshold))
            .OrderBy(p => Math.Min(p.CoverageRatio, p.Similarity))
            .ToList();

        // Blast-radius rollup for #513-#515: how many *distinct pages* does
        // each (Subtype, Encoding) combination touch across the worklist?
        // A font branch that shows up on 75 pages is a different priority
        // than one that shows up on 1 — this is the ordering #645 asked for,
        // one level above the per-page detail.
        var blastRadius = worklist
            .SelectMany(p => p.Fonts.Select(f => (Key: (f.Subtype, f.Encoding), p.File, p.Page)))
            .GroupBy(x => x.Key)
            .Select(g => new BlastRadiusEntry
            {
                Subtype = g.Key.Subtype,
                Encoding = g.Key.Encoding,
                PageCount = g.Select(x => (x.File, x.Page)).Distinct().Count(),
            })
            .OrderByDescending(b => b.PageCount)
            .ToList();

        _output.WriteLine($"Extraction parity: {pages.Count} pages across {pdfPaths.Count} PDFs (mutool {MutoolVersion()})");
        _output.WriteLine($"Aggregate coverage: excise extracts {aggregateCoverage:P1} of mutool's Unicode letter/digit count");
        _output.WriteLine($"Worklist ({worklist.Count} pages below {WorklistThreshold:P0}):");
        foreach (var p in worklist.Take(20))
        {
            _output.WriteLine($"  {p.File} p{p.Page}: coverage={p.CoverageRatio:F3} similarity={p.Similarity:F3} " +
                               $"fonts=[{string.Join(", ", p.Fonts.Select(f => f.Subtype))}]");
        }
        _output.WriteLine("Blast radius (worklist pages touched per font subtype/encoding):");
        foreach (var b in blastRadius)
        {
            _output.WriteLine($"  {b.Subtype} / {b.Encoding}: {b.PageCount} pages");
        }

        var reportDir = ReportDirectory(root!);
        Directory.CreateDirectory(reportDir);
        var reportPath = Path.Combine(reportDir, "latest-report.json");
        var report = new ParityReport
        {
            GeneratedUtc = DateTime.UtcNow.ToString("o"),
            MutoolVersion = MutoolVersion(),
            Corpus = "test-pdfs/smoke + test-pdfs/sample-pdfs",
            PageCount = pages.Count,
            PdfCount = pdfPaths.Count,
            AggregateCoverage = aggregateCoverage,
            Pages = pages,
            Worklist = worklist,
            BlastRadius = blastRadius,
        };
        File.WriteAllText(reportPath, JsonSerializer.Serialize(report,
            new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        _output.WriteLine($"report: {reportPath}");

        pages.Count.Should().BeGreaterThan(0, "the smoke corpus should contain at least one page");
    }

    /// <summary>
    /// #648's "parser/renderer disagreement" requirement, applied to the
    /// adversarial/malformed corpus (poppler, pdf.js, Isartor — the same
    /// files <c>CorpusConformanceTests</c> scans for crashes/hangs) rather
    /// than the curated smoke corpus above. Deliberately a coarser,
    /// unbaselined pass/fail rather than <see cref="GenerateExtractionParityReport"/>'s
    /// per-page floor ratchet: a malformed-by-design corpus is far noisier
    /// (garbled/partial content is often the CORRECT extraction of a
    /// deliberately-broken file), so per-page regression tracking would be
    /// mostly maintenance noise. What's worth gating on is the catastrophic
    /// case — excise silently extracting near-nothing from a file mutool can
    /// still read a meaningful amount of text from, which is exactly the
    /// "redact what excise can't see" failure #637/#645 are about, just
    /// discovered via hostile input instead of a real-world form.
    ///
    /// It is expected and CORRECT for one tool to fail to open a file the
    /// other doesn't — that is not a disagreement, it's two different
    /// (both potentially valid) refusals. Only files BOTH tools open
    /// contribute to this check.
    /// </summary>
    /// <summary>
    /// Known adversarial-corpus disagreements by relative PDF path, filed
    /// as #651 on first discovery. Each entry: reason. Removing a line
    /// re-enables the gate for that file. Mirrors
    /// <c>RedactionRoundTripTests.KnownRedactionFailures</c>'s exact
    /// pattern — a new gate that immediately finds real findings should
    /// report them loudly and track them, not silently loosen its own
    /// threshold to pass.
    /// </summary>
    private static readonly Dictionary<string, string> KnownAdversarialDisagreements = new()
    {
    };

    [Fact]
    public void AdversarialCorpus_ExciseDoesNotCatastrophicallyUnderExtractRelativeToMutool()
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable,
            "mutool not on PATH — install mupdf-tools to run the adversarial-corpus disagreement check");

        var root = LocateRepoRoot();
        Assert.SkipWhen(root == null, "could not locate repo root (excise.sln not found above AppContext.BaseDirectory)");

        var corpusDirs = new[]
        {
            Path.Combine(root!, "test-pdfs", "poppler"),
            Path.Combine(root!, "test-pdfs", "pdfjs"),
            Path.Combine(root!, "test-pdfs", "isartor"),
        };
        var pdfPaths = corpusDirs
            .Where(Directory.Exists)
            .SelectMany(d => Directory.EnumerateFiles(d, "*.pdf", SearchOption.AllDirectories))
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();
        Assert.SkipWhen(pdfPaths.Count == 0,
            "no adversarial corpus found — run scripts/download-poppler-corpus.sh / download-pdfjs-corpus.sh / download-test-pdfs.sh");

        int bothOpened = 0, eitherRefused = 0;
        var newDisagreements = new List<string>();
        var knownDisagreements = new List<string>();

        foreach (var pdfPath in pdfPaths)
        {
            string? exciseText = null;
            try
            {
                using var doc = CorpusPasswords.Open(pdfPath);
                if (doc.PageCount >= 1) exciseText = doc.GetPage(1).Text;
            }
            catch { /* excise refusing a malformed file is an acceptable outcome — not a disagreement. */ }

            var mutoolText = MutoolTextExtractor.ExtractPage(pdfPath, 1, CorpusPasswords.For(pdfPath));

            if (exciseText == null || mutoolText == null)
            {
                eitherRefused++;
                continue;
            }
            bothOpened++;

            int mutoolChars = CountLetterOrDigit(mutoolText);
            if (mutoolChars < MinReferenceLength) continue; // not enough reference text to be meaningful signal.

            int exciseChars = CountLetterOrDigit(exciseText);
            double coverage = (double)exciseChars / mutoolChars;

            // Deliberately coarse (0.5, vs the smoke corpus's 0.95 worklist
            // threshold): this corpus is adversarial by construction, and
            // the goal here is catching a real blind spot, not chasing
            // noise from files designed to confuse extraction generally.
            if (coverage >= 0.5) continue;

            var relPath = Path.GetRelativePath(root!, pdfPath).Replace('\\', '/');
            var finding = $"{relPath}: excise={exciseChars} mutool={mutoolChars} chars (coverage={coverage:P0})";
            // #1953: this exact symbolic-font fixture has no semantic Unicode
            // mapping. Two independent extractors disagree on fallback codes.
            // Preserve the observed product result; do not lower the global floor
            // or exempt a changed fixture, lost product text, or missing oracle.
            if (relPath == "test-pdfs/pdfjs/font_ascent_descent.pdf")
            {
                var poppler = PdftotextTextExtractor.ExtractPage(pdfPath, 1);
                if (DeferredOracleDisagreements.IsUnresolvedMapping(
                    DeferredOracleDisagreements.Hash(pdfPath), exciseChars, mutoolChars,
                    poppler == null ? null : CountLetterOrDigit(poppler)))
                {
                    knownDisagreements.Add($"{finding} — DEFERRED #1953: pinned custom-font mapping disagreement; Poppler=1. Unicode truth unresolved.");
                    continue;
                }
            }
            if (KnownAdversarialDisagreements.TryGetValue(relPath, out var reason))
                knownDisagreements.Add($"{finding} — ⚑ KNOWN, not gating: {reason}");
            else
                newDisagreements.Add(finding);
        }

        _output.WriteLine($"Adversarial corpus: {pdfPaths.Count} files, {bothOpened} opened by both tools, {eitherRefused} refused by at least one (expected/fine).");
        _output.WriteLine($"Known findings, not gating ({knownDisagreements.Count}), see #651:");
        foreach (var d in knownDisagreements) _output.WriteLine($"  {d}");
        _output.WriteLine($"NEW catastrophic under-extraction findings ({newDisagreements.Count}):");
        foreach (var d in newDisagreements) _output.WriteLine($"  {d}");

        newDisagreements.Should().BeEmpty(
            "excise extracting <50% of what mutool reads from a file both tools opened is a redaction-relevant " +
            "blind spot, not an expected adversarial-corpus refusal — see the NEW findings above. If this is a " +
            "genuinely new file/regression, investigate before adding it to KnownAdversarialDisagreements — that " +
            "allowlist is for tracked, not-yet-fixed findings (#651), not a way to silence the gate.");
    }

    /// <summary>
    /// Mirrors <see cref="TextExtractionDifferentialTests.MinReferenceTextLength"/>
    /// — pages with almost no reference text produce noisy ratios (a single
    /// stray character can swing coverage from 0% to 300%) and aren't useful
    /// signal for the worklist.
    /// </summary>
    private const int MinReferenceLength = 32;

    internal static PageEntry ScanPage(string relPath, string pdfPath, PdfDocument doc, int pageNumber)
    {
        var entry = new PageEntry { File = relPath, Page = pageNumber };

        string exciseText;
        try
        {
            exciseText = doc.GetPage(pageNumber).Text ?? "";
        }
        catch (Exception ex)
        {
            entry.Error = $"{ex.GetType().Name}: {Truncate(ex.Message, 200)}";
            exciseText = "";
        }

        var mutoolText = MutoolTextExtractor.ExtractPage(pdfPath, pageNumber) ?? "";

        entry.ExciseChars = CountLetterOrDigit(exciseText);
        entry.MutoolChars = CountLetterOrDigit(mutoolText);
        entry.CoverageRatio = TextSimilarity.CoverageRatio(exciseText, mutoolText);
        entry.Similarity = TextSimilarity.BigramJaccard(exciseText, mutoolText);

        try
        {
            entry.Fonts = doc.GetPage(pageNumber).GetFonts()
                .Select(f => new FontInfo
                {
                    Name = f.Name,
                    Subtype = f.Font.GetDirectNameOrNull("Subtype") ?? "?",
                    BaseFont = f.Font.GetDirectNameOrNull("BaseFont") ?? "?",
                    Encoding = DescribeEncoding(f.Font),
                })
                .DistinctBy(f => (f.Subtype, f.BaseFont, f.Encoding))
                .ToList();
        }
        catch
        {
            entry.Fonts = new List<FontInfo>();
        }

        return entry;
    }

    private static string DescribeEncoding(Excise.Objects.Primitives.PdfDictionary font)
    {
        var encObj = font.GetOptional("Encoding");
        return encObj switch
        {
            Excise.Objects.Primitives.PdfName n => n.Value,
            Excise.Objects.Primitives.PdfDictionary => "(dictionary)",
            null => "(none)",
            _ => encObj.GetType().Name,
        };
    }

    /// <summary>
    /// Unicode-aware letter/digit count on the RAW extraction — the coverage
    /// basis. Whitespace/punctuation is excluded (both extractors reflow
    /// those differently and it's not signal), but every script counts, not
    /// just ASCII. See the class doc comment for why this matters.
    /// </summary>
    private static int CountLetterOrDigit(string s) => s.Count(char.IsLetterOrDigit);

    private static string Truncate(string s, int n) => s.Length <= n ? s : s.Substring(0, n) + "…";

    /// <summary>
    /// The baseline's floors are only meaningful against a specific mutool
    /// build — record which one produced them so a maintainer on a different
    /// version can tell "regression" from "the oracle changed."
    /// </summary>
    internal static string MutoolVersion()
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("mutool", "-v")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = System.Diagnostics.Process.Start(psi);
            if (p == null) return "unknown";
            // Drain both pipes concurrently: reading stdout to end while
            // nothing drains stderr deadlocks once the child fills that buffer.
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(5000))
            {
                try { p.Kill(entireProcessTree: true); } catch { /* already gone */ }
            }
            var stdout = outTask.GetAwaiter().GetResult();
            var stderr = errTask.GetAwaiter().GetResult();
            var text = string.IsNullOrWhiteSpace(stdout) ? stderr : stdout;
            return text.Trim();
        }
        catch
        {
            return "unknown";
        }
    }

    // #1706 — TestRepoLayout, not a hand-rolled walk to .git/excise.sln. The
    // old walk stopped at a worktree's .git FILE, short of the MAIN checkout
    // where the gitignored corpora below actually live.
    private static string? LocateRepoRoot() => TestRepoLayout.MainCheckoutRoot;

    /// <summary>"test-pdfs/&lt;dir&gt;/&lt;file&gt;" for a corpus PDF, whichever checkout it was found in.</summary>
    private static string RepoRelative(string pdfPath) =>
        Path.GetRelativePath(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(pdfPath)!, "..", "..")), pdfPath)
            .Replace('\\', '/');

    /// <summary>
    /// Where the parity reports go. scripts/check-extraction-parity.sh passes the directory it grades in
    /// EXCISE_PARITY_REPORT_DIR, so a run from a git worktree writes (and grades) its own checkout rather
    /// than the main checkout's logs/ (#2221). Unset (a bare test run), the main checkout's logs/.
    /// </summary>
    internal static string ReportDirectory(string root) =>
        Environment.GetEnvironmentVariable("EXCISE_PARITY_REPORT_DIR") is { Length: > 0 } dir
            ? dir
            : Path.Combine(root, "logs", "extraction-parity");

    public sealed class ParityReport
    {
        public string? GeneratedUtc { get; set; }
        public string MutoolVersion { get; set; } = "";
        public string Corpus { get; set; } = "";
        public int PageCount { get; set; }
        public int PdfCount { get; set; }
        public double AggregateCoverage { get; set; }
        public List<PageEntry> Pages { get; set; } = new();
        public List<PageEntry> Worklist { get; set; } = new();
        public List<BlastRadiusEntry> BlastRadius { get; set; } = new();
    }

    public sealed class BlastRadiusEntry
    {
        public string Subtype { get; set; } = "";
        public string Encoding { get; set; } = "";
        public int PageCount { get; set; }
    }

    public sealed class PageEntry
    {
        public string File { get; set; } = "";
        public int Page { get; set; }
        public int ExciseChars { get; set; }
        public int MutoolChars { get; set; }
        public double CoverageRatio { get; set; }
        public double Similarity { get; set; }
        public string? Error { get; set; }
        public List<FontInfo> Fonts { get; set; } = new();
    }

    public sealed class FontInfo
    {
        public string Name { get; set; } = "";
        public string Subtype { get; set; } = "";
        public string BaseFont { get; set; } = "";
        public string Encoding { get; set; } = "";
    }
}
