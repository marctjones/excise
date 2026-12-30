using Excise.Core.Document;
using Excise.Core.Xfa;

namespace Excise.Core.Redaction;

/// <summary>Takes the XFA form out of a document that is being redacted.</summary>
internal static class XfaFormRedaction
{
    /// <summary>
    /// The redaction rule for XFA documents, run by the engine at the start of every redaction
    /// (<c>RedactArea</c>/<c>RedactAreas</c> and their report variants, <c>RedactText</c>), before
    /// anything reads or rewrites page content. Two steps, in this order:
    /// <list type="number">
    /// <item>Decision 17 (#2028, moved into the engine by #2037): the AcroForm widgets the layout
    /// generated are baked into their pages and removed with their fields
    /// (<see cref="FlattenGeneratedFields"/>). This runs FIRST, so the stamped appearance glyphs
    /// are ordinary page content that the glyph-level pipeline then removes; a flatten after the
    /// removal would put the value back. It runs whether or not <c>/XFA</c> is still present: a
    /// laid-out copy whose XFA was removed still carries the widgets. On a document with no
    /// generated widget it reads one <c>/PieceInfo</c> entry per page and writes nothing.</item>
    /// <item>Decision 5: the XFA packet goes, whatever the caller's carrier scope.</item>
    /// </list>
    /// Returns the carrier-row texts, flatten first, empty when neither step applied. Each row is
    /// also recorded on the document's redaction ledger for reports that run afterwards.
    /// </summary>
    /// <remarks>
    /// <para>#1547 phase 2 applied decision 5 to forms excise laid out itself. #1574
    /// extends it to every document with <c>/AcroForm /XFA</c>: a static XFA
    /// form restates each field value in its <c>datasets</c> packet, Acrobat
    /// merges those values back onto the page when it opens the file, and an
    /// area redaction has no term to scrub them by. A static form keeps its
    /// AcroForm fields, which every non-XFA viewer already uses, so what is
    /// lost is the XFA behaviour (scripts, dynamic layout) in Acrobat.</para>
    /// </remarks>
    internal static IReadOnlyList<string> Remove(PdfDocument document)
    {
        var rows = new List<string>(2);
        if (PdfXfaLayout.HasXfaEntry(document) || document.Pages.Any(p => PdfXfaLayout.GeneratedXfaWidgets(p).Count > 0))
            document.RedactionLedger.RestatedXfaValues.AddRange(RestatedFieldValues.Read(document));
        if (FlattenGeneratedFields(document) is { } flattened)
            rows.Add(flattened);
        // A guess at a removed value can be checked against the hash, and area redaction keeps /PieceInfo.
        if (XfaWidgetWriter.RemoveDatasetsHash(document))
        {
            const string hashRow = "hash of the XFA form data (removed)";
            document.RedactionLedger.RecordXfaRemoval(hashRow);
            rows.Add(hashRow);
        }

        if (!PdfXfaLayout.HasXfaEntry(document))
            return rows;

        var kind = document.HasXfaLayoutPages()
            ? "the form excise laid out into these pages"
            : document.DetectXfaForm() == PdfXfaFormKind.Static
                ? "static XFA form; the AcroForm fields remain"
                : "dynamic XFA form excise did not lay out; only the pages already in the file remain";
        if (!document.RemoveXfaForm())
            return rows;

        var row = $"/XFA ({kind}; removed whole)";
        // The layout it filled is gone, and the session holds every value of it.
        document.XfaFillSession = null;
        document.RedactionLedger.RecordXfaRemoval(row);
        rows.Add(row);
        return rows;
    }

    /// <summary><see cref="PdfXfaLayout.FlattenGeneratedXfaFields"/>, with its row in the document's ledger.</summary>
    internal static string? FlattenGeneratedFields(PdfDocument document)
    {
        var row = PdfXfaLayout.FlattenGeneratedXfaFields(document);
        if (row != null)
            document.RedactionLedger.RecordXfaRemoval(row);
        return row;
    }
}
