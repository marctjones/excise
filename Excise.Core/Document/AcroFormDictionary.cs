using Excise.Core.Graphics;
using Excise.Objects.Primitives;

namespace Excise.Core.Document;

/// <summary>The document's <c>/AcroForm</c> dictionary and the fonts in it, made when they are missing (ISO 32000-2 §12.7.3).</summary>
internal static class AcroFormDictionary
{
    /// <summary>
    /// Add the base-14 Helvetica <c>/Helv</c> entry to <c>/DR/Font</c> — only
    /// called when a <c>/DA</c> string names it: a field's, or a FreeText
    /// annotation's (§12.5.6.6 resolves its /DA font in /DR too, #2504).
    /// </summary>
    internal static void EnsureHelvResource(PdfDocument document)
    {
        var fonts = EnsureDrFonts(document, EnsureAcroForm(document));
        if (fonts.ContainsKey("Helv")) return;

        var helv = PdfFont.Helvetica(1).CreateFontDictionary();
        PdfAUpkeep.FontAdded(document, helv);
        fonts["Helv"] = helv;
    }

    /// <summary>
    /// Get-or-create /Catalog/AcroForm together with its <c>/DR/Font</c>
    /// resource dictionary. The fonts a <c>/DA</c> names are added by
    /// <see cref="DefaultAppearance"/>, not here.
    /// </summary>
    internal static PdfDictionary EnsureAcroForm(PdfDocument document)
    {
        var catalog = document.Catalog;
        var existingObj = catalog.GetOptional("AcroForm");
        PdfDictionary acroForm;
        if (existingObj != null && document.Resolve(existingObj) is PdfDictionary existing)
        {
            acroForm = existing;
        }
        else
        {
            acroForm = new PdfDictionary();
            catalog["AcroForm"] = acroForm;
        }

        // /Fields is required (§12.7.3 Table 224), even when only a FreeText's /DA needed the form.
        if (acroForm.GetOptional("Fields") == null)
            acroForm["Fields"] = new PdfArray();

        // /DR (default resources) — the font dictionary exists even when empty;
        // the fonts /DA strings name are registered on demand.
        EnsureDrFonts(document, acroForm);

        return acroForm;
    }

    /// <summary>Get-or-create the AcroForm <c>/DR/Font</c> dictionary.</summary>
    internal static PdfDictionary EnsureDrFonts(PdfDocument document, PdfDictionary acroForm)
    {
        var drObj = acroForm.GetOptional("DR");
        PdfDictionary dr;
        if (drObj != null && document.Resolve(drObj) is PdfDictionary existingDr)
        {
            dr = existingDr;
        }
        else
        {
            dr = new PdfDictionary();
            acroForm["DR"] = dr;
        }

        var fontObj = dr.GetOptional("Font");
        if (fontObj != null && document.Resolve(fontObj) is PdfDictionary existingFonts)
            return existingFonts;

        var fonts = new PdfDictionary();
        dr["Font"] = fonts;
        return fonts;
    }
}
