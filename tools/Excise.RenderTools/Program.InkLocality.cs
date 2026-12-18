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
using Excise.Rendering.Differential;
using SkiaSharp;

namespace Excise.RenderTools;

partial class Program
{
    private const int InkTileGrid = 32;

    /// <summary>
    /// Shortest side a tile may have, in pixels, and the floor on the grid when
    /// honouring it.
    ///
    /// A fixed 32-square grid is fine on a letter page (19x24 px tiles at 72
    /// dpi) and degenerate on a small one: bug1844576.pdf renders 181x54, which
    /// gives tiles 1.7 px tall. At that granularity a sub-pixel vertical offset
    /// between two renderers moves a whole text row into a different tile, so
    /// the oracles stop agreeing tile-by-tile even when they agree completely
    /// about the page — and a majority rule reads that as "almost nothing is
    /// majority-inked", which makes the all-tiles-missing verdict trivial to
    /// satisfy by accident. bug1844576 is the worked case: excise renders it
    /// near-identically to mutool and it still scored 3 missing of 3 inked.
    /// </summary>
    private const int MinInkTilePixels = 8;
    private const int MinInkTileGrid = 4;

    /// <summary>
    /// Two rasters cover the same page region when their aspect ratios agree.
    /// 2% absorbs the pixel rounding two renderers do differently at the same
    /// DPI; a /CropBox-vs-/MediaBox disagreement is orders of magnitude larger.
    /// </summary>
    private static bool HasComparableGeometry(SkiaSharp.SKBitmap mine, SkiaSharp.SKBitmap reference)
    {
        if (mine.Width <= 0 || mine.Height <= 0 || reference.Width <= 0 || reference.Height <= 0)
            return false;

        var mineAspect = mine.Width / (double)mine.Height;
        var referenceAspect = reference.Width / (double)reference.Height;
        return Math.Abs(mineAspect - referenceAspect) <= 0.02 * mineAspect;
    }

    /// <summary>
    /// How many comparable oracles the ink-locality majority needs before it
    /// can produce a verdict at all (#976).
    ///
    /// Two is not enough: a 1-1 split is not a majority, so every tile scores
    /// zero votes and the page reports no missing content and no inked
    /// reference tiles — indistinguishable, from the outside, from a page that
    /// is fine. Three is the smallest pool in which a majority always exists.
    /// </summary>
    internal const int MinComparableOraclesForLocalityMajority = 3;

    /// <summary>
    /// Oracles whose raster covers the same page region as excise's, i.e. the
    /// pool <see cref="CompareInkLocalityByMajority"/> actually votes over.
    /// Nulls (oracles that refused) are skipped.
    /// </summary>
    internal static int CountComparableLocalityOracles(
        SkiaSharp.SKBitmap? exciseBmp,
        IReadOnlyList<SkiaSharp.SKBitmap?> references)
    {
        if (exciseBmp == null)
            return 0;

        var comparable = 0;
        foreach (var reference in references)
        {
            if (reference != null && HasComparableGeometry(exciseBmp, reference))
                comparable++;
        }

        return comparable;
    }

    /// <summary>
    /// Whether to spend the expensive oracles (Ghostscript ~59ms subprocess,
    /// PDFBox ~80ms JVM launch) on this page.
    ///
    /// Two independent reasons, and the second is #976's: the primaries
    /// disagree page-wide, OR the locality majority has too small a comparable
    /// pool to reach a verdict. The second can only fire when the primaries all
    /// AGREE — a primary that did not render, or that disagreed, already
    /// escalates — so it adds oracles precisely on the pages that look settled
    /// and are not.
    ///
    /// Escalating cannot turn a PASS into a failure: PASS needs excise to agree
    /// with a majority of the oracles that rendered, and three agreeing
    /// primaries stay a majority of four or five. It can only make the locality
    /// pool big enough to produce the verdict that was missing.
    ///
    /// It does NOT guarantee one: four comparable oracles can still split 2-2.
    /// The pool that could not decide is recorded on the entry
    /// (<c>comparableOracles</c>) rather than assumed away.
    /// </summary>
    /// <summary>
    /// PASS means excise agrees with a MAJORITY of the oracles that rendered
    /// (#865), and pulling in more oracles must never be able to manufacture
    /// that agreement — nor to destroy it. Three agreeing primaries are a
    /// majority of three, four and five alike, which is why #976's extra
    /// escalation cannot turn a PASS into a PASS_ONE or a DIFF.
    /// </summary>
    internal static bool OracleMajorityAgrees(int agreeingOracles, int comparedOracles)
        => comparedOracles >= 2 && agreeingOracles * 2 > comparedOracles;

    /// <summary>
    /// Splits per-oracle (excise vs one reference) metrics into the closest
    /// oracle (used by PASS_ONE's reference-center gating, which wants "is
    /// there SOME renderer excise agrees with") and the farthest (the
    /// headline, #1397(a)). A minimum-over-oracles headline is a quorum of
    /// one: adding a blank oracle that happens to resemble excise's own
    /// omission can move the number to zero without excise changing at all.
    /// </summary>
    internal static ((string Name, double Diff, double Mae) Best, (string Name, double Diff, double Mae) Worst)
        SelectHeadlineOracleMetrics(IReadOnlyList<(string Name, double Diff, double Mae)> metrics)
    {
        if (metrics.Count == 0)
            throw new ArgumentException("At least one oracle metric is required.", nameof(metrics));

        var best = metrics[0];
        var worst = metrics[0];
        foreach (var m in metrics)
        {
            if (m.Diff < best.Diff) best = m;
            if (m.Diff > worst.Diff) worst = m;
        }

        return (best, worst);
    }

    internal static bool ShouldEscalateOracles(
        bool primariesAgree,
        int comparableLocalityOracles,
        bool alwaysRunAllOracles)
        => alwaysRunAllOracles
           || !primariesAgree
           || comparableLocalityOracles < MinComparableOraclesForLocalityMajority;

    /// <summary>
    /// A tile-locality disagreement between two RENDERS (#1460b) — not
    /// excise-vs-oracle, and not the page-wide pass/fail threshold
    /// <see cref="ApplyOracleDisagreementMetrics"/> used to use. The page-wide
    /// diffFraction is a fraction of the WHOLE page, so on a sparse page (most
    /// conformance fixtures: mostly-white with one small feature under test)
    /// two renders can differ completely in the one region that matters and
    /// still land under any page-wide threshold, because "agreeing that the
    /// rest of the page is white" dominates the fraction. Reuses the same
    /// per-tile ink comparison #883/#932 already proved out for
    /// excise-vs-oracle-majority, just applied to an arbitrary pair.
    ///
    /// The "essentially none" x10 ratio (not "exactly none") guards against a
    /// stray antialiasing pixel reading as a real difference; requiring at
    /// least <see cref="MinAsymmetricTilesForPairDisagreement"/> tiles (not
    /// just one) guards against a single edge/position-drift tile the way
    /// <see cref="CompareInkLocalityByMajority"/>'s own doc comment measured
    /// was too sensitive at 1 tile (160/685 pdf.js pages).
    /// </summary>
    private const int MinAsymmetricTilesForPairDisagreement = 2;

    internal static bool OraclePairInkLocalityDisagrees(SkiaSharp.SKBitmap a, SkiaSharp.SKBitmap b)
    {
        if (!HasComparableGeometry(a, b))
            return false; // Different page box -- not a content question this check can answer.

        var tiles = ResolveInkTileGrid(Math.Min(a.Width, b.Width), Math.Min(a.Height, b.Height));
        var gridA = ComputeInkTileFractions(a, tiles);
        var gridB = ComputeInkTileFractions(b, tiles);
        if (gridA == null || gridB == null)
            return false;

        var asymmetricTiles = 0;
        for (var tile = 0; tile < tiles * tiles; tile++)
        {
            var fa = gridA[tile];
            var fb = gridB[tile];
            var aInked = fa >= InkTileThreshold;
            var bInked = fb >= InkTileThreshold;
            if (aInked && !bInked && fb * 10 < fa) asymmetricTiles++;
            else if (bInked && !aInked && fa * 10 < fb) asymmetricTiles++;
        }

        return asymmetricTiles >= MinAsymmetricTilesForPairDisagreement;
    }

    /// <summary>
    /// Null-safe wrapper for <see cref="OraclePairInkLocalityDisagrees"/> used
    /// by the #1460(c) escalation check. A small standalone method rather than
    /// an inline null-check keeps the containing corpus-scan page loop's
    /// nullable-flow analysis simple (that method is large enough that Roslyn
    /// measurably loses precision on unrelated nullable locals once more
    /// branch-heavy expressions are added directly inside it).
    /// </summary>
    private static bool PrimaryDisagreesWithExciseByLocality(SkiaSharp.SKBitmap? excise, SkiaSharp.SKBitmap? oracle)
        => excise != null && oracle != null && OraclePairInkLocalityDisagrees(excise, oracle);

    /// <summary>
    /// Tiles per axis for a page of this size — <see cref="InkTileGrid"/> unless
    /// that would make tiles smaller than <see cref="MinInkTilePixels"/>.
    /// </summary>
    private static int ResolveInkTileGrid(int width, int height)
    {
        var shortest = Math.Min(width, height);
        if (shortest <= 0)
            return MinInkTileGrid;

        return Math.Clamp(shortest / MinInkTilePixels, MinInkTileGrid, InkTileGrid);
    }

    /// <summary>
    /// A tile counts as inked when this fraction of its pixels are dark. Above
    /// antialiasing fringe, below a single glyph stroke.
    /// </summary>
    private const double InkTileThreshold = 0.005;

    /// <summary>
    /// Compare WHERE the ink is, not just how much (#883).
    ///
    /// diffFraction and ink coverage are both whole-page aggregates, so content
    /// that is small but meaningful is invisible to them. The worked case:
    /// bug_631912.pdf reported PASS at diffFraction 0.0012 while excise rendered
    /// the page BLANK and every oracle rendered the word "Test" — 760 dark
    /// pixels out of ~1.3 million, 0.06% of the page. No threshold on a
    /// page-wide average can separate that from antialiasing noise, because it
    /// IS smaller than antialiasing noise.
    ///
    /// Locality separates them. Tile the page; a tile where the oracle has real
    /// ink and excise has essentially none means content was dropped, however
    /// little of the page it occupies. Antialiasing cannot produce that — it
    /// perturbs edges of ink that is present in both.
    ///
    /// For a redaction tool the missing direction is the dangerous one: a
    /// reviewer cannot redact what they were never shown. The extra direction
    /// (excise has ink the oracle does not) catches the fabrication class from
    /// #878.
    ///
    /// SCORED BY MAJORITY, NOT BY A QUORUM OF ONE (#932). The first
    /// implementation compared against whichever single oracle had drawn the
    /// most ink, on the reasoning that "did ANY renderer draw content excise did
    /// not" wants the renderer that saw the most. For page CONTENT that is
    /// sound. For annotations it is not: ISO 32000-1 §12.5.5 says a reader
    /// SHOULD — not shall — synthesize an appearance for an annotation with no
    /// /AP, and the oracles duly disagree in both directions. Measured at 72 dpi
    /// by tests/annotation-synthesis-policy.json, mutool inks Redact/Sound/
    /// FileAttachment where pdftocairo and Ghostscript draw nothing, and
    /// pdftocairo inks Line/Ink/PolyLine/Link where mutool and Ghostscript draw
    /// nothing. "Most-inked" selects whichever oracle is the OUTLIER on that
    /// page, so on a near-blank conformance page whose only content is such an
    /// annotation, excise reads as MISSING_CONTENT precisely for agreeing with
    /// everyone else — 21 pages of it.
    ///
    /// So a tile counts as inked only when a MAJORITY of the oracles that
    /// rendered inked it, and missing only when a MAJORITY of them inked it and
    /// excise did not. A lone outlier can no longer convict, and a lone blank
    /// oracle can no longer acquit (the #883 case that ruled out "closest to
    /// excise": majority is not the same as nearest, and a single blanker oracle
    /// is now outvoted rather than promoted).
    ///
    /// Where only one oracle rendered, majority-of-one is that oracle, i.e.
    /// exactly the old behaviour — the blank-page catch (bug_631912: excise
    /// blank, every oracle drawing "Test") is not weakened.
    ///
    /// Tiles are compared as a fixed <see cref="InkTileGrid"/>-square grid of
    /// per-tile dark FRACTIONS, so oracles that rasterize a page at slightly
    /// different pixel dimensions are comparable without resampling anything.
    /// </summary>
    internal static (int missingTiles, int extraTiles, int inkedTiles) CompareInkLocalityByMajority(
        SkiaSharp.SKBitmap exciseBmp,
        IReadOnlyList<SkiaSharp.SKBitmap> references)
    {
        if (references.Count == 0)
            return (0, 0, 0);

        // Only oracles that rasterized the SAME PAGE REGION can be compared
        // tile by tile. bug1844576.pdf is the worked case: its /CropBox is
        // 181x54 pt inside a 612x792 /MediaBox, and pdftocairo renders the
        // MediaBox while excise, mutool and pdfium render the CropBox. Its
        // raster therefore holds the whole drawing in one corner, so every
        // relative tile means something different — and a majority rule handed
        // that oracle a full vote let it veto agreement everywhere, collapsing
        // the majority-inked set to 3 tiles and making all-tiles-missing
        // trivially true on a page excise renders correctly.
        var comparable = references
            .Where(reference => HasComparableGeometry(exciseBmp, reference))
            .ToArray();

        // If excise is the one whose geometry is odd, this check has no
        // opinion to offer: the disagreement is about the page box, not about
        // content, and the page-wide metrics already answer it.
        if (comparable.Length * 2 <= references.Count)
            return (0, 0, 0);

        // Sized from the SMALLEST page any renderer produced, so no bitmap in
        // the comparison ends up with sub-pixel-noise-sized tiles.
        var shortestWidth = exciseBmp.Width;
        var shortestHeight = exciseBmp.Height;
        foreach (var reference in comparable)
        {
            shortestWidth = Math.Min(shortestWidth, reference.Width);
            shortestHeight = Math.Min(shortestHeight, reference.Height);
        }
        var tiles = ResolveInkTileGrid(shortestWidth, shortestHeight);

        var mine = ComputeInkTileFractions(exciseBmp, tiles);
        if (mine == null)
            return (0, 0, 0);

        var oracleGrids = new List<double[]>(comparable.Length);
        foreach (var reference in comparable)
        {
            var grid = ComputeInkTileFractions(reference, tiles);
            if (grid != null)
                oracleGrids.Add(grid);
        }

        if (oracleGrids.Count == 0)
            return (0, 0, 0);

        int missing = 0, extra = 0, inked = 0;
        for (int tile = 0; tile < tiles * tiles; tile++)
        {
            var mineFrac = mine[tile];
            bool mineInked = mineFrac >= InkTileThreshold;
            int refInkedVotes = 0, missingVotes = 0, extraVotes = 0;

            foreach (var grid in oracleGrids)
            {
                var refFrac = grid[tile];
                bool refInked = refFrac >= InkTileThreshold;
                if (refInked) refInkedVotes++;
                // "Essentially none" rather than "exactly none": a stray
                // antialiasing artifact should not count as having rendered the
                // content.
                if (refInked && !mineInked && mineFrac * 10 < refFrac) missingVotes++;
                if (mineInked && !refInked && refFrac * 10 < mineFrac) extraVotes++;
            }

            if (refInkedVotes * 2 > oracleGrids.Count) inked++;
            if (missingVotes * 2 > oracleGrids.Count) missing++;
            if (extraVotes * 2 > oracleGrids.Count) extra++;
        }

        return (missing, extra, inked);
    }

    /// <summary>
    /// A page must be blank in EVERY tile the oracle majority inked before the
    /// locality counts become a verdict.
    ///
    /// Measured, because the obvious rule ("any missing tile") is far too
    /// sensitive: it flagged 160 of 685 pdf.js pages. Almost all were a single
    /// tile out of hundreds (missing=1/254, diffFraction 0.0000) — sub-pixel
    /// position differences between renderers move edge ink across a tile
    /// boundary, and no amount of tile-size tuning removes that.
    ///
    /// The all-tiles case has no such ambiguity, and it is not hypothetical:
    /// five pages hit it, and rendering each with excise confirms ink coverage
    /// of exactly 0.00000 while the oracles draw content. Those are five pages
    /// the gate used to PASS while excise showed the user a blank sheet.
    ///
    /// Partial loss — excise drops a paragraph but renders the rest — is NOT
    /// gated here. Distinguishing it from position drift needs more than tile
    /// occupancy, so the counts are recorded on every entry for follow-up
    /// rather than guessed at. extraInkTiles is likewise recorded and not
    /// gated: a page whose every excise-inked tile is blank in the oracle
    /// majority could not have reached PASS in the first place, so gating it
    /// would add a branch no run can take.
    /// </summary>
    internal static void ApplyInkLocalityVerdict(
        CorpusScanEntry entry,
        (int missingTiles, int extraTiles, int inkedTiles) locality,
        int oracleCount,
        int comparableOracleCount)
    {
        entry.missingInkTiles = locality.missingTiles;
        entry.extraInkTiles = locality.extraTiles;
        entry.referenceInkedTiles = locality.inkedTiles;
        // Recorded even — especially — when it is too small to decide anything
        // (#976). A pool of two that split 1-1 reports zero missing tiles and
        // zero inked reference tiles, which reads exactly like a clean page;
        // without this field a scan cannot say how many of its PASSes were
        // never actually checked for blankness.
        entry.comparableOracles = comparableOracleCount;
        // WHY the pool came up short (#989). #976 could say a page had no
        // verdict; it could not say why, so "no verdict" was a single silent
        // bucket that mixed causes with completely different remedies (a
        // timeout is a budget knob a future run could raise; a geometry
        // split — an oracle rasterizing /MediaBox where excise, mutool and
        // pdfium rasterize /CropBox, see CLAUDE.md — is not answerable by
        // this check at all, no matter the budget). Null when the pool
        // wasn't short, same as the other conditional fields on this entry.
        entry.localityShortReason = comparableOracleCount < MinComparableOraclesForLocalityMajority
            ? DetermineLocalityShortReason(entry, comparableOracleCount)
            : null;

        const int MinInkedTilesForBlankVerdict = 3;
        if (!string.Equals(entry.status, "PASS", StringComparison.Ordinal) ||
            locality.inkedTiles < MinInkedTilesForBlankVerdict ||
            locality.missingTiles != locality.inkedTiles)
        {
            return;
        }

        entry.status = "MISSING_CONTENT";
        entry.diagnostic = AppendDiagnostic(entry.diagnostic,
            $"excise rendered no ink in any of the {locality.inkedTiles} tile(s) a majority of " +
            $"{oracleCount} oracle(s) inked — the page is blank where the references agree " +
            "there is content");
    }

    /// <summary>
    /// Dark-pixel fraction per tile on a <paramref name="tiles"/>-square grid,
    /// so bitmaps of different pixel dimensions index the same tiles.
    /// </summary>
    /// <remarks>
    /// One page asks for the same bitmap's grid many times (each reference against
    /// excise, every reference pair, the majority vote), so grids are kept per bitmap
    /// and tile count for as long as the bitmap lives. Callers never mutate a bitmap
    /// after it is rendered or decoded. The returned array is shared: read it only.
    /// </remarks>
    private static double[]? ComputeInkTileFractions(SkiaSharp.SKBitmap bmp, int tiles)
    {
        var grids = InkTileGridCache.GetOrCreateValue(bmp);
        lock (grids)
        {
            if (grids.TryGetValue(tiles, out var cached))
                return cached;
            var grid = ComputeInkTileFractionsUncached(bmp, tiles);
            grids[tiles] = grid;
            return grid;
        }
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SkiaSharp.SKBitmap, Dictionary<int, double[]?>>
        InkTileGridCache = new();

    private static double[]? ComputeInkTileFractionsUncached(SkiaSharp.SKBitmap bmp, int tiles)
    {
        int w = bmp.Width, h = bmp.Height;
        if (w <= 0 || h <= 0)
            return null;

        // Read pixel memory directly when the layout allows; GetPixel is one native call
        // per pixel and dominated the scan's compare phase.
        var packed = DifferentialMetrics.TryGetPacked32Layout(bmp, out var layout)
            && bmp.GetPixels() != IntPtr.Zero;
        var pixels = packed ? bmp.GetPixelSpan() : default;
        var rowBytes = bmp.RowBytes;

        var fractions = new double[tiles * tiles];
        for (int ty = 0; ty < tiles; ty++)
        {
            int y0 = (int)((long)ty * h / tiles);
            int y1 = (int)((long)(ty + 1) * h / tiles);
            if (y1 <= y0) y1 = Math.Min(h, y0 + 1);
            for (int tx = 0; tx < tiles; tx++)
            {
                int x0 = (int)((long)tx * w / tiles);
                int x1 = (int)((long)(tx + 1) * w / tiles);
                if (x1 <= x0) x1 = Math.Min(w, x0 + 1);

                long total = 0, dark = 0;
                for (int y = y0; y < y1; y++)
                {
                    for (int x = x0; x < x1; x++)
                    {
                        total++;
                        var pixel = packed
                            ? DifferentialMetrics.ReadPacked32Pixel(pixels, rowBytes, x, y, layout)
                            : bmp.GetPixel(x, y);
                        if (IsInkPixel(pixel)) dark++;
                    }
                }
                fractions[ty * tiles + tx] = total == 0 ? 0 : dark / (double)total;
            }
        }

        return fractions;
    }

    private static bool IsInkPixel(SkiaSharp.SKColor p)
        => p.Alpha > 16 && (p.Red < 200 || p.Green < 200 || p.Blue < 200);

    private static (double diffFraction, double mae) MatchAndCompare(
        SkiaSharp.SKBitmap exciseBmp, SkiaSharp.SKBitmap reference)
    {
        SkiaSharp.SKBitmap probe = exciseBmp;
        bool needDispose = false;
        if (exciseBmp.Width != reference.Width || exciseBmp.Height != reference.Height)
        {
            probe = Excise.Rendering.Differential.DifferentialMetrics
                .ResizeMatch(exciseBmp, reference.Width, reference.Height);
            needDispose = true;
        }
        try
        {
            var report = Excise.Rendering.Differential.DifferentialMetrics.Compare(probe, reference);
            return (report.DifferingPixelFraction, report.MeanAbsoluteError);
        }
        finally
        {
            if (needDispose) probe.Dispose();
        }
    }

    internal static void ApplyOracleDisagreementMetrics(
        CorpusScanEntry entry,
        IReadOnlyList<(string Name, SkiaSharp.SKBitmap? Bitmap)> oracles)
    {
        var rendered = oracles
            .Where(o => o.Bitmap != null)
            .Select(o => (o.Name, Bitmap: o.Bitmap!))
            .ToArray();
        if (rendered.Length < 2)
            return;

        var pairs = 0;
        var disagreeingPairs = 0;
        double sumDiff = 0;
        double sumMae = 0;
        double maxDiff = 0;
        double maxPairMae = 0;

        for (var i = 0; i < rendered.Length; i++)
        {
            for (var j = i + 1; j < rendered.Length; j++)
            {
                var (diff, mae) = MatchAndCompare(rendered[i].Bitmap, rendered[j].Bitmap);
                pairs++;
                sumDiff += diff;
                sumMae += mae;
                maxDiff = Math.Max(maxDiff, diff);
                maxPairMae = Math.Max(maxPairMae, mae);
                // #1460(b): tile-locality, not the page-wide pass/fail
                // threshold -- see OraclePairInkLocalityDisagrees's doc
                // comment for why the page-wide fraction is vacuous on a
                // sparse page.
                if (OraclePairInkLocalityDisagrees(rendered[i].Bitmap, rendered[j].Bitmap))
                    disagreeingPairs++;
            }
        }

        entry.oracleComparisonPairs = pairs;
        entry.oracleDisagreeingPairs = disagreeingPairs;
        entry.oracleMaxDiffFraction = maxDiff;
        entry.oracleMaxMae = maxPairMae;
        entry.oracleMeanDiffFraction = sumDiff / pairs;
        entry.oracleMeanMae = sumMae / pairs;
    }

    internal static void ApplyReferenceCenterMetrics(
        CorpusScanEntry entry,
        IReadOnlyList<(string Name, SkiaSharp.SKBitmap? Bitmap)> renderers,
        double maxDiffFraction,
        double maxMae)
    {
        var rendered = renderers
            .Where(item => item.Bitmap != null)
            .Select(item => (item.Name, Bitmap: item.Bitmap!))
            .ToArray();
        if (rendered.Length < 3 || rendered.All(item => item.Name != "excise"))
            return;

        var pairs = new List<CorpusVisualVectorPair>();
        for (var i = 0; i < rendered.Length; i++)
        {
            for (var j = i + 1; j < rendered.Length; j++)
            {
                var metrics = MatchAndCompareVisualVector(rendered[i].Bitmap, rendered[j].Bitmap);
                pairs.Add(new CorpusVisualVectorPair
                {
                    a = rendered[i].Name,
                    b = rendered[j].Name,
                    diffFraction = metrics.diffFraction,
                    mae = metrics.mae,
                    rmse = metrics.rmse,
                    maxChannelDelta = metrics.maxChannelDelta,
                    meanDiffLuminance = metrics.meanDiffLuminance,
                    meanDiffChroma = metrics.meanDiffChroma,
                    darkPixelBalance = metrics.darkPixelBalance,
                    diffBoundsAreaFraction = metrics.diffBoundsAreaFraction,
                    score = metrics.score,
                });
            }
        }

        if (pairs.Count == 0)
            return;

        entry.visualVectorPairs = pairs;

        var exciseReferencePairs = pairs
            .Where(pair => pair.a == "excise" ^ pair.b == "excise")
            .ToArray();
        if (exciseReferencePairs.Length == 0)
            return;

        entry.exciseReferenceCenterScore = exciseReferencePairs.Average(pair => pair.score);

        var oracleNames = rendered
            .Select(item => item.Name)
            .Where(name => name != "excise")
            .ToArray();
        var oracleScores = new List<CorpusVisualCenterScore>();
        foreach (var oracle in oracleNames)
        {
            var oraclePairs = pairs
                .Where(pair => pair.a != "excise" && pair.b != "excise")
                .Where(pair => pair.a == oracle || pair.b == oracle)
                .ToArray();
            if (oraclePairs.Length == 0)
                continue;

            oracleScores.Add(new CorpusVisualCenterScore
            {
                name = oracle,
                score = oraclePairs.Average(pair => pair.score),
            });
        }

        if (oracleScores.Count == 0)
            return;

        var sortedOracleScores = oracleScores
            .OrderBy(score => score.score)
            .ThenBy(score => score.name, StringComparer.Ordinal)
            .ToArray();
        entry.visualCenterScores = sortedOracleScores;
        entry.oracleMeanCenterScore = sortedOracleScores.Average(score => score.score);
        entry.oracleMinCenterScore = sortedOracleScores.Min(score => score.score);
        entry.oracleMaxCenterScore = sortedOracleScores.Max(score => score.score);
        entry.exciseReferenceCenterRank =
            1 + sortedOracleScores.Count(score => score.score < entry.exciseReferenceCenterScore);

        entry.referenceCenterAgreement = IsReferenceCenterAgreement(
            entry,
            maxDiffFraction,
            maxMae);
    }

    private static bool IsReferenceCenterAgreement(
        CorpusScanEntry entry,
        double maxDiffFraction,
        double maxMae)
    {
        if (entry.comparedOracles is { } compared && compared < 3)
            return false;

        if (entry.oracleComparisonPairs is not { } oraclePairs || oraclePairs < 3)
            return false;

        if (entry.oracleDisagreeingPairs is not { } disagreeingPairs || disagreeingPairs == 0)
            return false;

        if (entry.exciseReferenceCenterScore is not { } exciseCenter ||
            entry.oracleMeanCenterScore is not { } oracleMeanCenter ||
            entry.oracleMeanDiffFraction is not { } oracleMeanDiff ||
            entry.oracleMeanMae is not { } oracleMeanMae)
        {
            return false;
        }

        // Keep this as a tolerance for renderer splits, not a way to hide
        // missing or badly wrong content. The best direct comparison still
        // needs acceptable average color error and must be no worse than the
        // reference renderers' own average disagreement.
        //
        // #1397(a): entry.mae/diffFraction are now the WORST per-oracle
        // disagreement (the headline). This check intentionally wants the
        // BEST one — the single oracle PASS_ONE is being justified against —
        // so it reads diffFractionBest/maeBest, not the headline fields.
        if (entry.maeBest > maxMae || entry.maeBest > oracleMeanMae)
            return false;

        if (entry.diffFractionBest > Math.Max(maxDiffFraction, oracleMeanDiff))
            return false;

        return exciseCenter <= oracleMeanCenter;
    }

    private static CorpusVisualVectorMetrics MatchAndCompareVisualVector(
        SkiaSharp.SKBitmap actual,
        SkiaSharp.SKBitmap reference)
    {
        SkiaSharp.SKBitmap probe = actual;
        SkiaSharp.SKBitmap referenceProbe = reference;
        var disposables = new List<SkiaSharp.SKBitmap>();
        if (actual.Width != reference.Width || actual.Height != reference.Height)
        {
            probe = Excise.Rendering.Differential.DifferentialMetrics
                .ResizeMatch(actual, reference.Width, reference.Height);
            disposables.Add(probe);
        }

        var pixels = (long)referenceProbe.Width * referenceProbe.Height;
        if (pixels > VisualVectorMaxPixelCount)
        {
            var scale = Math.Sqrt(VisualVectorMaxPixelCount / (double)pixels);
            var targetWidth = Math.Max(1, (int)Math.Round(referenceProbe.Width * scale));
            var targetHeight = Math.Max(1, (int)Math.Round(referenceProbe.Height * scale));
            var scaledProbe = Excise.Rendering.Differential.DifferentialMetrics
                .ResizeMatch(probe, targetWidth, targetHeight);
            var scaledReference = Excise.Rendering.Differential.DifferentialMetrics
                .ResizeMatch(referenceProbe, targetWidth, targetHeight);
            disposables.Add(scaledProbe);
            disposables.Add(scaledReference);
            probe = scaledProbe;
            referenceProbe = scaledReference;
        }

        try
        {
            return ComputeVisualVectorMetrics(probe, referenceProbe);
        }
        finally
        {
            foreach (var disposable in disposables)
                disposable.Dispose();
        }
    }

    private static CorpusVisualVectorMetrics ComputeVisualVectorMetrics(
        SkiaSharp.SKBitmap actual,
        SkiaSharp.SKBitmap reference)
    {
        if (actual.Width != reference.Width || actual.Height != reference.Height)
            throw new ArgumentException("Images must have matching dimensions.");

        var width = actual.Width;
        var height = actual.Height;
        var pixelCount = checked(width * height);
        long differingPixels = 0;
        long sumAbs = 0;
        double sumSquared = 0;
        int maxChannelDelta = 0;
        double diffLuminance = 0;
        double diffChroma = 0;
        long actualDarkPixels = 0;
        long referenceDarkPixels = 0;
        var left = width;
        var top = height;
        var right = -1;
        var bottom = -1;

        var actualPacked = DifferentialMetrics.TryGetPacked32Layout(actual, out var actualLayout)
            && actual.GetPixels() != IntPtr.Zero;
        var referencePacked = DifferentialMetrics.TryGetPacked32Layout(reference, out var referenceLayout)
            && reference.GetPixels() != IntPtr.Zero;
        var actualPixels = actualPacked ? actual.GetPixelSpan() : default;
        var referencePixels = referencePacked ? reference.GetPixelSpan() : default;

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var actualPixel = actualPacked
                    ? DifferentialMetrics.ReadPacked32Pixel(actualPixels, actual.RowBytes, x, y, actualLayout)
                    : actual.GetPixel(x, y);
                var referencePixel = referencePacked
                    ? DifferentialMetrics.ReadPacked32Pixel(referencePixels, reference.RowBytes, x, y, referenceLayout)
                    : reference.GetPixel(x, y);
                if (IsVisualVectorDarkPixel(actualPixel))
                    actualDarkPixels++;
                if (IsVisualVectorDarkPixel(referencePixel))
                    referenceDarkPixels++;

                var dR = Math.Abs(actualPixel.Red - referencePixel.Red);
                var dG = Math.Abs(actualPixel.Green - referencePixel.Green);
                var dB = Math.Abs(actualPixel.Blue - referencePixel.Blue);
                var worst = Math.Max(dR, Math.Max(dG, dB));

                sumAbs += dR + dG + dB;
                sumSquared += dR * dR + dG * dG + dB * dB;
                maxChannelDelta = Math.Max(maxChannelDelta, worst);

                if (worst <= VisualDiffAnalyzer.DefaultTolerance)
                    continue;

                differingPixels++;
                left = Math.Min(left, x);
                top = Math.Min(top, y);
                right = Math.Max(right, x + 1);
                bottom = Math.Max(bottom, y + 1);
                diffLuminance += Math.Abs(VisualVectorLuminance(actualPixel) - VisualVectorLuminance(referencePixel));
                diffChroma += VisualVectorChromaDistance(actualPixel, referencePixel);
            }
        }

        var diffFraction = (double)differingPixels / pixelCount;
        var mae = (double)sumAbs / (pixelCount * 3.0);
        var rmse = Math.Sqrt(sumSquared / (pixelCount * 3.0));
        var meanDiffLuminance = differingPixels == 0 ? 0 : diffLuminance / differingPixels;
        var meanDiffChroma = differingPixels == 0 ? 0 : diffChroma / differingPixels;
        var darkPixelBalance = ComputeVisualVectorBalance(actualDarkPixels, referenceDarkPixels);
        var boundsAreaFraction = differingPixels == 0
            ? 0
            : ((right - left) * (double)(bottom - top)) / pixelCount;

        var score =
            (0.25 * diffFraction)
            + (0.25 * Math.Clamp(mae / 255.0, 0, 1))
            + (0.15 * Math.Clamp(rmse / 255.0, 0, 1))
            + (0.15 * Math.Clamp(meanDiffLuminance / 255.0, 0, 1))
            + (0.10 * Math.Clamp(meanDiffChroma / 255.0, 0, 1))
            + (0.05 * (1.0 - darkPixelBalance))
            + (0.05 * Math.Clamp(boundsAreaFraction, 0, 1));

        return new CorpusVisualVectorMetrics(
            diffFraction,
            mae,
            rmse,
            maxChannelDelta,
            meanDiffLuminance,
            meanDiffChroma,
            darkPixelBalance,
            boundsAreaFraction,
            score);
    }

    private static double VisualVectorLuminance(SKColor color)
        => 0.299 * color.Red + 0.587 * color.Green + 0.114 * color.Blue;

    private static bool IsVisualVectorDarkPixel(SKColor color)
        => VisualVectorLuminance(color) < 200;

    private static double ComputeVisualVectorBalance(long a, long b)
    {
        var max = Math.Max(a, b);
        return max == 0 ? 1 : (double)Math.Min(a, b) / max;
    }

    private static double VisualVectorChromaDistance(SKColor a, SKColor b)
    {
        var cbA = -0.168736 * a.Red - 0.331264 * a.Green + 0.5 * a.Blue;
        var crA = 0.5 * a.Red - 0.418688 * a.Green - 0.081312 * a.Blue;
        var cbB = -0.168736 * b.Red - 0.331264 * b.Green + 0.5 * b.Blue;
        var crB = 0.5 * b.Red - 0.418688 * b.Green - 0.081312 * b.Blue;
        return (Math.Abs(cbA - cbB) + Math.Abs(crA - crB)) / 2.0;
    }
}
