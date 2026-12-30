using System.Linq;
using Excise.Core.Document;

namespace Excise.Redaction;

/// <summary>
/// The output-profile removals a redacted-copy report names, including what
/// the earlier engine pass already recorded on the ledger (#1586).
/// </summary>
internal static class RedactedCopyProfileSafety
{
    internal static void Apply(RedactedCopySafetyWork work)
    {
        // #1586: the profile's non-metadata removals. The engine pass already
        // did this, so every call here is a no-op on a document that went
        // through it — which is the point: the rows let the safety report say
        // what a redacted copy no longer contains, and the area path had no
        // other way to say it.
        var profileRefusals = new List<CarrierResult>();
        work.ProfileRemovals = RedactionFeatureStripper.Apply(work.Document, work.Redaction, profileRefusals).ToList();
        if (RedactionFeatureStripper.RemoveVoidedSignatures(work.Document, work.Redaction, profileRefusals) is { } signatures)
            work.ProfileRemovals.Add(signatures);
        foreach (var row in profileRefusals)
            work.Warnings.Add($"Carrier {row.Carrier}: {row.RefusedReason}");
    }

    internal static void RecordEngineRemovals(RedactedCopySafetyWork work)
    {
        var document = work.Document;
        // #1905: the decorations sized to a redacted text selection went with it.
        if (document.RedactionLedger.DecorationsRemoved > 0)
            work.ProfileRemovals = work.ProfileRemovals
                .Append(PdfDocumentRedactionExtensions.DecorationRemovalRow(document.RedactionLedger.DecorationsRemoved))
                .ToList();

        if (document.RedactionLedger.DrawingsRemoved > 0)
            work.ProfileRemovals = work.ProfileRemovals
                .Append(PdfPageRedactionExtensions.DrawingRemovalRow(document.RedactionLedger.DrawingsRemoved))
                .ToList();

        // #2142: an area redaction that dropped an image whole removed more than the area.
        if (document.RedactionLedger.ImagesDroppedWhole > 0)
            work.ProfileRemovals = work.ProfileRemovals
                .Append(RedactionReport.WholeImageRemovalRow(document.RedactionLedger.ImagesDroppedWhole))
                .ToList();
    }

    internal static void MergeReviewedRemovals(RedactedCopySafetyWork work)
    {
        if (work.Reviewed.Count > 0)
            work.ProfileRemovals = work.ProfileRemovals.Concat(work.Reviewed.SelectMany(RemovalsOf))
                .GroupBy(r => (r.Feature, r.Detail)).Select(g => g.First() with { Count = g.Sum(r => r.Count) }).ToList();
    }

    internal static void WarnIfMaximum(RedactedCopySafetyWork work)
    {
        // #1586: Maximum destroys the document's accessibility and
        // interactivity, and the issue requires the report to SAY so. A warning,
        // not a quiet field: the user chose a destructive profile and the copy
        // they are about to ship will not read correctly to a screen reader,
        // will not submit, and has no bookmarks, links or comments.
        if (!RedactionFeatureStripper.DestroysAccessibility(work.Redaction))
            return;
        work.Warnings.Add(
            Messages.MaximumProfileThisCopyIsNO);
    }

    private static IEnumerable<RedactedFeatureRemoval> RemovalsOf(ReviewedTermOutcome outcome) =>
        outcome.Report.ImagesDroppedWhole > 0
            ? outcome.Report.Removals.Append(RedactionReport.WholeImageRemovalRow(outcome.Report.ImagesDroppedWhole))
            : outcome.Report.Removals;
}
