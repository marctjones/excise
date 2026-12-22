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
    internal sealed class Jbig2ClassifyReport
    {
        public string generatedUtc { get; set; } = "";
        public string input { get; set; } = "";
        public int pdfs { get; set; }
        public int streams { get; set; }
        public Dictionary<string, int> counts { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> featureCounts { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> unsupportedFeatureCounts { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> segmentTypeCounts { get; set; } = new(StringComparer.Ordinal);
        public IReadOnlyList<Jbig2ClassifyEntry> entries { get; set; } = Array.Empty<Jbig2ClassifyEntry>();
    }

    internal sealed class Jbig2ClassifyEntry
    {
        public string path { get; set; } = "";
        public int pageNumber { get; set; }
        public string resourcePath { get; set; } = "";
        public int streamIndex { get; set; }
        public string status { get; set; } = "UNKNOWN";
        public int width { get; set; }
        public int height { get; set; }
        public IReadOnlyList<string> filters { get; set; } = Array.Empty<string>();
        public IReadOnlyList<string> features { get; set; } = Array.Empty<string>();
        public IReadOnlyList<string> unsupportedFeatures { get; set; } = Array.Empty<string>();
        public Dictionary<string, int> segmentTypeCounts { get; set; } = new(StringComparer.Ordinal);
        public IReadOnlyList<string> diagnostics { get; set; } = Array.Empty<string>();
        public IReadOnlyList<Jbig2CapabilitySegment> segments { get; set; } = Array.Empty<Jbig2CapabilitySegment>();
        public string? errorType { get; set; }
        public string? errorMessage { get; set; }
    }

    internal sealed class GuiDisplayHotspotReport
    {
        public string generatedUtc { get; set; } = "";
        public IReadOnlyList<string> inputReports { get; set; } = Array.Empty<string>();
        public int reportCount { get; set; }
        public int reportsWithPhaseTiming { get; set; }
        public int pageResultCount { get; set; }
        public int phaseCount { get; set; }
        public long totalPageElapsedMs { get; set; }
        public long totalMeasuredPhaseMs { get; set; }
        public Dictionary<string, int> statusCounts { get; set; } = new(StringComparer.Ordinal);
        public IReadOnlyList<GuiDisplayPhaseHotspot> phases { get; set; } = Array.Empty<GuiDisplayPhaseHotspot>();
    }

    internal sealed class GuiDisplayPhaseHotspot
    {
        public string phase { get; set; } = "";
        public string workloadId { get; set; } = "";
        public string component { get; set; } = "";
        public string route { get; set; } = "";
        public string category { get; set; } = "";
        public string scope { get; set; } = "";
        public string regressionPolicy { get; set; } = "";
        public int count { get; set; }
        public long totalMs { get; set; }
        public double averageMs { get; set; }
        public long p50Ms { get; set; }
        public long p95Ms { get; set; }
        public long maxMs { get; set; }
        public double shareOfMeasuredPhaseTime { get; set; }
    }

    internal sealed class CorpusHotspotReport
    {
        public string generatedUtc { get; set; } = "";
        public IReadOnlyList<string> inputReports { get; set; } = Array.Empty<string>();
        public int reportCount { get; set; }
        public int pageResultCount { get; set; }
        public int phaseCount { get; set; }
        public long totalPageElapsedMs { get; set; }
        public long totalMeasuredPhaseMs { get; set; }
        public Dictionary<string, int> statusCounts { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> cacheCounts { get; set; } = new(StringComparer.Ordinal);
        public IReadOnlyList<CorpusPhaseHotspot> phases { get; set; } = Array.Empty<CorpusPhaseHotspot>();
    }

    internal sealed class CorpusPhaseHotspot
    {
        public string phase { get; set; } = "";
        public string workloadId { get; set; } = "";
        public string component { get; set; } = "";
        public string route { get; set; } = "";
        public string category { get; set; } = "";
        public string scope { get; set; } = "";
        public string regressionPolicy { get; set; } = "";
        public int count { get; set; }
        public long totalMs { get; set; }
        public double averageMs { get; set; }
        public long p50Ms { get; set; }
        public long p95Ms { get; set; }
        public long maxMs { get; set; }
        public double shareOfMeasuredPhaseTime { get; set; }
    }

    internal sealed class CorpusScanEntry
    {
        public string path { get; set; } = "";
        public int pageNumber { get; set; } = 1;
        public string status { get; set; } = "UNKNOWN";
        public string resultStatus { get; set; } = "UNKNOWN";
        public string? resultCategory { get; set; }
        public string? resultReason { get; set; }
        public string? releaseStatus { get; set; }
        public string? qualityStatus { get; set; }
        public string? pixelAgreement { get; set; }
        public string? referenceSituation { get; set; }
        public string? targetBasis { get; set; }
        public string? targetRenderer { get; set; }
        public string? rootCause { get; set; }
        public string? improvementPriority { get; set; }
        public string? confidence { get; set; }
        public string? passOneReviewStatus { get; set; }
        public string? trackedBy { get; set; }
        public string? qualityReason { get; set; }
        public string? contractStatus { get; set; }
        public string? expectedStatus { get; set; }
        public string? expectedErrorContains { get; set; }
        public string? expectedResultStatus { get; set; }
        public string? expectedResultCategory { get; set; }
        public string? expectedResultReason { get; set; }
        public string? expectationResult { get; set; }
        public string? expectationFailure { get; set; }
        public string? expectedNote { get; set; }
        public int pageCount { get; set; }
        // HEADLINE metrics: excise vs whichever oracle excise agrees with
        // LEAST (#1397). A minimum-over-oracles headline is a quorum of one —
        // the same thing #932 removed from the verdict — and can be moved by
        // adding a blank oracle without excise changing at all. bestOracle /
        // diffFractionBest / maeBest keep the closest-oracle values for the
        // gating logic that intentionally wants them (IsReferenceCenterAgreement).
        public double diffFraction { get; set; }
        public double mae { get; set; }
        public string? worstOracle { get; set; }
        public double diffFractionBest { get; set; }
        public double maeBest { get; set; }
        // Per-oracle metrics — null when that oracle refused. The
        // distinction between PASS (both agree) and PASS_ONE (one
        // agrees) lives here.
        public double? diffFractionMutool { get; set; }
        public double? maeMutool { get; set; }
        public double? diffFractionCairo { get; set; }
        public double? maeCairo { get; set; }
        public double? diffFractionGhostscript { get; set; }
        public double? maeGhostscript { get; set; }
        public double? diffFractionPdfBox { get; set; }
        public double? maePdfBox { get; set; }
        public double? diffFractionApple { get; set; }
        public double? maeApple { get; set; }
        public double? diffFractionPdfium { get; set; }
        public double? maePdfium { get; set; }
        public string? bestOracle { get; set; }
        public string? visualCategory { get; set; }
        public string? visualHumanImpact { get; set; }
        public VisualDiffBounds? visualDiffBounds { get; set; }
        public IReadOnlyList<VisualDiffRegion>? visualTopRegions { get; set; }
        public int? comparedOracles { get; set; }
        public int? agreeingOracles { get; set; }
        // Ink-locality comparison against the oracle MAJORITY (#883, #932).
        // missingInkTiles>0 means most of the oracles that rendered drew content
        // in a region excise left blank; referenceInkedTiles counts the tiles
        // that majority inked.
        public int? missingInkTiles { get; set; }
        public int? extraInkTiles { get; set; }
        public int? referenceInkedTiles { get; set; }
        // How many of the oracles that rendered covered the SAME page region as
        // excise, i.e. the pool the locality majority voted over (#976). Below
        // MinComparableOraclesForLocalityMajority the check can return no
        // verdict at all, and this is the only field that says so.
        public int? comparableOracles { get; set; }
        // WHY comparableOracles came up short (#989): "geometry-mismatch",
        // "oracle-timeout", "oracle-refusal", or "too-few-oracles-attempted".
        // Null when the pool wasn't short (including when comparableOracles
        // itself is null, i.e. the locality check never ran at all).
        public string? localityShortReason { get; set; }
        public int? oracleComparisonPairs { get; set; }
        public int? oracleDisagreeingPairs { get; set; }
        public double? oracleMaxDiffFraction { get; set; }
        public double? oracleMaxMae { get; set; }
        public double? oracleMeanDiffFraction { get; set; }
        public double? oracleMeanMae { get; set; }
        // Perceptual comparison (#2189): ink-normalised and colour (block ΔE) differences, excise's
        // closest reference and the references' own median pairwise disagreement.
        public int? perceptualReferences { get; set; }
        public double? inkDifferenceBest { get; set; }
        public string? inkDifferenceBestOracle { get; set; }
        public double? inkDifferenceReferenceSpread { get; set; }
        public double? colourDifferenceBest { get; set; }
        public string? colourDifferenceBestOracle { get; set; }
        public double? colourDifferenceReferenceSpread { get; set; }
        public string? perceptualStatus { get; set; }
        // Font-aware verdict (#2189 phase 2): every character is judged by glyph placement and text
        // colour inside mutool's cells; those in fonts the page does not embed are also masked out
        // of the ink and colour measures. FONT_SUBSTITUTION = flagged above only because of the font.
        public int? glyphCells { get; set; }
        public int? substituteFontGlyphs { get; set; }
        public double? maskedInkDifferenceBest { get; set; }
        public double? maskedInkDifferenceReferenceSpread { get; set; }
        public double? maskedColourDifferenceBest { get; set; }
        public double? maskedColourDifferenceReferenceSpread { get; set; }
        public double? glyphPlacementBest { get; set; }
        public double? glyphPlacementReferenceSpread { get; set; }
        public int? glyphPlacementDifferingBest { get; set; }
        public double? textColourBest { get; set; }
        public double? textColourReferenceSpread { get; set; }
        public int? textColourDifferingBest { get; set; }
        public string? fontAwareStatus { get; set; }
        public bool? referenceCenterAgreement { get; set; }
        public double? exciseReferenceCenterScore { get; set; }
        public double? oracleMinCenterScore { get; set; }
        public double? oracleMeanCenterScore { get; set; }
        public double? oracleMaxCenterScore { get; set; }
        public int? exciseReferenceCenterRank { get; set; }
        public IReadOnlyList<CorpusVisualVectorPair>? visualVectorPairs { get; set; }
        public IReadOnlyList<CorpusVisualCenterScore>? visualCenterScores { get; set; }
        public long? elapsedMs { get; set; }
        public long? pdfElapsedMs { get; set; }
        public long? renderMs { get; set; }
        public int? effectiveDpi { get; set; }
        public long? mutoolMs { get; set; }
        public long? cairoMs { get; set; }
        public long? ghostscriptMs { get; set; }
        public long? pdfboxMs { get; set; }
        public long? pdfiumMs { get; set; }
        public long? appleMs { get; set; }
        public bool? exciseCacheHit { get; set; }
        public bool? mutoolCacheHit { get; set; }
        public bool? cairoCacheHit { get; set; }
        public bool? ghostscriptCacheHit { get; set; }
        public bool? pdfboxCacheHit { get; set; }
        public bool? pdfiumCacheHit { get; set; }
        public bool? appleCacheHit { get; set; }
        public long? exciseCachedRenderMs { get; set; }
        public long? mutoolCachedRenderMs { get; set; }
        public long? cairoCachedRenderMs { get; set; }
        public long? ghostscriptCachedRenderMs { get; set; }
        public long? pdfboxCachedRenderMs { get; set; }
        public long? pdfiumCachedRenderMs { get; set; }
        public long? appleCachedRenderMs { get; set; }
        public string? exciseCachedStatus { get; set; }
        public string? mutoolCachedStatus { get; set; }
        public string? cairoCachedStatus { get; set; }
        public string? ghostscriptCachedStatus { get; set; }
        public string? pdfboxCachedStatus { get; set; }
        public string? pdfiumCachedStatus { get; set; }
        public string? appleCachedStatus { get; set; }
        public string? exciseCachedError { get; set; }
        public string? mutoolCachedError { get; set; }
        public string? cairoCachedError { get; set; }
        public string? ghostscriptCachedError { get; set; }
        public string? pdfboxCachedError { get; set; }
        public string? pdfiumCachedError { get; set; }
        public string? appleCachedError { get; set; }
        public string? mutoolStatus { get; set; }
        public string? cairoStatus { get; set; }
        public string? ghostscriptStatus { get; set; }
        public string? pdfboxStatus { get; set; }
        public string? pdfiumStatus { get; set; }
        public string? appleStatus { get; set; }
        public string? mutoolError { get; set; }
        public string? cairoError { get; set; }
        public string? ghostscriptError { get; set; }
        public string? pdfboxError { get; set; }
        public string? pdfiumError { get; set; }
        public string? appleError { get; set; }
        public long? timeoutMs { get; set; }
        // The failure classification excise assigned to itself before the
        // oracles were asked (#907). Set only when corroboration rewrote
        // `status`, so the reason a page was refused is never lost.
        public string? refusedAs { get; set; }
        public string? refusalCorroboration { get; set; }
        public string? diagnostic { get; set; }
        public string? errorPhase { get; set; }
        public string? errorType { get; set; }
        public string? errorMessage { get; set; }
    }

    internal sealed class CorpusVisualVectorPair
    {
        public string a { get; set; } = "";
        public string b { get; set; } = "";
        public double diffFraction { get; set; }
        public double mae { get; set; }
        public double rmse { get; set; }
        public int maxChannelDelta { get; set; }
        public double meanDiffLuminance { get; set; }
        public double meanDiffChroma { get; set; }
        public double darkPixelBalance { get; set; }
        public double diffBoundsAreaFraction { get; set; }
        public double score { get; set; }
    }

    internal sealed class CorpusVisualCenterScore
    {
        public string name { get; set; } = "";
        public double score { get; set; }
    }

    private readonly record struct CorpusVisualVectorMetrics(
        double diffFraction,
        double mae,
        double rmse,
        int maxChannelDelta,
        double meanDiffLuminance,
        double meanDiffChroma,
        double darkPixelBalance,
        double diffBoundsAreaFraction,
        double score);
}
