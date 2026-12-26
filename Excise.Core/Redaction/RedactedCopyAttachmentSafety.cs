using System.Linq;
using Excise.Core.Document;

namespace Excise.Core.Redaction;

/// <summary>
/// Attachment decisions for a redacted copy: refuse a portfolio before any
/// mutation, inspect kept files, remove files the copy does not keep, and
/// reconcile what is still there after the term scrub (#1572).
/// </summary>
internal static class RedactedCopyAttachmentSafety
{
    /// <summary>
    /// #1572: the attachment decisions that can REFUSE run before anything
    /// below mutates the document, for the same reason as #1430.
    /// Removal refuses a portfolio; keeping redacts each kept file with
    /// the captured/requested terms, and refuses a nested PDF it cannot
    /// redact.
    /// </summary>
    internal static void RefuseOrInspectKept(RedactedCopySafetyWork work)
    {
        var document = work.Document;
        var redaction = work.Redaction;
        if (!redaction.KeepAttachments)
        {
            Excise.Core.Document.PdfAttachmentGraph.ThrowIfPortfolio(document);
        }
        else if (work.Options.InspectKeptAttachments && document.RedactionLedger.KeptAttachments == null)
        {
            // One pass: it reports every kept file, checked or not. With captured
            // text in the request its names are read with separators left out
            // (#2246); no caller sends captured text and typed terms together.
            work.KeptAttachments = AttachmentCarrierScrubber.RedactKept(
                document, work.AllTerms, caseSensitive: false, redaction.WholeWord,
                work.CapturedTerms.Length > 0 ? redaction.Separators.IgnoringSeparators : redaction.Separators, depth: 0,
                (nested, term) => nested.RedactText(term, redaction));
        }
    }

    /// <summary>
    /// #1572: whatever an earlier area pass removed is on the ledger, and is
    /// reported whatever this copy's own attachment choice is — a removal
    /// the caller did not expect must still be named.
    /// </summary>
    internal static void RemoveIfRequested(RedactedCopySafetyWork work)
    {
        var document = work.Document;
        work.RemovedAttachments.AddRange(document.RedactionLedger.RemovedAttachments);
        if (work.Redaction.KeepAttachments)
            return;

        try
        {
            work.RemovedAttachments.AddRange(Excise.Core.Document.PdfAttachmentGraph.RemoveAll(document));
            work.AttachmentsScrubbed = true;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            work.AddFailure(
                RedactedCopySafetyFailureStage.AttachmentScrub,
                "Embedded-file scrub could not be completed.");
        }
    }

    /// <summary>
    /// #2655: one the removal could not take out of the file.
    /// #1572: kept attachments — reconciled after the term scrub, which
    /// drops a file whose name or description holds a term. A kept file
    /// that is still there and unchecked or unclean must not pass silently.
    /// </summary>
    internal static void Reconcile(RedactedCopySafetyWork work)
    {
        var document = work.Document;
        foreach (var file in work.RemovedAttachments.Where(f => !f.IsClean).Distinct())
            work.Warnings.Add($"Attachment {file}.");

        IReadOnlyList<AttachmentRedactionResult> attachmentResults = work.RemovedAttachments;
        if (document.RedactionLedger.KeptAttachments is { } already)
        {
            attachmentResults = work.RemovedAttachments.Concat(already).ToList();
            foreach (var file in already.Where(k => !k.IsClean))
                work.Warnings.Add($"Kept attachment {file}.");
        }
        else if (work.KeptAttachments != null)
        {
            var kept = AttachmentCarrierScrubber.Reconcile(document, work.KeptAttachments);
            document.RedactionLedger.RecordKeptAttachments(kept);
            attachmentResults = work.RemovedAttachments.Concat(kept).ToList();
            foreach (var file in kept.Where(k => !k.IsClean))
                work.Warnings.Add($"Kept attachment {file}.");
        }

        work.AttachmentResults = attachmentResults;
    }
}
