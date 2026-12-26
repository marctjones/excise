namespace Excise.Core.Redaction;

/// <summary>
/// Warnings the engine recorded on the redaction ledger that the safety
/// report must surface, because a report nobody receives is not one.
/// </summary>
internal static class RedactedCopyLedgerWarnings
{
    internal static void Collect(RedactedCopySafetyWork work)
    {
        var document = work.Document;
        // #1586: an /Alt or /ActualText describing an image an AREA redaction
        // blacked out, with no /MCID link and no removed text to match on, so
        // NEITHER structure-tree pass could check it. Read off the ledger
        // because the GUI calls the void RedactArea overload and drops the
        // engine's report — see PdfDocumentRedactionLedger. Standard keeps the
        // carrier and REPORTS it; a report nobody receives is not one.
        var uncheckableAlt = document.RedactionLedger.UncheckableAlternateText;
        if (uncheckableAlt > 0)
        {
            work.Warnings.Add(
                $"Carrier structure-tree /Alt: {uncheckableAlt} alternate-text element(s) " +
                "have no link to the content they describe, so they could NOT be " +
                "checked — read them before sharing this copy, or use the maximum output " +
                "profile to drop them.");
        }

        // #1751: a width-closing policy that could not close a line says so.
        foreach (var note in document.RedactionLedger.WidthNotes)
            work.Warnings.Add($"{RedactionNoteSummary.WidthNotePrefix}{note}.");

        // #2045: an annotation a redaction removed that the object graph still reaches.
        foreach (var row in document.RedactionLedger.AnnotationCutRefusals)
            work.Warnings.Add($"Carrier {row.Carrier}: {row.RefusedReason}");

        // #2066: a font the area redaction could not take the removed characters out of.
        foreach (var row in document.RedactionLedger.FontScrubRefusals)
            work.Warnings.Add($"Carrier {row.Carrier}: {row.RefusedReason}");

        // #2656: the original of a redacted picture, form or XFA packet that something else still uses.
        foreach (var row in RetainedOriginals.Report(document, document.RedactionLedger.Originals))
            work.Warnings.Add($"Carrier {row.Carrier}: {row.RefusedReason}");
    }
}
