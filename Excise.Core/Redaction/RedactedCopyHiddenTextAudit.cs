namespace Excise.Core.Redaction;

/// <summary>Hidden-text findings that remain on a redacted copy.</summary>
internal static class RedactedCopyHiddenTextAudit
{
    internal static void Run(RedactedCopySafetyWork work)
    {
        work.HiddenTextFindingCount = 0;
        if (!work.Options.RunHiddenTextAudit)
        {
            work.HiddenTextStatus = RedactedContentVerificationStatus.NotChecked;
            return;
        }

        try
        {
            work.HiddenTextFindingCount = HiddenTextDetector
                .Scan(work.Document, includeVisibleFailedRedactions: true)
                .Count;
            if (work.HiddenTextFindingCount > 0)
            {
                work.Warnings.Add(
                    $"{work.HiddenTextFindingCount} structurally hidden text finding(s) remain for manual review.");
                work.HiddenTextStatus = RedactedContentVerificationStatus.Warning;
                return;
            }

            work.HiddenTextStatus = RedactedContentVerificationStatus.Verified;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            work.AddFailure(
                RedactedCopySafetyFailureStage.HiddenTextAudit,
                "Hidden-text audit could not be completed.");
            work.HiddenTextStatus = RedactedContentVerificationStatus.Warning;
        }
    }
}
