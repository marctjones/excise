namespace Excise.Core.Redaction;

/// <summary>
/// Surgical carrier scrub of the terms the caller named or captured, after
/// the profile strip and metadata pass (#916/#943).
/// </summary>
internal static class RedactedCopyRequestedTermScrub
{
    internal static void Run(RedactedCopySafetyWork work)
    {
        // Area redaction itself only has geometry, but interactive workflows
        // can capture the selected text before deleting it. Use only those
        // explicit terms for surgical positionless-carrier cleanup (#916/#943).
        if (!work.Options.ScrubRequestedTerms || work.Terms.Length == 0)
            return;

        var document = work.Document;
        var redaction = work.Redaction;
        document.RedactionLedger.Kept = work.Request.Reviewed?.AllKept();
        try
        {
            foreach (var group in work.TermGroups)
            {
                var outcome = PdfDocumentSanitizer.ScrubTerms(
                    document, group.Terms, caseSensitive: false, redaction.Carriers, redaction.CarrierPolicy,
                    redaction.WholeWord, group.Separators);

                // #1169: a carrier the user set to ReportOnly still holds the
                // term, and a refused mode did nothing at all. Both are the
                // user's decision to make and neither may pass silently — the
                // whole point of the option is that the human is told.
                foreach (var row in outcome.NeedingAttention)
                {
                    work.Warnings.Add(row.RefusedReason != null
                        ? $"Carrier {row.Carrier}: {row.RefusedReason} — the redacted text was NOT removed from it."
                        : $"Carrier {row.Carrier}: set to {row.Mode} and it CONTAINS the redacted text — " +
                          "left unchanged on purpose; review it before sharing this copy.");
                }
            }
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            work.AddFailure(
                RedactedCopySafetyFailureStage.RequestedTermScrub,
                "Requested text could not be scrubbed from every document carrier.");
        }
        finally
        {
            document.RedactionLedger.Kept = null;
        }
    }
}
