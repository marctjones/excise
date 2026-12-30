using Excise.Unredact;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using AwesomeAssertions;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Xunit;
using Excise.TestSupport;

namespace Excise.Rendering.Tests.Differential;

/// <summary>
/// #1133/#1135 — recall@N per difficulty band for the residue engine, scored
/// against the CONSTRUCTED ground truth (#1134's manifest). The manifest is the
/// oracle: we placed the answer, so recovery is checked against what we placed,
/// never against excise's own claim.
///
/// <para>A MEASUREMENT, not a ratchet — it prints recall per band and asserts
/// only (a) it measured something (anti-vacuity) and (b) the NEGATIVE-CONTROL
/// bands stay near zero. A change that lifts real recall AND lifts B8/B6 did
/// not improve the tool; it taught the gap detector to invent gaps.</para>
/// </summary>
[Trait("Kind", "Unit")]
public sealed class ResidueRecoveryRecallTests
{
    private readonly ITestOutputHelper _out;
    public ResidueRecoveryRecallTests(ITestOutputHelper o) { _out = o; }

    private sealed record Case(string Id, string Answer, string Band, string Font,
                               double SizePt, string Method, string Colour,
                               string Position, string Dictionary, double GapWidthPt);

    /// <summary>
    /// The constructed corpus, via the ONE shared locator (#1527/#1529).
    /// This used to walk up to a <c>.git</c> marker — which in a git worktree is
    /// a FILE at the WORKTREE root, so it stopped one checkout short of the
    /// gitignored corpora and this gate skipped, claiming the corpus was absent
    /// while 265 files of it sat in the main checkout. Worse than its two
    /// siblings: on no match it returned the BIN directory rather than throwing.
    /// </summary>
    private static string? SyntheticCorpusManifest()
    {
        var corpus = TestRepoLayout.FindDirectory(Path.Combine("test-pdfs", "redaction-synthetic"));
        if (corpus == null) return null;
        var manifest = Path.Combine(corpus, "manifest.jsonl");
        return File.Exists(manifest) ? manifest : null;
    }

    // #1181: the candidate sets moved to SyntheticCorpusDictionaries so the
    // scorecard's residue driver scores recall against the SAME set the answer
    // was drawn from. The candidate set MUST match the manifest's `dictionary`
    // field (#1134) — a different dictionary measures coverage, not width
    // discrimination, and defeats the negative controls.
    private static IReadOnlyList<string> DictionaryFor(string kind) => SyntheticCorpusDictionaries.For(kind);

    /// <summary>
    /// The manifest methods residue recovery is scored on. <c>original</c> is an
    /// unredacted control and <c>under-box</c> belongs to the certain channel.
    /// </summary>
    internal static bool ScoresResidue(string method) =>
        method is "width-preserving" or "width-closing" or "defended";

    [Fact]
    public void RecallAtN_PerBand_AgainstConstructedGroundTruth()
    {
        var manifest = SyntheticCorpusManifest();
        Assert.SkipUnless(manifest != null, TestRepoLayout.AbsenceReason(
            "constructed corpus (run scripts/gen-redaction-corpus.py)",
            Path.Combine("test-pdfs", "redaction-synthetic", "manifest.jsonl")));
        var corpus = Path.GetDirectoryName(manifest)!;

        var cases = File.ReadAllLines(manifest).Where(l => l.Length > 0)
            .Select(l => JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(l)!)
            .Select(m => new Case(
                m["id"].GetString()!, m["answer"].GetString()!, m["band"].GetString()!,
                m["font"].GetString()!, m["sizePt"].GetDouble(), m["method"].GetString()!,
                m["colour"].GetString()!, m["position"].GetString()!,
                m["dictionary"].GetString()!, m["gapWidthPt"].GetDouble()))
            .ToList();

        // Residue recovery only applies to methods that leave a gap. under-box
        // is the certain channel (#1132); width-closing/defended are controls
        // measured below. Score residue on the gap-leaving methods.
        // Rank = 1-based position of answer (0 = not found); Bits = residual
        // entropy of the width bound (#1135's second number); Metric = which
        // width rung produced it, so an "exact" band cannot be inflated by
        // fallback cases sneaking in.
        var scored = new List<(Case C, int Rank, double Bits, string Metric)>();

        // ⚠️ #1714 — the comment above said "score residue on the gap-leaving
        // methods" and NOTHING enforced it: every manifest row was scored, so the
        // 108 unredacted `original` controls (no redaction, no gap, nothing to
        // recover) and the 40 `under-box` cases (a different channel) sat in the
        // denominators. Every populated band therefore printed exactly 50%,
        // because each has an equal-sized original arm (B1: 48 + 48 = 96).
        // Measured through the shipped CLI on the same cases, scored only on
        // gap-bearing rows: 80/80 within rank 5, not 50%.
        //
        // width-closing (B8) and defended (B9) stay IN: they are the negative
        // controls this test asserts must stay near zero, and they only mean
        // something if the engine is actually run on them.
        cases = cases.Where(c => ScoresResidue(c.Method)).ToList();

        foreach (var c in cases)
        {
            var pdf = Path.Combine(corpus, c.Id + ".pdf");
            if (!File.Exists(pdf)) continue;

            var dict = DictionaryFor(c.Dictionary);

            // #2753: a gap set apart as an ordinary space is no finding, so it recovers nothing.
            var recs = ResidueRecoveryEngine.Recover(pdf, dict).Where(r => r.Gap.OrdinarySpace == null).ToList();

            // Best rank of the true answer across all gaps the engine found, and
            // the bits/metric of the gap that carried it (or, if not found, the
            // tightest gap — the width bound stands whether or not the dictionary
            // happens to contain the answer).
            var rank = 0;
            double bits = double.NaN;
            string metric = "none";
            ResidueRecoveryEngine.Recovery? tightest = null;
            foreach (var r in recs)
            {
                if (tightest == null || r.ResidualEntropyBits < tightest.ResidualEntropyBits)
                    tightest = r;
                var idx = r.CandidatesFit
                    .Select((w, i) => (w, i))
                    .Where(t => string.Equals(t.w, c.Answer, StringComparison.Ordinal))
                    .Select(t => t.i + 1).DefaultIfEmpty(0).First();
                if (idx > 0 && (rank == 0 || idx < rank))
                {
                    rank = idx;
                    bits = r.ResidualEntropyBits;
                    metric = r.Gap.MetricSource.ToString();
                }
            }
            if (rank == 0 && tightest != null)
            {
                bits = tightest.ResidualEntropyBits;
                metric = tightest.Gap.MetricSource.ToString();
            }
            scored.Add((c, rank, bits, metric));
        }

        scored.Should().NotBeEmpty("the corpus must produce cases to score");

        // The guard for #1714: the filter above is one deleted line from being
        // silently gone, and the failure is a plausible-looking number (50%), not
        // a red test.
        scored.Should().OnlyContain(s => ScoresResidue(s.C.Method),
            "unredacted controls and under-box cases have no gap to recover; scoring them " +
            "halves every band's recall (#1714)");

        // ── report recall@N AND median residual bits per band (#1135's two
        //    numbers: recall = "caught in a shortlist", bits = "how much the
        //    width bound narrowed the space") ──────────────────────────────
        _out.WriteLine($"{"band",-6} {"cases",6} {"recall@1",9} {"recall@5",9} {"recall@20",10} {"med.bits",9}  note");
        var byBand = scored.GroupBy(s => s.C.Band).OrderBy(g => g.Key, StringComparer.Ordinal);
        double NegControlWorst = 0;
        double BpRecallAt20 = 0;
        static double Median(System.Collections.Generic.IEnumerable<double> xs)
        {
            var v = xs.Where(x => !double.IsNaN(x)).OrderBy(x => x).ToList();
            return v.Count == 0 ? double.NaN : v[v.Count / 2];
        }
        foreach (var g in byBand)
        {
            var n = g.Count();
            double At(int k) => (double)g.Count(s => s.Rank >= 1 && s.Rank <= k) / n;
            var medBits = Median(g.Select(s => s.Bits));
            var note = g.Key switch
            {
                "B6" => "NEG CONTROL (secret absent from dict) -> ~0",
                "B8" => "NEG CONTROL (width-closed) -> ~0",
                "B9" => "frontier (defended) -> ~0 today",
                "Bc" => "monospace -> should be low unique (all same width)",
                "Bn" => "digit-runs -> hard (few width classes)",
                "Bp" => "single-anchor (line edge) -> box channel (#1140)",
                _ => "",
            };
            var bitsStr = double.IsNaN(medBits) ? "-" : medBits.ToString("F1");
            _out.WriteLine($"{g.Key,-6} {n,6} {At(1),9:P0} {At(5),9:P0} {At(20),10:P0} {bitsStr,9}  {note}");
            if (g.Key is "B6" or "B8") NegControlWorst = Math.Max(NegControlWorst, At(20));
            if (g.Key == "Bp") BpRecallAt20 = At(20);
        }

        _out.WriteLine("");
        _out.WriteLine($"overall recall@5: {(double)scored.Count(s => s.Rank is >= 1 and <= 5) / scored.Count:P0}");

        // ── recall stratified by width-metric rung (#1135): an "exact" band's
        //    recall must not be inflated by fallback cases sneaking in. If a
        //    Standard14Exact-labelled band is actually recovering on the
        //    PositionTolerance rung, that shows here. ─────────────────
        _out.WriteLine("");
        _out.WriteLine("recall@5 by width-metric rung (exact must not borrow the fallback's number):");
        foreach (var mg in scored.Where(s => s.Rank > 0)
                                 .GroupBy(s => s.Metric).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var found = mg.Count(s => s.Rank <= 5);
            _out.WriteLine($"  {mg.Key,-26} {found}/{mg.Count()} recovered@5, median bits " +
                           $"{Median(mg.Select(s => s.Bits)):F1}");
        }

        // ── the only assertions: anti-vacuity + negative controls ─────────
        // The scorer must not credit recovery on width-closed or random-string
        // cases. If it does, the gap detector is inventing gaps and every other
        // number here is suspect.
        // Tight on purpose: the real engine sits at EXACTLY 0.0 on these bands,
        // so the headroom is for corpus jitter, not for tolerating fabrication.
        // A phantom name-width gap injected into DetectGaps lifts B8 to 12.5%
        // (1 of 8 answers matched) -- which this catches and 0.25 did not.
        NegControlWorst.Should().BeLessThan(0.10,
            "width-closed (B8) and random-string (B6) bands must stay near zero recall; " +
            "a high number means the engine is fabricating candidates, not recovering them");

        // #1140: single-anchor gaps (line-start/line-end) recovered at 0% before
        // the redaction-box channel — the two-glyph-gulf detector cannot see a
        // gap with no glyph on one side. The box width leaks it. This floor is
        // the anti-regression pin: it drops back to 0 the moment box detection
        // is disabled (verified), while the neg-control assertion above proves
        // the box channel did not fabricate its way to that number.
        BpRecallAt20.Should().BeGreaterThan(0.10,
            "single-anchor (Bp) recall must stay above 0 — the #1140 box channel; " +
            "if this is 0 the box gap detector stopped finding line-edge redactions");
    }
}
