using Excise.Core.Document;
using Excise.Objects;
using Excise.Objects.Localization;
using Excise.Redaction.Carriers;

namespace Excise.Redaction.CopyCheck;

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
        var outcomes = new List<CarrierScrubOutcome>();
        try
        {
            foreach (var group in work.TermGroups)
            {
                var outcome = PdfDocumentSanitizer.ScrubTerms(
                    document, group.Terms, group.Rules, redaction.Carriers, redaction.CarrierPolicy);
                outcomes.Add(outcome);

                // #1169: a carrier the user set to ReportOnly still holds the
                // term, and a refused mode did nothing at all. Both are the
                // user's decision to make and neither may pass silently — the
                // whole point of the option is that the human is told.
                foreach (var row in outcome.NeedingAttention)
                {
                    work.Warnings.Add(row.RefusedReason != null
                        ? MessageText.Format(Messages.CarrierTheRedactedTextWasNOT, row.Carrier, row.RefusedReason)
                        : MessageText.Format(Messages.CarrierSetToAndItCONTAINS, row.Carrier, row.Mode));
                }
            }
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            work.AddFailure(
                RedactedCopySafetyFailureStage.RequestedTermScrub,
                Messages.RequestedTextCouldNotBeScrubbed);
        }
        finally
        {
            work.ProfileRemovals = [.. work.ProfileRemovals, .. WholeValueRows.Of(outcomes)];
            document.RedactionLedger.Kept = null;
        }
    }
}
