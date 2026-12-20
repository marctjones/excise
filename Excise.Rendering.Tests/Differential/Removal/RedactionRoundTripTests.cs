using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Redaction;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Excise.TestSupport;
using Xunit;
namespace Excise.Rendering.Tests.Differential.Removal;

/// <summary>
/// Layer 6 — for every PDF in the corpus, run the redaction round-trip:
///
///   1. Extract text via excise (page.Text).
///   2. Pick a "good enough" word from the extracted text — long enough
///      to be unique-ish, short enough to actually match content-stream
///      glyph runs, ASCII so encoding mismatches don't get conflated.
///   3. Call <c>doc.RedactText(word).VerifiedRemovals</c>.
///   4. Save → reopen.
///   5. Re-extract text.
///   6. Assert the word is no longer present in the extracted text.
///
/// This is the security-critical test: the excise value proposition is
/// TRUE redaction (text removed from PDF structure, not just visually
/// covered). A regression here is a security regression.
///
/// What this catches:
///   • Glyph-removal bugs (we matched the word but didn't actually
///     excise it from the content stream)
///   • Save-write bugs that re-emit redacted content somewhere
///   • ToUnicode-based extraction leaks (text gone from page content
///     but still recoverable via the font's CMap — known issue #95)
///   • Substring boundary bugs (we matched part of "Betterment"
///     instead of the whole word)
///   • Multi-page leaks where redaction was applied page 1 only but
///     the same word appears on page 2 with a different font
///
/// What this does NOT catch:
///   • Visual leaks where the text is removed from content but baked
///     into a raster image XObject. That's <c>excise audit --deep</c>.
///   • Annotation /Contents leaks. That's a known #-tracked issue.
///   • Metadata leaks. ScrubMetadata covers those.
///
/// Same gating model: smoke gates the build, pdf.js is best-effort.
/// </summary>
[Trait("Kind", "Oracle")]
public sealed class RedactionRoundTripTests
{
    private readonly ITestOutputHelper _output;

    public RedactionRoundTripTests(ITestOutputHelper output)
    {
        _output = output;
    }

    /// <summary>
    /// Every corpus listed here gates the build. pdf.js is excluded —
    /// see scripts/run-exploratory-corpus.sh for on-demand runs.
    /// </summary>
    private static readonly string[] GatingCorpusDirectories =
    {
        "test-pdfs/smoke",
    };

    /// <summary>
    /// Known redaction round-trip failures by relative PDF path.
    /// Each entry: reason. Removing a line re-enables the gate.
    /// </summary>
    private static readonly Dictionary<string, string> KnownRedactionFailures = new();

    public static IEnumerable<object[]> CorpusPdfs() => Discover();

    internal static IEnumerable<object[]> Discover()
    {
        var root = LocateRepoRoot();
        if (root == null)
        {
            yield return new object[] { SentinelNoCorpus };
            yield break;
        }

        var foundAny = false;
        foreach (var sub in GatingCorpusDirectories)
        {
            var dir = Path.Combine(root, sub);
            if (!Directory.Exists(dir)) continue;
            foreach (var pdf in Directory.EnumerateFiles(dir, "*.pdf").OrderBy(p => p))
            {
                foundAny = true;
                yield return new object[] { Path.GetRelativePath(root, pdf) };
            }
        }

        if (!foundAny)
        {
            yield return new object[] { SentinelNoCorpus };
        }
    }

    /// <summary>
    /// #1786 — this used to be TWO theories: one asking excise whether excise
    /// removed the text (<c>reopened.GetPage(p).Text</c>, a self-oracle), and a
    /// sibling asking mutool. Merging them is the fix, not a cleanup: the
    /// self-oracle assertion lived on a LOCAL variable (<c>remaining</c> →
    /// <c>stillContainsTarget</c>), which is exactly the shape
    /// <c>RedactionOracleTests</c>'s method-level gate could not see —
    /// same failure class as #636 and #608, one level down in the tooling that
    /// is supposed to catch it (see #1786's repro).
    ///
    /// <para>The redact/save/reopen happens ONCE. excise's own re-extraction is
    /// kept only as a sanity check that excise can read its own output — never
    /// as the leak assertion. The leak assertion is mutool's, an independent
    /// reader that sees carriers our extractor does not (the structure tree,
    /// the ToUnicode CMap, the raw strings) — exactly how #636 and #608 passed
    /// a full green suite while the secret sat in the file.</para>
    /// </summary>
    [Theory]
    [MemberData(nameof(CorpusPdfs))]
    public void RedactedWordIsGoneAfterSaveAndReopen(string relativePath)
    {
        Assert.SkipWhen(relativePath == SentinelNoCorpus,
            "No smoke corpus found at test-pdfs/smoke/. Run scripts/download-smoke-corpus.sh to populate it.");
        // #1786: this test now skips without mutool, where the deleted
        // self-oracle theory did not. Acceptable — rendering-oracles carries
        // tool:mutool with policy=fail (tests/gates.tsv), so a mutool-less box
        // already fails the row outright; there is no configuration where this
        // silently covers less than before.
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable,
            "mutool not installed — independent verification unavailable (NOT a pass)");

        var root = LocateRepoRoot()!;
        var pdfPath = Path.Combine(root, relativePath);
        var pdfBytes = File.ReadAllBytes(pdfPath);

        // ── Phase 1: pick a target word from the original ────────────
        string? target;
        try
        {
            using var doc = PdfDocument.Open(pdfBytes);
            target = PickRedactionTarget(doc);
        }
        catch (Exception ex)
        {
            // #1903: excise failing to open a smoke-corpus document is excise's
            // own result, so it fails rather than skipping (all ten open today).
            throw new Xunit.Sdk.XunitException(
                $"excise could not open {relativePath}: {ex.GetType().Name}: {ex.Message}");
        }

        // #1903: the target comes from excise's OWN extraction, so "no target"
        // may be the regression, not the input. Ask mutool, an independent
        // reader: skip only when page 1 offers it no suitable word either. If
        // excise's extraction went blind, every row used to skip here and the
        // phase-4 leak assertion never ran.
        if (target == null)
        {
            var oracleText = MutoolTextExtractor.ExtractPage(pdfPath, 1);
            Assert.SkipWhen(oracleText == null,
                $"{relativePath}: excise found no target word and mutool could not read page 1 " +
                "(the oracle failed; no verdict either way)");
            var oracleTarget = PickRedactionTarget(oracleText);
            oracleTarget.Should().BeNull(
                $"{relativePath}: mutool reads the word '{oracleTarget}' on page 1, but excise's extracted " +
                "text yields no target word at all — an extraction regression would otherwise skip this " +
                "row and the leak assertion with it (#1903)");
            Assert.Skip(
                $"{relativePath}: page 1 has no 6+ letter ASCII word for mutool or excise " +
                "(input has no suitable text)");
        }

        // ── Phase 2: redact + save, ONCE ──────────────────────────────
        byte[] redactedBytes;
        int matchCount;
        try
        {
            using var doc = PdfDocument.Open(pdfBytes);
            matchCount = doc.RedactText(target!, RedactionOptions.Default).VerifiedRemovals;
            redactedBytes = doc.SaveToBytes();
        }
        catch (Exception ex)
        {
            // RedactText / Save throwing is a real bug. Don't skip;
            // surface so it gets fixed.
            throw new Xunit.Sdk.XunitException(
                $"{relativePath}: RedactText('{target}') threw {ex.GetType().Name}: {ex.Message}");
        }

        matchCount.Should().BeGreaterThan(0,
            $"{relativePath}: target word '{target}' was present in excise's extracted text " +
            "but RedactText matched nothing — extraction and matching are using different glyph paths.");

        // ── Phase 3: excise can reopen its own output — a sanity check, NOT
        // the leak assertion. Whether the term is still readable is answered
        // by mutool in phase 4, INDEPENDENTLY of what this reopen sees.
        try
        {
            using var reopened = PdfDocument.Open(redactedBytes);
            _ = string.Concat(
                Enumerable.Range(1, reopened.PageCount)
                          .Select(p => reopened.GetPage(p).Text));
        }
        catch (Exception ex)
        {
            throw new Xunit.Sdk.XunitException(
                $"{relativePath}: excise couldn't reopen its own redacted output: " +
                $"{ex.GetType().Name}: {ex.Message}");
        }

        // ── Phase 4: THE LEAK ASSERTION — mutool, INDEPENDENT of excise's own
        // extractor. mutool reads carriers our extractor does not (the
        // structure tree, the ToUnicode CMap, the raw strings), which is
        // exactly how #636 and #608 passed a full green suite while the
        // secret sat in the file.
        var temp = Path.Combine(Path.GetTempPath(), $"excise-corpus-{Guid.NewGuid():N}.pdf");
        try
        {
            File.WriteAllBytes(temp, redactedBytes);

            var recovered = new List<int>();
            using (var reopened = PdfDocument.Open(redactedBytes))
            {
                for (int p = 1; p <= reopened.PageCount; p++)
                {
                    var text = MutoolTextExtractor.ExtractPage(temp, p);
                    if (text == null) continue;   // mutool declined this page; not a pass, just no signal
                    if (text.IndexOf(target!, StringComparison.OrdinalIgnoreCase) >= 0)
                        recovered.Add(p);
                }
            }

            _output.WriteLine($"  {relativePath}");
            _output.WriteLine($"  redacted '{target}' ({matchCount} match(es)); " +
                              $"mutool-recoverable on page(s): [{string.Join(",", recovered)}]");

            if (recovered.Count > 0 && KnownRedactionFailures.TryGetValue(relativePath, out var reason))
            {
                _output.WriteLine($"  ⚑ KNOWN FAILURE — not gating: {reason}");
                Assert.SkipWhen(true,
                    $"Known redaction failure for {relativePath}: {reason}");
            }

            // INDEPENDENT: mutool, not excise's own extractor.
            recovered.Should().BeEmpty(
                $"SECURITY: excise reports '{target}' redacted from {relativePath}, but mutool — " +
                "INDEPENDENT of excise's own content-stream extractor — still recovers it from " +
                $"page(s) [{string.Join(",", recovered)}] of the saved output. Target word '{target}' " +
                $"was removed from the source ({matchCount} matches) but is still extractable.");
        }
        finally
        {
            try { File.Delete(temp); } catch { /* best effort */ }
        }
    }

    /// <summary>
    /// Pick a word from the document's extracted text that is:
    ///   • Long enough to be unlikely to be a substring of an
    ///     unintended target (≥ 6 chars)
    ///   • Pure ASCII letters, so encoding mismatch can't conflate
    ///     "matched but no glyph deleted"
    ///   • Present multiple times preferred (so we exercise the
    ///     multi-match path)
    ///   • Not "the", "and", "this" — too short, too common, too
    ///     likely to be embedded inside other words
    /// Returns null when nothing suitable is in the text.
    /// </summary>
    private static string? PickRedactionTarget(PdfDocument doc) =>
        PickRedactionTarget(doc.GetPage(1).Text);

    private static string? PickRedactionTarget(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var token in text.Split(new[] { ' ', '\t', '\n', '\r', '.', ',', '(', ')', '[', ']', ':', ';', '"', '\'' },
                                         StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.Length < 6) continue;
            // ASCII letters only — any non-letter rejects the whole token.
            bool ok = true;
            foreach (var ch in token)
            {
                if (!((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z')))
                {
                    ok = false; break;
                }
            }
            if (!ok) continue;
            counts.TryGetValue(token, out var c);
            counts[token] = c + 1;
        }

        // Prefer words that appear more than once and are 7-12 chars
        // (long enough to be specific, short enough that the
        // glyph-matching engine will see them as a single content-stream
        // run rather than spanning many TJ groups).
        var sweetspot = counts
            .Where(kv => kv.Key.Length >= 7 && kv.Key.Length <= 12 && kv.Value >= 2)
            .OrderByDescending(kv => kv.Value)
            .ThenBy(kv => kv.Key.Length)
            .FirstOrDefault();
        if (sweetspot.Key != null) return sweetspot.Key;

        // Fallback: any 6+ char word.
        var fallback = counts.OrderByDescending(kv => kv.Value).FirstOrDefault();
        return fallback.Key;
    }

    // #1706 — TestRepoLayout, not a hand-rolled walk to .git/excise.sln. The
    // old walk stopped at a worktree's .git FILE, short of the MAIN checkout
    // where the gitignored corpora below actually live.
    private static string? LocateRepoRoot() => TestRepoLayout.MainCheckoutRoot;

    private const string SentinelNoCorpus = "<no-corpus-downloaded>";
}
