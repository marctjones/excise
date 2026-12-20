using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Parsing;

/// <summary>
/// Structure-aware fuzzing of real, checked-in PDFs (#960, part 2 of 3).
///
/// <para><b>What this adds over the fuzzing already here.</b>
/// <see cref="ParserFuzzTests"/> flips random BYTES in a hand-built minimal
/// PDF; <see cref="Excise.Core.Tests.Fonts.FontParserFuzzTests"/> does the
/// same for font programs. Both mutate below the level of PDF syntax, so
/// almost every mutation lands in a string literal or a stream payload and
/// the interesting structural shapes — a reference retargeted at the wrong
/// object, a broken <c>endstream</c>, a truncated xref — come up only by
/// luck. This suite mutates at the level of PDF TOKENS, on documents that
/// carry real xref tables, object streams, filters and fonts rather than a
/// synthetic five-object skeleton. That is where the two crashes this work
/// found live (#969, #971): both are reference/recursion shapes, invisible
/// to a byte flipper.</para>
///
/// <para><b>Tier: t0, plus a deep sweep at release tier (#984).</b> At the
/// checked-in default (250) each row is a few hundred in-memory parses of
/// sub-kilobyte-to-17 KB fixtures and the whole class runs in seconds — cheap
/// enough for every push. Issue #960 asked for a nightly tier, but
/// <c>nightly-corpus</c> in <c>tests/format-compatibility-suite.json</c> is
/// still <c>status: planned</c> with <c>primaryCommand: null</c> — there is
/// no runner to schedule against. Rather than wait on that,
/// <c>scripts/run-deep-fuzz-sweep.sh</c> runs this same class at 20,000
/// iterations/seed (configurable via <c>EXCISE_FUZZ_ITERATIONS</c>, see
/// <see cref="Iterations"/>) from <c>run-full-suite.sh --everything</c> — the
/// existing hour-long release tier, where a couple of minutes is affordable.
/// Every escape this suite has actually found needed thousands of iterations
/// (see the table on #984), so 250 is a regression guard, not a discovery
/// mechanism; the deep sweep is where discovery happens. The redact-and-save
/// row is the exception to the t0 shape: at t0 it runs only an unmutated
/// control, and its mutated documents run only in the deep sweep.</para>
///
/// <para><b>Determinism.</b> Seeds are fixed and every failure message names
/// the seed and iteration, which together reproduce the exact byte sequence:
/// <c>Random(seed)</c> is replayed from the start, so iteration N is the same
/// document on every machine and every run. A fuzz failure nobody can
/// reproduce is a flake report, not a bug report.</para>
/// </summary>
public class StructureAwareFuzzTests
{
    /// <summary>
    /// Mutated documents per seed. Sized so a row stays in the low seconds:
    /// the point is many cheap shapes, not a long soak.
    ///
    /// <para><b>How to hunt with this (#984).</b> Set the
    /// <c>EXCISE_FUZZ_ITERATIONS</c> environment variable — e.g.
    /// <c>EXCISE_FUZZ_ITERATIONS=20000 dotnet test --project Excise.Core.Tests
    /// --filter-class '*StructureAwareFuzzTests'</c>, or just run
    /// <c>scripts/run-deep-fuzz-sweep.sh</c>, which sets it for you. Because
    /// the seeds are fixed and mutation N depends only on how many prior
    /// mutations were drawn from the same <c>Random(seed)</c> — never on the
    /// configured depth — iteration N is the identical document at ANY
    /// setting, so a deep-sweep finding reproduces exactly by restoring the
    /// iteration count and the seed named in the failure message. That is how
    /// #975 was filed, back when this was a manual "raise it, run it, put it
    /// back" step. Do NOT raise the 250 default permanently: t0's whole
    /// budget is ~30s and every push pays this row.</para>
    ///
    /// <para><b>A green run at 250 is not "no defects left".</b> The deep
    /// sweep that shook out #974's seven escapes kept finding more as the
    /// depth grew, ending at a JBIG2 allocation defect (#975) around
    /// iteration 5400. #975 is now FIXED (7368b8c7) — re-run at
    /// EXCISE_FUZZ_ITERATIONS=20000 on 2026-08-16, all six rows pass in
    /// ~28s — so do not restate "deliberately still open" here; that was
    /// true when this paragraph was written and stopped being true once the
    /// fix landed. Re-verify against a fresh sweep before trusting this
    /// note, the same rule CLAUDE.md applies to its own stale-claim history.
    /// This gate says "no worse than what we fixed", the same honesty the
    /// extraction-parity floors carry in CLAUDE.md — a green run at any
    /// depth is a regression guard for what has already been found, not
    /// proof nothing remains. <c>scripts/run-deep-fuzz-sweep.sh</c> runs this
    /// row at depth from <c>run-full-suite.sh --everything</c> so that depth
    /// is reached at least once per release rather than only when someone
    /// remembers to raise it by hand.</para>
    /// </summary>
    private static readonly int? ConfiguredIterations = ResolveConfiguredIterations();

    private static readonly int Iterations = ConfiguredIterations ?? 250;

    private static int? ResolveConfiguredIterations()
    {
        var raw = Environment.GetEnvironmentVariable("EXCISE_FUZZ_ITERATIONS");
        if (!string.IsNullOrWhiteSpace(raw) && int.TryParse(raw, out var configured) && configured > 0)
            return configured;
        return null;
    }

    /// <summary>
    /// Mutated documents the redact-and-save row runs. Zero unless the deep
    /// sweep set <c>EXCISE_FUZZ_ITERATIONS</c>: the row is derived from that one
    /// variable on purpose, because a second variable that is unset or misspelt
    /// would give a green sweep that redacted nothing. One tenth of the open
    /// depth because a redaction and a save cost far more than an open.
    /// </summary>
    private static readonly int RedactIterations =
        ConfiguredIterations is { } depth ? Math.Max(1, depth / 10) : 0;

    /// <summary>
    /// Hang budget for the redact-and-save row: 50 ms per document, control
    /// included, never below the 2-minute floor the other rows use. A healthy
    /// document costs about 2 ms (10,000 in 17 s, 2026-11-29), so this is a hang
    /// detector with a wide margin, and a hang costs the sweep minutes, not ten.
    /// </summary>
    private static TimeSpan RedactRowBudget(int documents)
    {
        var scaled = TimeSpan.FromMilliseconds(50.0 * documents);
        var floor = TimeSpan.FromMinutes(2); return scaled > floor ? scaled : floor;
    }

    /// <summary>
    /// Budget for one theory row. Generous versus the ~1-3s a row actually
    /// takes at the default 250, because this is a hang DETECTOR, not a
    /// performance budget — a row that trips it has found an unbounded loop,
    /// and a tight bound here would just make the suite flaky on a loaded
    /// machine. Scales with <see cref="Iterations"/> (20ms/iteration, well
    /// above the ~1ms/iteration a healthy row actually costs) so a deep
    /// sweep (#984) is not misreported as a hang purely for doing more work;
    /// never below the original 2-minute floor, so the default 250-iteration
    /// row keeps its existing behaviour exactly.
    /// </summary>
    private static readonly TimeSpan RowBudget = ComputeRowBudget();

    private static TimeSpan ComputeRowBudget()
    {
        var scaled = TimeSpan.FromMilliseconds(20.0 * Iterations);
        var floor = TimeSpan.FromMinutes(2);
        return scaled > floor ? scaled : floor;
    }

    /// <summary>
    /// Git-tracked fixtures only — no gitignored corpus, so this suite needs
    /// no <c>[requires:]</c> allowlist entry and runs identically on a bare
    /// CI runner and a corpus-equipped dev box. Chosen for structural
    /// variety rather than size: different filters, an xref stream + hybrid
    /// revision, and one real-world text/font document.
    /// </summary>
    private static readonly string[] FixtureRelativePaths =
    {
        "test-pdfs/pdf20/flate-predictor-png-image.pdf",
        "test-pdfs/pdf20/dct-colotransform-image.pdf",
        "test-pdfs/pdf20/jbig2-globals-image.pdf",
        "test-pdfs/pdf20/indexed-image.pdf",
        "test-pdfs/generated-regressions/hybrid-xrefstm-revision-probe.pdf",
        "test-pdfs/sample-pdfs/birth-certificate-request-scrambled.pdf",
    };

    [Theory]
    [InlineData(9601)]
    [InlineData(9602)]
    [InlineData(9603)]
    [InlineData(9604)]
    public async Task PdfDocument_Open_TokenMutatedRealFixture_FailsGracefullyOrParses(int seed)
    {
        var fixtures = LoadFixtures();

        // Reported on a budget breach: the loop cannot narrate itself once it
        // stops making progress, so the last iteration entered is the only
        // clue to which document hung.
        int lastIteration = -1;
        string lastFixture = "(none)";

        await AdversarialInputContract.WithinBudget(
            $"seed={seed} row", RowBudget, () =>
            {
                var rng = new Random(seed);
                for (int iter = 0; iter < Iterations; iter++)
                {
                    var (name, original) = fixtures[iter % fixtures.Count];
                    lastIteration = iter;
                    lastFixture = name;

                    var mutated = Mutate(original, rng);
                    try
                    {
                        Exercise(mutated);
                    }
                    catch (Exception ex)
                    {
                        AdversarialInputContract.AssertGraceful(
                            ex, $"[{name}] seed={seed} iter={iter}", mutated);
                    }
                }
            });

        lastIteration.Should().Be(Iterations - 1,
            $"the row must complete every iteration (last fixture: {lastFixture})");
    }

    /// <summary>
    /// Truncation gets its own row because it is the single most common
    /// real-world corruption (an interrupted download, a truncated upload)
    /// and because a random cut point exercises every recovery path in turn:
    /// missing %%EOF, half an xref, a stream with no endstream, an object
    /// with no endobj.
    /// </summary>
    [Theory]
    [InlineData(9611)]
    [InlineData(9612)]
    public async Task PdfDocument_Open_TruncatedRealFixture_FailsGracefullyOrParses(int seed)
    {
        var fixtures = LoadFixtures();

        await AdversarialInputContract.WithinBudget(
            $"truncation seed={seed} row", RowBudget, () =>
            {
                var rng = new Random(seed);
                for (int iter = 0; iter < Iterations; iter++)
                {
                    var (name, original) = fixtures[iter % fixtures.Count];
                    // Never an empty file (already covered by ParserFuzzTests'
                    // zero-length random inputs) and never the whole file.
                    int cut = rng.Next(1, original.Length);
                    var truncated = original.AsSpan(0, cut).ToArray();
                    try
                    {
                        Exercise(truncated);
                    }
                    catch (Exception ex)
                    {
                        AdversarialInputContract.AssertGraceful(
                            ex, $"[{name}] truncated to {cut}/{original.Length} seed={seed} iter={iter}", truncated);
                    }
                }
            });
    }

    /// <summary>
    /// Redact, save and reopen: the path the rows above never reach (#984).
    ///
    /// <para><b>Control, every tier.</b> Each fixture, unmutated, under the
    /// Standard and the Maximum profile, must redact without an exception, show
    /// work in its report, save, and reopen. That is the precondition the
    /// mutated documents need, and it is checked by identity (every fixture,
    /// every profile), so the row cannot pass by redacting nothing.</para>
    ///
    /// <para><b>Mutated, deep sweep only.</b> With <c>EXCISE_FUZZ_ITERATIONS</c>
    /// set (<c>scripts/run-deep-fuzz-sweep.sh</c>), <see cref="RedactIterations"/>
    /// token-mutated documents go through the same path. Each must either fail
    /// with a typed exception (<see cref="AdversarialInputContract.IsGraceful"/>,
    /// unwidened) or produce a file excise itself can reopen. A save that cannot
    /// be reopened is reported with whether a plain open-and-save of the same
    /// input reopens, so the finding points at the writer or at redaction.</para>
    ///
    /// <para><b>All defects in one run.</b> Unlike the rows above, this row does
    /// not stop at the first escape: it groups them by exception type and the
    /// first excise frame and fails once, listing each distinct defect with the
    /// seed and iteration that reproduce it. A redaction path that was never
    /// fuzzed is expected to have more than one.</para>
    ///
    /// <para>This is a robustness row, not a leak test: it makes no claim that
    /// the term is gone, so it needs no independent oracle (CLAUDE.md rule 4
    /// covers leak claims).</para>
    /// </summary>
    [Fact]
    public async Task RedactAndSave_RealFixtures_RoundTripUnmutated_FailGracefullyWhenMutated()
    {
        const int seed = 9621;
        var fixtures = LoadFixtures();
        var terms = fixtures.Select(f => FirstWordOnFirstPage(f.Bytes)).ToList();
        var profiles = new[] { RedactionOptions.Default, RedactionOptions.Maximum };

        int lastIteration = -1;
        string lastFixture = "(none)";
        int roundTrips = 0;
        var defects = new SortedDictionary<string, (int Count, string FirstRepro)>(StringComparer.Ordinal);

        void Record(string key, string repro, string detail)
        {
            defects[key] = defects.TryGetValue(key, out var seen)
                ? (seen.Count + 1, seen.FirstRepro)
                : (1, $"{repro}: {detail}");
        }

        void RunRow()
        {
            for (int f = 0; f < fixtures.Count; f++)
            {
                foreach (var options in profiles)
                {
                    var (name, original) = fixtures[f];
                    var repro = $"control [{name}] {options.Profile}";
                    lastFixture = repro;
                    byte[] saved;
                    bool didWork;
                    string summary;
                    try
                    {
                        (saved, didWork, summary) = RedactAndSave(original, terms[f], options);
                    }
                    catch (Exception ex)
                    {
                        throw new Xunit.Sdk.XunitException(
                            $"{repro}: an unmutated fixture must redact and save, but threw " +
                            $"{ex.GetType().Name} (\"{ex.Message}\")\nSTACK:\n{ex.StackTrace}");
                    }
                    if (!FixturesWithNothingToRedact.Contains(name))
                        didWork.Should().BeTrue(
                            $"{repro}: the redaction must locate the term or change an image, " +
                            $"or the mutated documents below exercise nothing (reports: {summary})");
                    if (ReopenProblem(saved, original) is { } problem)
                        throw new Xunit.Sdk.XunitException($"{repro}: {problem}");
                }
            }

            var rng = new Random(seed);
            for (int iter = 0; iter < RedactIterations; iter++)
            {
                int f = iter % fixtures.Count;
                var (name, original) = fixtures[f];
                var options = profiles[(iter / fixtures.Count) % profiles.Length];
                var repro = $"[{name}] {options.Profile} seed={seed} iter={iter}";
                lastIteration = iter;
                lastFixture = repro;

                var mutated = Mutate(original, rng);
                byte[]? saved = null;
                try
                {
                    saved = RedactAndSave(mutated, terms[f], options).Saved;
                }
                catch (Exception ex) when (!AdversarialInputContract.IsGraceful(ex))
                {
                    Record($"{ex.GetType().Name} at {FirstExciseFrame(ex)}", repro,
                        $"(len={mutated.Length}) \"{ex.Message}\"\nSTACK:\n{ex.StackTrace}");
                }
                catch (Exception)
                {
                    // A typed refusal of a malformed document: the contract.
                }

                if (saved == null) continue;
                if (ReopenProblem(saved, mutated) is { } problem)
                    Record($"unreopenable save: {problem.Split('\n')[0]}", repro, problem);
                else
                    roundTrips++;
            }
        }

        int documents = RedactIterations + fixtures.Count * profiles.Length;
        try
        {
            await AdversarialInputContract.WithinBudget(
                $"redact-and-save seed={seed} row", RedactRowBudget(documents), RunRow);
        }
        catch (Xunit.Sdk.XunitException ex) when (ex.Message.Contains("still running after", StringComparison.Ordinal))
        {
            // The loop cannot narrate itself once it stops making progress: name
            // the document it was on, which is the repro.
            throw new Xunit.Sdk.XunitException(
                $"{ex.Message} Last document entered: {lastFixture} (reproduces at EXCISE_FUZZ_ITERATIONS " +
                $">= 10 * (iter + 1)). Defects recorded before it: {defects.Count}.");
        }

        if (defects.Count > 0)
            throw new Xunit.Sdk.XunitException(
                $"{defects.Count} distinct defect(s) in {RedactIterations} mutated redact-and-save documents. " +
                "Each first repro reproduces exactly at EXCISE_FUZZ_ITERATIONS >= 10 * (iter + 1). " +
                "Fix the product, do not widen IsGraceful.\n\n" +
                string.Join("\n\n", defects.Select(d => $"== {d.Key} (x{d.Value.Count})\n{d.Value.FirstRepro}")));

        lastIteration.Should().Be(RedactIterations - 1,
            $"the row must complete every iteration (last: {lastFixture})");
        if (RedactIterations > 0)
            roundTrips.Should().BeGreaterThan(0,
                "a deep sweep in which no mutated document completed a redact-save-reopen round trip " +
                "has exercised only the refusal paths");
    }

    /// <summary>
    /// Fixtures named here must still redact, save and reopen in the control,
    /// but are not required to show work: they are in the suite for their file
    /// STRUCTURE. The hybrid-xref probe's page holds one filled rectangle and no
    /// text or image. Named, not inferred, so a fixture whose term extraction
    /// breaks cannot drop out of the check unnoticed.
    /// </summary>
    private static readonly HashSet<string> FixturesWithNothingToRedact =
        new(StringComparer.Ordinal) { "hybrid-xrefstm-revision-probe.pdf" };

    /// <summary>
    /// Text redaction of <paramref name="term"/> (when the fixture has text) and
    /// an area redaction cutting through the centre of page 1, then a save. Returns the saved
    /// bytes, whether either redaction reported work, and what the reports say.
    /// </summary>
    private static (byte[] Saved, bool DidWork, string Summary) RedactAndSave(
        byte[] pdf, string? term, RedactionOptions options)
    {
        using var doc = PdfDocument.Open(pdf);
        bool didWork = false;
        var summary = new StringBuilder();
        if (term != null)
        {
            var report = doc.RedactText(term, options);
            didWork |= report.MatchesLocated > 0;
            summary.Append($"text \"{term}\": located={report.MatchesLocated}; ");
        }
        else
        {
            summary.Append("no text term; ");
        }
        if (doc.PageCount >= 1)
        {
            var page = doc.GetPage(1);
            var area = LeftOfCentre(page.CropBox);
            var xobjectsBefore = XObjectNames(page);
            var report = page.RedactAreaWithReport(area, options);
            var xobjectsAfter = XObjectNames(page);
            // The page's XObject set, not the report's image counts: the area
            // report leaves ImageRegionsRedacted and ImagesDroppedWhole at zero
            // even when it edits or drops an image (#2142, found by this row's control).
            bool xobjectsChanged = !xobjectsBefore.SetEquals(xobjectsAfter);
            didWork |= report.MatchesLocated > 0 || xobjectsChanged;
            summary.Append($"area {area}: located={report.MatchesLocated} xobjects " +
                           $"[{string.Join(" ", xobjectsBefore)}] -> [{string.Join(" ", xobjectsAfter)}] " +
                           $"imageRegions={report.ImageRegionsRedacted} imagesDroppedWhole={report.ImagesDroppedWhole}");
        }
        return (doc.SaveToBytes(), didWork, summary.ToString());
    }

    /// <summary>
    /// The left half of the page's middle band: it ends on the vertical centre
    /// line, so content centred on the page is cut, not covered. A covered image
    /// only loses its <c>Do</c>; a cut one is decoded, blacked out in place and
    /// re-encoded (or dropped whole for a filter excise cannot re-encode), which
    /// is the path worth fuzzing. A hostile box (zero, infinite or NaN extent)
    /// falls back to a Letter-sized page, so the harness never builds an area
    /// excise's own geometry would not.
    /// </summary>
    private static PdfRectangle LeftOfCentre(PdfRectangle box)
    {
        var b = box.Normalize();
        double w = b.Right - b.Left, h = b.Top - b.Bottom;
        if (!double.IsFinite(w) || !double.IsFinite(h) || w <= 0 || h <= 0)
            b = new PdfRectangle(0, 0, 612, 792);
        w = b.Right - b.Left;
        h = b.Top - b.Bottom;
        return new PdfRectangle(b.Left, b.Bottom + h / 4, b.Left + w / 2, b.Top - h / 4);
    }

    /// <summary>
    /// Null when <paramref name="saved"/> opens. Otherwise what failed, and
    /// whether a plain open-and-save of <paramref name="input"/> reopens: if it
    /// does, redaction produced the bad file; if not, the writer did.
    /// </summary>
    private static string? ReopenProblem(byte[] saved, byte[] input)
    {
        try
        {
            using var reopened = PdfDocument.Open(saved);
            _ = reopened.PageCount;
            return null;
        }
        catch (Exception ex)
        {
            bool plainReopens;
            try
            {
                using var doc = PdfDocument.Open(input);
                using var plain = PdfDocument.Open(doc.SaveToBytes());
                _ = plain.PageCount;
                plainReopens = true;
            }
            catch (Exception)
            {
                plainReopens = false;
            }
            return $"excise wrote a file it cannot reopen: {ex.GetType().Name} at {FirstExciseFrame(ex)} " +
                   (plainReopens
                       ? "(a plain open-and-save of the same input reopens: redaction produced it)"
                       : "(a plain open-and-save of the same input does not reopen either: the writer produced it)") +
                   $"\n\"{ex.Message}\"\nSTACK:\n{ex.StackTrace}";
        }
    }

    /// <summary>The names in a page's <c>/XObject</c> resources.</summary>
    private static HashSet<string> XObjectNames(PdfPage page) =>
        page.Resources?.TryGet<Excise.Core.Primitives.PdfDictionary>("XObject") is { } xobjects
            ? xobjects.Keys.Select(k => k.Value).ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);

    /// <summary>The first excise product frame of an exception, for grouping.</summary>
    private static string FirstExciseFrame(Exception ex)
    {
        foreach (var line in (ex.StackTrace ?? "").Split('\n'))
        {
            var frame = line.Trim();
            if (frame.StartsWith("at Excise.", StringComparison.Ordinal)
                && !frame.StartsWith("at Excise.Core.Tests.", StringComparison.Ordinal))
            {
                int paren = frame.IndexOf('(');
                return paren > 0 ? frame[3..paren] : frame[3..];
            }
        }
        return "(no excise frame)";
    }

    /// <summary>
    /// The first word of four or more letters on page 1 of the UNMUTATED
    /// fixture, or null for an image-only fixture. Taken from the original so
    /// the term does not depend on what the mutation did to the text.
    /// </summary>
    private static string? FirstWordOnFirstPage(byte[] pdf)
    {
        using var doc = PdfDocument.Open(pdf);
        var text = doc.PageCount >= 1 ? doc.GetPage(1).Text : null;
        var match = text == null ? null : System.Text.RegularExpressions.Regex.Match(text, @"\p{L}{4,}");
        return match is { Success: true } ? match.Value : null;
    }

    /// <summary>
    /// Touches every surface a hostile document reaches in normal use. Text
    /// extraction is included deliberately: it is a third parser of the same
    /// content-stream bytes and it is where #971 (an unbounded recursion that
    /// killed the process) lived, unreached by any fuzzer that stopped at
    /// <c>PageCount</c>.
    /// </summary>
    private static void Exercise(byte[] pdf)
    {
        using var doc = PdfDocument.Open(pdf);
        int pageCount = doc.PageCount;

        // A lying /Count is a legal outcome of mutation (HostileStructureTests
        // pins int.MaxValue); cap the walk so the fuzzer cannot be talked into
        // a 2-billion-iteration loop by its own input.
        for (int p = 1; p <= Math.Min(pageCount, 3); p++)
        {
            var page = doc.GetPage(p);
            _ = page.GetContentStreamBytes();
            _ = page.Letters?.Count();
            _ = page.Text?.Length;
        }
    }

    // ---------------------------------------------------------------
    // Token-level mutation. Operates on the Latin-1 view of the file so
    // offsets are byte offsets: PDF syntax is ASCII, and stream payloads are
    // simply opaque bytes that some mutations happen to land in.
    // ---------------------------------------------------------------

    private static byte[] Mutate(byte[] original, Random rng)
    {
        var text = Encoding.Latin1.GetString(original);

        // Two or three mutations: enough to break structure in combination
        // (a retargeted reference AND a broken length is a shape one mutation
        // cannot make), few enough that the file stays PDF-shaped rather than
        // degenerating into the random noise ParserFuzzTests already covers.
        int count = rng.Next(2, 4);
        for (int i = 0; i < count; i++)
            text = ApplyOneMutation(text, rng);

        return Encoding.Latin1.GetBytes(text);
    }

    private static string ApplyOneMutation(string text, Random rng) => rng.Next(7) switch
    {
        0 => ReplaceNumber(text, rng),
        1 => RetargetReference(text, rng),
        2 => CorruptKeyword(text, rng),
        3 => SwapName(text, rng),
        4 => DeleteSpan(text, rng),
        5 => DuplicateSpan(text, rng),
        _ => BreakDelimiter(text, rng),
    };

    /// <summary>
    /// Hostile integers: zero, negative, and both int boundaries. These are
    /// what a /Length, /Count, /Size, /Prev or an xref offset must survive.
    /// </summary>
    private static readonly string[] HostileNumbers =
        { "0", "-1", "2147483647", "-2147483648", "99999999999", "4294967296" };

    private static string ReplaceNumber(string text, Random rng)
    {
        var spans = NumberSpans(text);
        if (spans.Count == 0) return text;
        var (start, length) = spans[rng.Next(spans.Count)];
        return text.Remove(start, length)
                   .Insert(start, HostileNumbers[rng.Next(HostileNumbers.Length)]);
    }

    /// <summary>
    /// Points an indirect reference at a different object number. This is the
    /// mutation that manufactures the cycles behind #969 — a /Length whose
    /// target is the object being parsed — and dangling references, which
    /// §7.3.10 says must read as null rather than fail the document.
    /// </summary>
    private static string RetargetReference(string text, Random rng)
    {
        var refs = new List<(int start, int length)>();
        for (int i = 0; i + 2 < text.Length; i++)
        {
            // "<n> <g> R" — locate by the R and walk back over two integers.
            if (text[i] != 'R') continue;
            if (i > 0 && !char.IsWhiteSpace(text[i - 1])) continue;
            if (i + 1 < text.Length && (char.IsLetterOrDigit(text[i + 1]) || text[i + 1] == '_')) continue;

            int j = i - 1;
            while (j >= 0 && char.IsWhiteSpace(text[j])) j--;
            int genEnd = j;
            while (j >= 0 && char.IsAsciiDigit(text[j])) j--;
            if (j == genEnd) continue;
            while (j >= 0 && char.IsWhiteSpace(text[j])) j--;
            int numEnd = j;
            while (j >= 0 && char.IsAsciiDigit(text[j])) j--;
            if (j == numEnd) continue;

            refs.Add((j + 1, numEnd - j));
        }

        if (refs.Count == 0) return text;
        var (start, length) = refs[rng.Next(refs.Count)];
        return text.Remove(start, length).Insert(start, rng.Next(0, 30).ToString());
    }

    private static readonly string[] StructuralKeywords =
        { "endstream", "endobj", "stream", "trailer", "startxref", "xref", "obj" };

    private static string CorruptKeyword(string text, Random rng)
    {
        var keyword = StructuralKeywords[rng.Next(StructuralKeywords.Length)];
        var positions = new List<int>();
        for (int i = text.IndexOf(keyword, StringComparison.Ordinal); i >= 0;
             i = text.IndexOf(keyword, i + 1, StringComparison.Ordinal))
            positions.Add(i);

        if (positions.Count == 0) return text;
        int at = positions[rng.Next(positions.Count)];
        // Transpose two characters rather than deleting the word: a keyword
        // that is *nearly* right is the harder recovery case, and the one a
        // real damaged file produces.
        var chars = text.ToCharArray();
        int k = at + rng.Next(keyword.Length - 1);
        (chars[k], chars[k + 1]) = (chars[k + 1], chars[k]);
        return new string(chars);
    }

    private static readonly string[] SubstituteNames =
        { "/Length", "/Filter", "/Type", "/Pages", "/Kids", "/Count", "/Root", "/Contents", "/W", "/Index" };

    private static string SwapName(string text, Random rng)
    {
        var spans = NameSpans(text);
        if (spans.Count == 0) return text;
        var (start, length) = spans[rng.Next(spans.Count)];
        return text.Remove(start, length)
                   .Insert(start, SubstituteNames[rng.Next(SubstituteNames.Length)]);
    }

    private static string DeleteSpan(string text, Random rng)
    {
        if (text.Length < 8) return text;
        int start = rng.Next(text.Length - 4);
        int length = Math.Min(rng.Next(1, 64), text.Length - start);
        return text.Remove(start, length);
    }

    private static string DuplicateSpan(string text, Random rng)
    {
        if (text.Length < 8) return text;
        int start = rng.Next(text.Length - 4);
        int length = Math.Min(rng.Next(1, 64), text.Length - start);
        return text.Insert(start, text.Substring(start, length));
    }

    private static string BreakDelimiter(string text, Random rng)
    {
        var delimiters = new[] { "<<", ">>", "[", "]", "(", ")" };
        var d = delimiters[rng.Next(delimiters.Length)];
        int at = text.IndexOf(d, StringComparison.Ordinal);
        if (at < 0) return text;

        // Walk to a random occurrence so mutation is not always the first one.
        int skip = rng.Next(8);
        for (int i = 0; i < skip; i++)
        {
            int next = text.IndexOf(d, at + d.Length, StringComparison.Ordinal);
            if (next < 0) break;
            at = next;
        }
        return text.Remove(at, d.Length);
    }

    /// <summary>Maximal runs of ASCII digits — every integer token in the file.</summary>
    private static List<(int start, int length)> NumberSpans(string text)
    {
        var spans = new List<(int, int)>();
        for (int i = 0; i < text.Length; i++)
        {
            if (!char.IsAsciiDigit(text[i])) continue;
            int j = i;
            while (j < text.Length && char.IsAsciiDigit(text[j])) j++;
            spans.Add((i, j - i));
            i = j - 1;
        }
        return spans;
    }

    /// <summary>
    /// Name tokens, matched from their leading '/' to the next delimiter, so a
    /// swap replaces a whole key (<c>/Length</c> -> <c>/Filter</c>) rather
    /// than corrupting the middle of one — the former changes the document's
    /// STRUCTURE, which is the point of this suite.
    /// </summary>
    private static List<(int start, int length)> NameSpans(string text)
    {
        var spans = new List<(int, int)>();
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '/') continue;
            int j = i + 1;
            while (j < text.Length && (char.IsAsciiLetterOrDigit(text[j]) || text[j] == '.' || text[j] == '#')) j++;
            spans.Add((i, j - i));
            i = j - 1;
        }
        return spans;
    }

    // ---------------------------------------------------------------
    // Fixture loading. These files are git-tracked, so a missing one is a
    // broken checkout, not an environment to skip on.
    // ---------------------------------------------------------------

    private static List<(string Name, byte[] Bytes)> LoadFixtures()
    {
        // #1706 — the shared locator, not a hand-rolled walk to excise.sln.
        var loaded = new List<(string, byte[])>();
        foreach (var relative in FixtureRelativePaths)
        {
            var path = TestRepoLayout.FindFile(relative);
            path.Should().NotBeNull(
                $"{relative} is checked into git; a missing fixture means a broken checkout, not an " +
                "environment this suite may quietly skip on");
            loaded.Add((Path.GetFileName(path!), File.ReadAllBytes(path!)));
        }
        return loaded;
    }
}
