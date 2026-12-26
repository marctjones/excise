using System.Linq;
using Excise.Core.Document;

namespace Excise.Core.Redaction;

/// <summary>
/// Inspect and, when requested, scrub /Info and XMP on a redacted copy.
/// A PDF/A identification that arrived with the file is kept (#1507).
/// </summary>
internal static class RedactedCopyMetadataSafety
{
    private static readonly string[] InfoKeysToScrub =
    [
        "Title",
        "Author",
        "Subject",
        "Keywords",
        "Creator",
        "Producer",
        "CreationDate",
        "ModDate",
        "Trapped"
    ];

    internal static void Inspect(RedactedCopySafetyWork work)
    {
        var options = work.Options;
        work.InfoFieldsBefore = options.ScrubMetadata
            ? CountScrubbableInfoFields(work.Document)
            : 0;
        work.HadXmpMetadata = options.ScrubMetadata && HasXmpMetadata(work);
    }

    internal static void Scrub(RedactedCopySafetyWork work)
    {
        if (!work.Options.ScrubMetadata)
            return;
        try
        {
            // #1507: the same wholesale strip, except that a document which
            // arrived identifying itself as PDF/A keeps that identification.
            // Without this the GUI's redacted-copy flow undid the fix at the
            // engine level — RedactArea preserves the identification and
            // this pass, which runs after it and is on by default, deleted
            // the packet again. Every text carrier still goes; what survives
            // is at most pdfaid part/conformance/rev — and the report says
            // so, because "XMP metadata removed" would then overstate what
            // this pass did.
            work.PdfAIdentificationPreserved =
                work.Document.ScrubMetadataPreservingPdfAIdentity(scrubAttachments: false);
            work.MetadataScrubbed = true;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            work.AddFailure(
                RedactedCopySafetyFailureStage.MetadataScrub,
                "Metadata scrub could not be completed.");
        }
    }

    private static int CountScrubbableInfoFields(PdfDocument document) =>
        document.Info == null
            ? 0
            : InfoKeysToScrub.Count(key => document.Info.ContainsKey(key));

    private static bool HasXmpMetadata(RedactedCopySafetyWork work)
    {
        try
        {
            return work.Document.GetXmpMetadata() != null;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            work.AddFailure(
                RedactedCopySafetyFailureStage.MetadataInspection,
                "XMP metadata could not be inspected before scrub.");
            return false;
        }
    }
}
