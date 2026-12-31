using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Redaction;
using Excise.TestSupport;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Xunit;

namespace Excise.Rendering.Tests.Differential;

/// <summary>
/// REDACTION MUST REMOVE THE TERM AND ESSENTIALLY NOTHING ELSE — measured
/// corpus-wide, with terms chosen by the corpus rather than by hand (#919).
///
/// The failure this exists for is over-removal: redacting one word takes out
/// the rest of the line, or the whole text operator. It is invisible to every
/// other redaction assertion in this repo, because they all ask "is the term
/// gone?" and none asks "is everything else still there?" — the same
/// one-directional blindness CLAUDE.md records for the corpus gate, where
/// over-draw is computed and never gated (#904, #907).
///
/// That asymmetry let a batching change destroy ~2,200 characters on a
/// six-page form while 4,056 Core tests, 1,326 App tests, 132 CLI tests, t0 and
/// 55 oracle-backed rendering redaction tests all passed.
///
/// THE GENERALISATION. Hand-written cases only catch the instance you already
/// found. The property is computable, so this measures it instead:
///
///     collateral = (alphanumerics removed) - (alphanumerics the term accounts for)
///
/// over every fixture, for terms SAMPLED FROM EACH DOCUMENT (most frequent,
/// mid-frequency, rare) rather than chosen by a human who already knows where
/// the bug is. Results ratchet against a checked-in baseline, exactly like
/// extraction-parity and copy-whitespace-parity.
///
/// ⚠️ The baseline records CURRENT behaviour, not good behaviour. A green run
/// means "no worse than measured", never "the collateral is acceptable".
///
/// This warning used to explain the large numbers by saying "RedactText also
/// drops whole text-showing operators and whole lines that still contain it".
/// #1090 DELETED those paths after measuring them at 0 firings in 235 rows, so
/// that is no longer the explanation for anything — and the five worst rows in
/// the baseline went to exactly 0 once #1038 fixed the real cause (a
/// geometry-only form-field scrub deleting whole field values).
///
/// <para>#1094: this harness also refereeing the reported COUNT against
/// mutool's before/after delta. Every other count assertion in the suite is a
/// .Should().Be(1) on a fixture where matching succeeds — which is exactly
/// where #1043 (reporting attempts as removals) is invisible.</para>
///
/// The oracle is mutool, never excise: page.Text is what a broken redaction
/// would also corrupt, so it cannot referee its own output.
/// </summary>
[Trait("Kind", "Oracle")]
public class RedactionCollateralHarness
{
    private readonly ITestOutputHelper _output;

    public RedactionCollateralHarness(ITestOutputHelper output) => _output = output;

    private const string BaselinePath = "tests/redaction-collateral/baseline.json";

    /// <summary>
    /// The collateral a row with NO baseline entry may destroy (#1530). It is
    /// the same headroom a baselined ZERO gets, which is what 220 of the 235
    /// baselined keys are (p95 = 4, largest = 141, measured 2026-09-19).
    /// </summary>
    private const int UnbaselinedCollateralCeiling = 50;

    /// <summary>
    /// Whether <paramref name="collateral"/> breaks the ratchet for
    /// <paramref name="key"/> (#1530).
    /// </summary>
    /// <remarks>
    /// Extracted so the ABSENT-key rule can be tested. Measured 2026-09-19: on
    /// a fully provisioned machine every one of the 101 rows this harness runs
    /// is in the baseline, so the absent branch is never reached by the corpus
    /// — it guards a fixture or term that does not exist yet. A guard nothing
    /// exercises is indistinguishable from a guard that does not work, which is
    /// what #1530 is about, so RedactionCollateralCeilingTests exercises it
    /// directly instead of waiting for the corpus to grow.
    /// </remarks>
    internal static bool CollateralExceedsCeiling(
        IReadOnlyDictionary<string, int> baseline,
        string key,
        int collateral,
        out string message)
    {
        var known = baseline.TryGetValue(key, out var recorded);
        var allowed = known ? recorded : 0;

        // Headroom absorbs extractor jitter; anything larger is a real increase
        // in destroyed text.
        var ceiling = allowed + Math.Max(UnbaselinedCollateralCeiling, allowed / 10);
        if (collateral <= ceiling)
        {
            message = string.Empty;
            return false;
        }

        var provenance = known
            ? $"baseline {allowed}"
            : "no baseline entry, so the ceiling is the zero-collateral default";
        message =
            $"collateral {collateral} exceeds {provenance} (ceiling {ceiling}) — " +
            "redaction destroyed MORE untargeted text than before";
        return true;
    }

    /// <summary>
    /// #1101 — fixtures where excise's own match count disagrees with mutool's
    /// before/after delta. Recorded, not skipped: the collateral half of the
    /// gate still runs on them; only the count half is excused.
    ///
    /// <para>Checked BOTH ways. A listed fixture whose counts start agreeing
    /// fails this gate until its entry is deleted, so a fix cannot leave a
    /// stale exemption behind.</para>
    ///
    /// <para>NOT caused by the standard-14 metrics work (#1100). Measured at
    /// 046799e1, before it: issue1350.pdf reports 36 removals of a term mutool
    /// counts 9 times, identically either way.</para>
    /// </summary>
    private static readonly HashSet<string> CountDisagreesWithOracle = new(StringComparer.Ordinal)
    {
        // #1101 tiling multiplier FIXED (RedactText tallies only matches
        // visible in each page's window). issue14297.pdf was pure tiling
        // (15 = 5×3) and now agrees — its entry was deleted. issue1350.pdf's
        // count is now FIXED too and its entry deleted: the residual +3 was an
        // OVERPRINT, not the Form-XObject hypothesis — page 1's stream draws
        // "…your ID" twice at the identical `252.0 76.976 Td`, faux-bold, and
        // both copies fell inside the page window. Coincident-bbox matches are
        // now counted once (removal still processes every draw), so excise
        // reports 9 = mutool 9. Confirmed at the content-stream level, not
        // hypothesised (#1038's lesson).
        "issue14821.pdf",     // 'text': excise 97, mutool 96 — off-by-one, distinct mechanism
        // #2164: the 60x9 pt CropBox shows almost nothing, so the count (visible matches only, #1101)
        // is 0 while pdftotext, which does not clip, sees 14 'that', 2 'bytecode', 2 'will' before and 0
        // after. The text outside the window IS removed; only the reported number is the visible count.
        "issue16316.pdf",
        "ZapfDingbats.pdf",   // 'document': excise 4, mutool 3 — #1099
        // #2039: a multiline field (Tekstveld7, 401 chars) holds 'consectetur' three times in
        // its /V but its appearance paints one of them. mutool counts the paint (4 on the page);
        // excise now also counts the occurrences the field HOLDS but does not show (6). The
        // redacted file is clean either way: before and after #2039 the saved bytes, every
        // field /V and mutool's page text contain no 'consectetur' (checked with qpdf and
        // mutool on the outputs of both builds). The reported count is the larger, true one.
        "annotation-text-widget.pdf", // 'consectetur': excise 6, mutool 4 (hidden overflow in /V)
    };

    /// <summary>
    /// Baseline value meaning "redaction threw on this document/term". Negative
    /// so it can never be confused with a collateral count, which is clamped at
    /// zero (#1046).
    /// </summary>
    private const int ThrewSentinel = -1;

    /// <summary>
    /// Baseline entry <c>{fixture}|(open)</c> = <see cref="CannotOpenSentinel"/>
    /// means "excise cannot open this document" (#1787). Ratcheted both ways like
    /// <see cref="ThrewSentinel"/>: a newly unopenable document is a parser
    /// regression, not a skip, and a listed one that opens again fails until its
    /// entry is deleted. The parentheses keep it apart from every sampled term,
    /// which is letters only.
    /// </summary>
    private const string CannotOpenTerm = "(open)";
    private const int CannotOpenSentinel = -2;

    /// <summary>
    /// Baseline entry <c>{fixture}|(no-text)</c> = <see cref="NoTextSentinel"/> means "this document has
    /// no text a collateral test can sample": both mutool and pdftotext read under the 200-character
    /// gate, and a structural check (qpdf, pdfimages) found either only page images or nothing drawn at
    /// all. Such a fixture gets no theory row, so the run does not report it as a skip. Ratcheted both
    /// ways like <see cref="CannotOpenSentinel"/>: <see cref="ANoTextFixture_StillHasNoTextToSample"/>
    /// fails a listed fixture that starts reading enough text, until its entry is deleted.
    ///
    /// <para>Only these two classes are listed. A document with a little text, text operators that
    /// extraction cannot read, form-field or annotation text, or XFA data stays a visible skip: the
    /// text oracles cannot see those carriers, so skipping them is a coverage gap, not a fixture that
    /// does not fit the test.</para>
    /// </summary>
    private const string NoTextTerm = "(no-text)";
    private const int NoTextSentinel = -3;

    /// <summary>
    /// <c>REDACTION_COLLATERAL_UPDATE=1</c> rewrites the baseline and reports
    /// every row SKIPPED, never passed (#1787): a run in this mode has no verdict,
    /// and the per-class pass floor in check-redaction-suite-floor.sh turns a
    /// tier run made in it red.
    /// </summary>
    private static bool UpdateMode =>
        Environment.GetEnvironmentVariable("REDACTION_COLLATERAL_UPDATE") == "1";

    public static TheoryData<string> Fixtures()
    {
        var data = new TheoryData<string>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var noText = NoTextFixtureNames();
        foreach (var f in EnumerateFixtures())
        {
            var name = Path.GetFileName(f);
            // A pinned regression fixture is measured however little it holds (#1889).
            if (noText.Contains(name) && PinnedRegressionPath(name) == null) { names.Add(name); continue; }
            if (names.Add(name)) data.Add(name);
        }
        if (data.Count == 0) data.Add("(no corpus)");
        // #1889: pinned regression fixtures always get a row; an absent one
        // skips with a checkable reason instead of vanishing from the theory.
        foreach (var rel in RegressionFixtures)
            if (names.Add(Path.GetFileName(rel))) data.Add(Path.GetFileName(rel));
        return data;
    }

    private static HashSet<string> NoTextFixtureNames() =>
        LoadBaseline()
            .Where(kv => kv.Value == NoTextSentinel && kv.Key.EndsWith("|" + NoTextTerm, StringComparison.Ordinal))
            .Select(kv => kv.Key[..^(NoTextTerm.Length + 1)])
            .ToHashSet(StringComparer.Ordinal);

    public static TheoryData<string> NoTextFixtures()
    {
        var data = new TheoryData<string>();
        foreach (var name in NoTextFixtureNames().OrderBy(n => n, StringComparer.Ordinal)) data.Add(name);
        if (data.Count == 0) data.Add("(none listed)");
        return data;
    }

    /// <summary>
    /// The other half of the <c>(no-text)</c> ratchet: a fixture excluded from
    /// <see cref="RedactingASampledTerm_RemovesTheTermAndLittleElse"/> because it has nothing to
    /// sample must still have nothing to sample. Uses the same gate as that test (mutool, then
    /// pdftotext when mutool reads little), so a fixture that gains text, or whose oracle starts
    /// reading it, goes back to being measured instead of being excluded by a stale entry.
    /// </summary>
    [Theory]
    [MemberData(nameof(NoTextFixtures))]
    public void ANoTextFixture_StillHasNoTextToSample(string fixtureName)
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        Excise.TestSupport.OracleTools.Require(PdftotextTextExtractor.IsAvailable, "pdftotext not installed");
        Assert.SkipWhen(fixtureName == "(none listed)", "no fixture is listed as having no text");

        var path = EnumerateFixtures().FirstOrDefault(f => Path.GetFileName(f) == fixtureName);
        Assert.SkipWhen(path == null, "fixture not found (its corpus is not present)");

        // excise failing to open it is not "no text": it opened when the entry was written.
        var mutool = ExtractAll(path!) ?? string.Empty;
        var poppler = ExtractAll(path!, poppler: true) ?? string.Empty;
        var read = Math.Max(mutool.Length, poppler.Length);
        read.Should().BeLessThan(200,
            $"{fixtureName} is listed as having no text to sample, but mutool reads {mutool.Length} and " +
            $"pdftotext {poppler.Length} characters. It can be measured now: delete " +
            $"'{fixtureName}|{NoTextTerm}' from {BaselinePath} and it gets a collateral row again.");
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void RedactingASampledTerm_RemovesTheTermAndLittleElse(string fixtureName)
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        Assert.SkipWhen(fixtureName == "(no corpus)", "smoke/federal corpus not present");

        // #1889: a pinned regression fixture always has a row (Fixtures), so its
        // absence is a visible skip with a checkable reason, not a dropped row.
        var pinnedRel = PinnedRegressionPath(fixtureName);
        var path = EnumerateFixtures().FirstOrDefault(f => Path.GetFileName(f) == fixtureName);
        if (path == null && pinnedRel != null)
            Assert.Skip(TestRepoLayout.AbsenceReason($"pinned regression fixture {fixtureName}", pinnedRel));
        Assert.SkipWhen(path == null, "fixture not found");

        // #1046: the sampled corpora are renderer REGRESSION suites — a good
        // fraction of them are malformed on purpose. A document excise cannot
        // open has no redaction behaviour to measure, so a BASELINED one is
        // skipped; "excise cannot open this at all" is a parser question, not a
        // collateral one. An unbaselined one fails (#1787): skipping it too let
        // a newly broken parser path read as one more silent skip.
        var baseline = LoadBaseline();
        var openKey = $"{fixtureName}|{CannotOpenTerm}";
        var wasUnopenable = baseline.TryGetValue(openKey, out var openValue) && openValue == CannotOpenSentinel;
        string? before;
        try
        {
            before = ExtractAll(path!);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (UpdateMode)
                WriteBaseline(fixtureName, new SortedDictionary<string, int> { [CannotOpenTerm] = CannotOpenSentinel });
            else if (!wasUnopenable)
                Assert.Fail(
                    $"excise cannot open {fixtureName} ({ex.GetType().Name}: {ex.Message}) and it is not " +
                    "baselined as unopenable. A document that stops opening is a parser regression (#1787).");
            Assert.Skip($"excise cannot open {fixtureName}: {ex.GetType().Name} (baselined)");
            return;
        }

        if (wasUnopenable)
        {
            if (!UpdateMode)
                Assert.Fail($"{fixtureName} is baselined as unopenable but now opens. Delete '{openKey}' from {BaselinePath}.");
            WriteBaseline(fixtureName, new SortedDictionary<string, int>());
        }

        // #1886: mutool failing on the ORIGINAL is the oracle's problem, and used
        // to be reported as "too little text": of the 874 such skips measured
        // 2026-09-27, 39 were mutool exiting non-zero or timing out.
        Assert.SkipWhen(before == null, $"mutool could not extract text from {fixtureName} (the oracle failed, not excise)");
        // #2164: mutool drops text outside the CropBox and text clipped by a widget, so a document whose
        // VISIBLE page is small reads as "too little text" though the file holds plenty (issue16316.pdf:
        // 15 alphanumerics from mutool, 4,093 from pdftotext, because its CropBox is 60x9 points). Text
        // the page does not show is still text redaction must remove. When mutool reads under the gate,
        // pdftotext (Poppler, which does not clip) decides, and the WHOLE fixture is then measured with
        // it, before and after, so both sides come from the same tool.
        var oracleName = "mutool";
        var usePoppler = false;
        if (pinnedRel == null && before!.Length < 200)
        {
            Excise.TestSupport.OracleTools.Require(PdftotextTextExtractor.IsAvailable, "pdftotext not installed");
            var poppler = ExtractAll(path!, poppler: true);
            if (poppler != null && poppler.Length >= 200)
            {
                before = poppler;
                oracleName = "pdftotext";
                usePoppler = true;
            }
        }
        // #1889: the length gate is for SAMPLED documents. A pinned regression
        // fixture is pinned for what it holds, however little, so it is measured.
        if (pinnedRel == null)
            Assert.SkipWhen(before!.Length < 200, "fixture has too little text to sample terms from");

        var failures = new List<string>();
        var countMismatches = 0;
        var measured = new SortedDictionary<string, int>();

        var terms = ProbeTerms(fixtureName, before!);
        if (pinnedRel != null)
        {
            // A pin that measures nothing is the defect #1889 reports. Its own
            // term must be in mutool's text of the ORIGINAL (the oracle, not
            // excise), and it must yield at least one term to redact.
            if (RegressionProbes.TryGetValue(fixtureName, out var pinnedTerms))
                foreach (var t in pinnedTerms.Where(t => !ContainsFolded(before!, t)))
                    failures.Add($"pinned term '{t}' is not in mutool's text of {fixtureName}, so the pin measures nothing");
            if (terms.Count == 0)
                failures.Add($"pinned regression fixture {fixtureName} yields no term to redact, so the pin measures nothing");
        }

        foreach (var term in terms)
        {
            var output = Path.Combine(Path.GetTempPath(), $"excise-collateral-{Guid.NewGuid():N}.pdf");
            var reported = 0;
            try
            {
                try
                {
                    using var doc = CorpusPasswords.Open(path!);
                    reported = doc.RedactText(term, RedactionOptions.Default).VerifiedRemovals;
                    doc.Save(output);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    // #1046: the sampled corpora are renderer regression suites
                    // — deliberately full of malformed files — so a throw here
                    // is expected on some of them and must not redden the gate
                    // for every other document.
                    //
                    // It is still RECORDED, and ratcheted like a collateral
                    // number: a document that throws today may keep throwing,
                    // but a NEW throw is a regression and fails. Skipping
                    // silently is what let a defect hide in this corpus in the
                    // first place.
                    measured[term] = ThrewSentinel;
                    var throwKey = $"{fixtureName}|{term}";
                    if (!baseline.TryGetValue(throwKey, out var wasThrowing) || wasThrowing != ThrewSentinel)
                        failures.Add(
                            $"'{term}': redaction threw {ex.GetType().Name} — " +
                            $"{ex.Message}. This document did not throw before.");
                    continue;
                }

                var after = ExtractAll(output, CorpusPasswords.For(path!), usePoppler);
                if (after == null)
                {
                    failures.Add($"'{term}': {oracleName} read the original but cannot read excise's redacted output");
                    continue;
                }

                // Half one: the term must actually be gone. Already covered
                // elsewhere, asserted here so a "0 collateral" result cannot be
                // achieved by doing nothing at all.
                if (ContainsFolded(after, term))
                    failures.Add($"'{term}': still present after redaction");

                // #1094: the COUNT, refereed by mutool. This is the one number
                // a user reads and acts on, and until now nothing checked it
                // corpus-wide -- every other count assertion in the suite is a
                // .Should().Be(1) on a fixture where matching SUCCEEDS, which
                // is precisely where #1043 (reporting attempts as removals) is
                // invisible.
                var oracleRemoved = CountOccurrences(before, term) - CountOccurrences(after, term);
                //
                // Non-vacuous by construction: terms are SAMPLED FROM the
                // document's own text, so CountOccurrences(before, term) is
                // always > 0 and there is always a real number to disagree
                // with.
                //
                // ⚠️ This comment used to read "Measured at introduction: 0
                // mismatches in 235 rows". That measurement was WRONG — it was
                // taken with a Console.WriteLine diagnostic in a class with no
                // ITestOutputHelper, so it could not have printed a mismatch if
                // one existed. Four fixtures disagree; they are in
                // CountDisagreesWithOracle above. A gate hardened on a
                // measurement that could not fail is the same vacuity this file
                // exists to catch, one level up.
                // #1954: plain and structured MuPDF output count coincident
                // drawing differently on this pinned fixture. Corroborate with
                // structured MuPDF AND independent Poppler; never excuse wrong
                // reporting, missing references, or surviving terms.
                var corroborated = reported != oracleRemoved && fixtureName == "issue1350.pdf"
                    && CorroborateCoincidentCount(path!, output, term, reported);
                if (corroborated)
                    _output.WriteLine($"DEFERRED #1954: '{term}' reported={reported}, plain MuPDF={oracleRemoved}; structured MuPDF and Poppler both corroborate {reported} removals and no residual term.");
                if (reported != oracleRemoved && !corroborated) countMismatches++;
                if (reported != oracleRemoved && !corroborated && !CountDisagreesWithOracle.Contains(fixtureName))
                    failures.Add(
                        $"'{term}': excise reported {reported} removed, {oracleName} says " +
                        $"{oracleRemoved} ({CountOccurrences(before, term)} before, " +
                        $"{CountOccurrences(after, term)} after). The count is the one " +
                        "number a user reads and acts on (#1043, #1094).");

                var removed = Alnum(before) - Alnum(after);
                var termCost = term.Length * CountOccurrences(before, term);
                var collateral = Math.Max(0, removed - termCost);
                measured[term] = collateral;

                var key = $"{fixtureName}|{term}";

                // #1530: an ABSENT key used to apply NO ceiling at all, so a
                // large share of the rows this harness runs — the corpus is
                // sampled dynamically while the baseline holds 235 keys — could
                // destroy an arbitrary amount of untargeted text silently. The
                // term-still-present and count-vs-oracle assertions ran either
                // way, so those rows were not vacuous; it was the COLLATERAL
                // property specifically that went unbounded, and that is the
                // #942/#899 defect class (redaction destroying 5-36% of a
                // document per term).
                //
                // An unbaselined row is now held to the ceiling a ZERO-baseline
                // row gets. Treating "no recorded collateral" as "expect none"
                // is the faithful default rather than a guess: that is what the
                // corpus looks like (see UnbaselinedCollateralCeiling).
                if (CollateralExceedsCeiling(baseline, key, collateral, out var message))
                    failures.Add($"'{term}': {message}");
            }
            finally { try { File.Delete(output); } catch { /* best effort */ } }
        }

        if (UpdateMode)
        {
            WriteBaseline(fixtureName, measured);
            Assert.Skip(
                $"REDACTION_COLLATERAL_UPDATE=1 rewrote the baseline for {fixtureName}; no verdict." +
                (failures.Count == 0 ? "" : $" Not judged:\n{string.Join("\n", failures)}"));
        }

        if (CountDisagreesWithOracle.Contains(fixtureName) && countMismatches == 0)
            failures.Add(
                $"{fixtureName} is listed in CountDisagreesWithOracle (#1101) but its counts " +
                "now agree with mutool on every sampled term. Delete its entry.");

        failures.Should().BeEmpty(
            $"{fixtureName}: redaction must remove the term and little else.\n" +
            string.Join("\n", failures) +
            "\n\nIf this is a deliberate behaviour change, re-run with " +
            "REDACTION_COLLATERAL_UPDATE=1 and review the baseline diff — the numbers are " +
            "how much untargeted text redaction destroys, so an increase is a defect until argued otherwise.");
    }

    private static bool CorroborateCoincidentCount(string original, string redacted, string term, int reported)
    {
        using var document = CorpusPasswords.Open(original);
        string? Structured(string path)
        {
            var text = new StringBuilder();
            for (var page = 1; page <= document.PageCount; page++)
            {
                var glyphs = MutoolGlyphPositions.ExtractPage(path, page);
                if (glyphs == null || glyphs.Count == 0) return null;
                foreach (var glyph in glyphs) text.Append(System.Net.WebUtility.HtmlDecode(glyph.Char));
                text.Append('\n');
            }
            return text.ToString();
        }
        var structuredBefore = Structured(original);
        var structuredAfter = Structured(redacted);
        var popplerBefore = PdftotextTextExtractor.ExtractAllPages(original, document.PageCount);
        var popplerAfter = PdftotextTextExtractor.ExtractAllPages(redacted, document.PageCount);
        int? Count(string? text) => text == null ? null : CountOccurrences(text, term);
        return DeferredOracleDisagreements.CountIsCorroborated(
            DeferredOracleDisagreements.Hash(original), reported,
            Count(structuredBefore), Count(structuredAfter),
            Count(popplerBefore == null ? null : string.Join('\n', popplerBefore)),
            Count(popplerAfter == null ? null : string.Join('\n', popplerAfter)));
    }

    /// <summary>
    /// Terms chosen BY THE DOCUMENT, not by a human who knows where the bug is:
    /// the most frequent word, one from the middle of the frequency
    /// distribution, and a rare one. Deterministic, so the baseline is stable.
    /// </summary>
    internal static List<string> SampleTerms(string text)
    {
        var freq = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var raw in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var w = new string(raw.Where(char.IsLetter).ToArray());
            if (w.Length < 4 || w.Length > 12) continue;
            freq[w] = freq.TryGetValue(w, out var n) ? n + 1 : 1;
        }
        var ordered = freq.Where(kv => kv.Value >= 2)
                          .OrderByDescending(kv => kv.Value)
                          .ThenBy(kv => kv.Key, StringComparer.Ordinal)
                          .Select(kv => kv.Key)
                          .ToList();
        if (ordered.Count == 0) return new List<string>();

        var picks = new List<string> { ordered[0] };
        if (ordered.Count > 2) picks.Add(ordered[ordered.Count / 2]);
        if (ordered.Count > 1) picks.Add(ordered[^1]);
        return picks.Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// #1178: frequency sampling is broad coverage, not a proof that the
    /// highest-collateral term was exercised. Once a corpus measurement finds
    /// such a term, keep it as a required probe so a frequency-distribution
    /// change cannot silently sample it away. These probes are intentionally
    /// tiny and reviewed; they complement rather than replace document-derived
    /// sampling.
    /// </summary>
    internal static List<string> ProbeTerms(string fixtureName, string text)
    {
        var terms = SampleTerms(text);
        foreach (var probes in new[] { WorstCollateralProbes, RegressionProbes })
        {
            if (!probes.TryGetValue(fixtureName, out var required)) continue;
            foreach (var term in required)
            {
                if (text.Contains(term, StringComparison.OrdinalIgnoreCase))
                    terms.Add(term);
            }
        }
        return terms.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    // This is not a second baseline: baseline.json sets the permitted numeric
    // floor, while this map pins the coverage decision that discovered it.
    private static readonly IReadOnlyDictionary<string, string[]> WorstCollateralProbes =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["ZapfDingbats.pdf"] = new[] { "document" },
        };

    /// <summary>
    /// Documents that have ALREADY leaked or over-removed. Pinned in by name
    /// and never sampled away (#1046).
    ///
    /// <para>Every redaction defect this project has found lived outside the
    /// smoke/federal set this harness used to cover: #1040's name survived on
    /// a Nitro Pro file in <c>pdfjs</c>, #1039's stall reproduced on a
    /// <c>pdfium</c> file. The gate that would have caught them was pointed
    /// somewhere else, so a one-off sweep found them instead — which is the
    /// job a gate exists to make unnecessary.</para>
    /// </summary>
    private static readonly string[] RegressionFixtures =
    {
        "test-pdfs/pdfjs/issue15629.pdf",              // #1040 — indirect /XObject leak
        "test-pdfs/pdfium/hello_world_split_streams.pdf", // #1039 — unterminated BT
    };

    /// <summary>
    /// #1889: the term each pinned regression fixture is pinned FOR. Both pinned
    /// documents hold under 200 characters of text (issue15629.pdf 40, the
    /// pdfium file 53), so the sampling gate skipped them as "too little text"
    /// on every run and the pin asserted nothing. A pinned fixture now bypasses
    /// that gate, must yield at least one term, and must contain its own term
    /// here, which is the name #1040 leaked. hello_world_split_streams.pdf needs
    /// no entry: sampling picks "world" (three occurrences) once the gate is
    /// bypassed.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string[]> RegressionProbes =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["issue15629.pdf"] = new[] { "Louise" },
        };

    private static string? PinnedRegressionPath(string fixtureName) =>
        RegressionFixtures.FirstOrDefault(rel => Path.GetFileName(rel) == fixtureName);

    /// <summary>Corpora sampled from, beyond the always-covered sets.</summary>
    private static readonly string[] SampledCorpora =
    {
        "test-pdfs/pdfjs", "test-pdfs/pdfium", "test-pdfs/pdf20", "test-pdfs/poppler",
    };

    /// <summary>
    /// Documents to draw from each sampled corpus; <b>0 means all of them, and
    /// that is the default</b>. Set <c>REDACTION_COLLATERAL_SAMPLE=N</c> for a
    /// fast slice while iterating locally.
    ///
    /// <para>Sampling was the plan until it was measured. The full sweep is
    /// <b>1,007 documents in 6m31s</b> — cheap, because ~90% of the corpus
    /// skips in about a millisecond for having too little text, and only the
    /// ~99 measurable documents cost real time. Raising a per-corpus sample
    /// from 12 to 45 added <b>four</b> measurable documents and no wall-clock
    /// at all, which makes a sample nearly all cost and no benefit.</para>
    ///
    /// <para>⚠️ A sample BOUNDS COVERAGE, and every redaction defect found so
    /// far was one document in several hundred: #1040 one file in pdfjs, #1039
    /// one in pdfium, and the first full run of this gate turned up #1047 (six
    /// occurrences of a term surviving) and #1048 (a crash) — neither of which
    /// any 12-per-corpus slice contained.</para>
    ///
    /// <para>Costs nothing on a machine without the gitignored corpora: the
    /// directories do not resolve and the rows are never generated.</para>
    /// </summary>
    private static int SampleSize =>
        int.TryParse(Environment.GetEnvironmentVariable("REDACTION_COLLATERAL_SAMPLE"), out var n)
            ? n
            : 0;

    private static IEnumerable<string> EnumerateFixtures()
    {
        // smoke/ and federal/ overlap (both carry irs-w4.pdf etc.) — dedupe by
        // basename or xunit skips the second theory row as a duplicate ID and
        // the "covered" fixture silently isn't.
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var dir in new[] { "test-pdfs/smoke", "test-pdfs/federal" })
        {
            var full = Resolve(dir);
            if (full == null) continue;
            foreach (var f in Directory.EnumerateFiles(full, "*.pdf").OrderBy(x => x, StringComparer.Ordinal))
                if (seen.Add(Path.GetFileName(f)))
                    yield return f;
        }

        foreach (var rel in RegressionFixtures)
        {
            var full = Resolve(rel);
            if (full != null && seen.Add(Path.GetFileName(full)))
                yield return full;
        }

        var take = SampleSize;
        foreach (var dir in SampledCorpora)
        {
            var full = Resolve(dir);
            if (full == null) continue;

            // Deterministic and spread across the corpus rather than the first
            // N alphabetically — a prefix of a sorted listing is a biased
            // sample (pdfjs names cluster by bug number, i.e. by era).
            var all = Directory.EnumerateFiles(full, "*.pdf")
                               .OrderBy(x => x, StringComparer.Ordinal)
                               .ToList();
            if (all.Count == 0) continue;

            var step = take <= 0 ? 1 : Math.Max(1, all.Count / take);
            for (var i = 0; i < all.Count; i += step)
                if (seen.Add(Path.GetFileName(all[i])))
                    yield return all[i];
        }
    }

    /// <summary>
    /// Repository fixture lookup. Delegates to the ONE shared locator
    /// (<see cref="TestRepoLayout"/>), which reaches the MAIN checkout from a git
    /// worktree by reading the worktree's <c>.git</c> file. This used to count
    /// '..' upward from the test host's WORKING directory, bounded at 6 — from a worktree the corpora are 7
    /// levels up, so the rows this class needs were never collected (#1527/#1525).
    /// </summary>
    private static string? Resolve(string rel) =>
        TestRepoLayout.FindDirectory(rel) ?? TestRepoLayout.FindFile(rel);

    /// <summary>
    /// All pages' text as mutool reads them (or pdftotext, when <paramref name="poppler"/>),
    /// or null when the tool fails. Throws when excise cannot open the document. pdftotext
    /// has no password path here, so an encrypted document reads as null under it (#2164).
    /// </summary>
    internal static string? ExtractAll(string pdfPath, string? password = null, bool poppler = false)
    {
        // The password of a corpus fixture is on file (tests/corpus-passwords.tsv), so a caller reading
        // the fixture itself passes nothing; one reading a temp OUTPUT, whose name is not on file,
        // passes the original's password (an encrypted document saves encrypted under its own key).
        password ??= CorpusPasswords.For(pdfPath);
        using var doc = PdfDocument.Open(
            File.ReadAllBytes(pdfPath),
            password == null ? new PdfOpenOptions() : new PdfOpenOptions { UserPassword = password });
        if (poppler && password != null) return null;
        var pages = poppler
            ? PdftotextTextExtractor.ExtractAllPages(pdfPath, doc.PageCount)
            : MutoolTextExtractor.ExtractAllPages(pdfPath, doc.PageCount, password);
        return pages == null ? null : string.Join("\n", pages);
    }

    private static int Alnum(string s) => s.Count(char.IsLetterOrDigit);

    /// <summary>
    /// The oracle's own folding, deliberately NOT excise's matcher: decompose
    /// (NFD), drop the combining-mark blocks (U+0300-036F, 1AB0-1AFF, 1DC0-1DFF,
    /// FE20-FE2F), then compare ignoring case, with the German sharp s read as
    /// "ss". Redaction ignores accents by default, so a count that does not
    /// would call a correct removal of 'evaluations' (for the term 'évaluations')
    /// a mismatch. Writing the fold here, from .NET's own normalization, keeps
    /// this check independent of the code it referees (rule 4).
    /// </summary>
    private static string FoldForOracle(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s.Normalize(NormalizationForm.FormD))
        {
            if (ch is >= '\u0300' and <= '\u036F' or >= '\u1AB0' and <= '\u1AFF'
                or >= '\u1DC0' and <= '\u1DFF' or >= '\uFE20' and <= '\uFE2F')
                continue;
            if (ch is '\u00DF' or '\u1E9E') { sb.Append("ss"); continue; }
            sb.Append(ch);
        }
        return sb.ToString();
    }

    private static bool ContainsFolded(string haystack, string needle) =>
        FoldForOracle(haystack).Contains(FoldForOracle(needle), StringComparison.OrdinalIgnoreCase);

    /// <summary>How often a text holds the term, also split by a hyphen at the end of a line ("ma-" / "chine").</summary>
    private static int CountOccurrences(string haystack, string needle)
    {
        needle = FoldForOracle(needle);
        if (needle.Length == 0) return 0;
        var pattern = string.Join(@"(?:[-\u00AD\u2010][ \t]*\r?\n[ \t]*)?", needle.Select(c => Regex.Escape(c.ToString())));
        return Regex.Count(FoldForOracle(haystack), pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private static Dictionary<string, int> LoadBaseline()
    {
        var p = Resolve(Path.GetDirectoryName(BaselinePath)!);
        var file = p == null ? null : Path.Combine(p, Path.GetFileName(BaselinePath));
        if (file == null || !File.Exists(file)) return new Dictionary<string, int>();
        using var doc = JsonDocument.Parse(File.ReadAllText(file));
        return doc.RootElement.EnumerateObject().ToDictionary(x => x.Name, x => x.Value.GetInt32());
    }

    private static void WriteBaseline(string fixtureName, SortedDictionary<string, int> measured)
    {
        var dir = Resolve(Path.GetDirectoryName(BaselinePath)!)
                  ?? throw new InvalidOperationException($"{BaselinePath} not found; the baseline was not written");
        var file = Path.Combine(dir, Path.GetFileName(BaselinePath));
        var all = LoadBaseline();
        foreach (var stale in all.Keys.Where(k => k.StartsWith(fixtureName + "|", StringComparison.Ordinal)).ToList())
            all.Remove(stale);
        foreach (var kv in measured) all[$"{fixtureName}|{kv.Key}"] = kv.Value;
        var sb = new StringBuilder("{\n");
        var keys = all.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
        for (var i = 0; i < keys.Count; i++)
            sb.Append("  \"").Append(keys[i]).Append("\": ")
              .Append(all[keys[i]].ToString(CultureInfo.InvariantCulture))
              .Append(i == keys.Count - 1 ? "\n" : ",\n");
        sb.Append("}\n");
        File.WriteAllText(file, sb.ToString());
    }
}
