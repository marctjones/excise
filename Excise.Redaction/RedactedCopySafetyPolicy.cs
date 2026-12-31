using Excise.Core.Document;
using Excise.Redaction.CopyCheck;

namespace Excise.Redaction;

/// <summary>
/// Applies delivery-neutral scrub and audit policy to an already-redacted
/// document. The caller still owns saving, encryption, presentation, and exit
/// behavior.
/// </summary>
/// <remarks>
/// Each safety stage has its own owner. This type only orders those stages.
/// </remarks>
public static class RedactedCopySafetyPolicy
{
    /// <summary>Prefix of the note a redaction of a file repaired on open carries (#2276).</summary>
    public const string SourceRepairedNotePrefix = RedactedCopyTermSetup.SourceRepairedNotePrefix;

    /// <summary>Evaluate and, where requested, scrub an in-memory document.</summary>
    public static RedactedCopySafetyReport Evaluate(
        PdfDocument document,
        RedactedCopySafetyRequest request)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.RedactionAreas);
        ArgumentNullException.ThrowIfNull(request.RequestedTerms);
        ArgumentNullException.ThrowIfNull(request.Redaction);
        ArgumentNullException.ThrowIfNull(request.Options);

        var work = new RedactedCopySafetyWork { Document = document, Request = request };

        // #1430 — FIRST, before anything below mutates the document.
        //
        // Ordering is the whole point, not a style choice: Evaluate scrubs
        // metadata and embedded files in place. A refusal raised after that
        // would have already destroyed the /Info dictionary and the
        // attachments of a document we are declining to process — "refused"
        // and "modified anyway" at the same time. The product policy
        // (redactionReviewDrafts.safeRedactedCopy) says refuse RATHER THAN
        // silently applying or deleting the marks, so nothing may have
        // happened to the document when we do.
        RedactedCopyUnresolvedMarks.RefuseIfPresent(work);

        RedactedCopyTermSetup.Collect(work);
        RedactedCopyAttachmentSafety.RefuseOrInspectKept(work);
        RedactedCopyProfileSafety.Apply(work);
        RedactedCopyMetadataSafety.Inspect(work);
        RedactedCopyMetadataSafety.Scrub(work);
        RedactedCopyAttachmentSafety.RemoveIfRequested(work);
        RedactedCopyRequestedTermScrub.Run(work);
        RedactedCopyAttachmentSafety.Reconcile(work);
        RedactedCopyLedgerWarnings.Collect(work);
        RedactedCopyProfileSafety.RecordEngineRemovals(work);
        RedactedCopyCarrierAudit.Run(work);
        RedactedCopyContentVerification.Run(work);
        RedactedCopyWholeFileCheck.Run(work);
        RedactedCopyProfileSafety.MergeReviewedRemovals(work);
        RedactedCopyHiddenTextAudit.Run(work);
        RedactedCopyRasterAudit.Run(work);
        RedactedCopyProfileSafety.WarnIfMaximum(work);

        return work.ToReport();
    }
}
