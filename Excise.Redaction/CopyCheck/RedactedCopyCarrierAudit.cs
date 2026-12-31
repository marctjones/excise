namespace Excise.Redaction.CopyCheck;

/// <summary>
/// Carrier audit of a redacted copy, after any surgical scrub so it reports
/// what survived (#1188).
/// </summary>
internal static class RedactedCopyCarrierAudit
{
    internal static void Run(RedactedCopySafetyWork work)
    {
        if (!work.Options.RunCarrierAudit)
            return;
        var carrierAudit = RedactionCarrierAudit.Inspect(
            work.Document, work.AllTerms, work.TermRules, work.Request.Reviewed?.AllKept());
        if (carrierAudit.HasUnexaminedCarriers)
            work.Warnings.AddRange(carrierAudit.Describe());
    }
}
