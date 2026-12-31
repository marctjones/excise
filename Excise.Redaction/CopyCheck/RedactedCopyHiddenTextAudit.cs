using Excise.HiddenContent;
using Excise.Objects;
using Excise.Objects.Localization;

namespace Excise.Redaction.CopyCheck;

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
            var unreadFonts = new HashSet<(string Font, int Page)>();
            work.HiddenTextFindingCount = HiddenTextDetector.ScanRedacted(work.Document, unreadFonts).Count;
            foreach (var (font, page) in unreadFonts)
                work.Warnings.Add(MessageText.Format(Messages.HiddenTextFontUnread, font, page));
            if (work.HiddenTextFindingCount > 0)
            {
                work.Warnings.Add(
                    MessageText.Format(Messages.StructurallyHiddenTextFindingSRemain, work.HiddenTextFindingCount));
                work.HiddenTextStatus = RedactedContentVerificationStatus.Warning;
                return;
            }

            work.HiddenTextStatus = unreadFonts.Count > 0
                ? RedactedContentVerificationStatus.Warning : RedactedContentVerificationStatus.Verified;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            work.AddFailure(
                RedactedCopySafetyFailureStage.HiddenTextAudit,
                Messages.HiddenTextAuditCouldNotBe);
            work.HiddenTextStatus = RedactedContentVerificationStatus.Warning;
        }
    }
}
