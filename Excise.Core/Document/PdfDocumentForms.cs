using Excise.Core.Primitives;

namespace Excise.Core.Document;

/// <summary>
/// AcroForm lookup, NeedAppearances, and flatten. The form tree itself is
/// <see cref="PdfAcroForm"/>; flattening is <see cref="AcroFormFlattener"/>.
/// <see cref="PdfDocument"/> keeps the public names callers already use.
/// </summary>
internal static class PdfDocumentForms
{
    /// <summary>
    /// Get the document's interactive form (AcroForm), if present.
    /// Returns null if the document has no AcroForm.
    /// PDF spec §12.7.
    /// </summary>
    internal static PdfAcroForm? GetAcroForm(PdfDocument document)
    {
        var acroFormObj = document.Catalog.GetOptional("AcroForm");
        if (acroFormObj == null)
            return null;

        if (document.Resolve(acroFormObj) is not PdfDictionary acroFormDict)
            return null;

        return PdfAcroFormParser.Parse(document, acroFormDict);
    }

    /// <summary>
    /// Mark the AcroForm dictionary as requiring appearance stream regeneration
    /// (sets /NeedAppearances true). Called automatically by
    /// <see cref="PdfField.SetValue(string?)"/>; expose for callers that mutate
    /// field dictionaries directly.
    /// No-op if the document has no AcroForm.
    /// </summary>
    internal static void SetAcroFormNeedAppearances(PdfDocument document)
    {
        var acroFormObj = document.Catalog.GetOptional("AcroForm");
        if (acroFormObj == null) return;
        if (document.Resolve(acroFormObj) is not PdfDictionary acroFormDict) return;
        acroFormDict.SetBool("NeedAppearances", true);
    }
}
