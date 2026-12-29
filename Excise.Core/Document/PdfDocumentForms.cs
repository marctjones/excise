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
    /// <remarks>
    /// The form is kept until something it was read from changes (#2889): every page asks for it when its
    /// text or its fields are read, and reading it walks all fields and the annotations of all pages.
    /// </remarks>
    internal static PdfAcroForm? GetAcroForm(PdfDocument document)
    {
        var acroFormObj = document.Catalog.GetOptional("AcroForm");
        if (acroFormObj == null)
            return null;

        if (document.Resolve(acroFormObj) is not PdfDictionary acroFormDict)
            return null;

        if (document.AcroFormMemo is { } memo && memo.IsCurrent(acroFormDict))
            return memo.Form;

        var reads = new FormReads(document);
        var form = PdfAcroFormParser.Parse(document, acroFormDict, reads);
        document.AcroFormMemo = new AcroFormMemo(form, acroFormDict, reads);
        return form;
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
