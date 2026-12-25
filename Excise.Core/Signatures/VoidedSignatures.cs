using System.Collections.Generic;
using System.Linq;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Redaction;

namespace Excise.Core.Signatures;

/// <summary>
/// Takes every certificate signature out of a copy that is written anew: redacted, cleaned or flattened.
/// It covers bytes the copy no longer has, so other readers would call the copy tampered with, and it
/// would keep the signer's name and certificates.
/// </summary>
/// <remarks>
/// The box goes blank, since what it shows says that somebody signed this file. The original keeps the
/// proof. A form's certification goes earlier, by <see cref="CertificationStripper"/>, which says so itself.
/// </remarks>
internal static class VoidedSignatures
{
    /// <summary>Remove them, with their boxes unless the form stays to be signed again. Returns how many there were.</summary>
    /// <param name="keepsBoxes">Keep each signature field, empty.</param>
    /// <param name="refusals">Gets what the file still reaches.</param>
    internal static int Remove(PdfDocument document, bool keepsBoxes, ICollection<CarrierResult> refusals)
    {
        var signed = SignedFieldDetector.Fields(document)
            .Where(f => f.Field.GetOptional("V") != null && SignedFieldDetector.IsSignatureField(document, f.Field))
            .Select(f => f.Field).ToList();
        var dictionaries = RedactionFeatureStripper.SignatureDictionaries(document).Count;
        // The certificates and answers kept to check signatures name the signers too, and can outlive them.
        if (signed.Count == 0 && dictionaries == 0 && !document.Catalog.ContainsKey("DSS"))
            return 0;

        var boxes = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        foreach (var field in signed)
        {
            field.Remove("V");
            boxes.UnionWith(CertificationStripper.Widgets(document, field));
        }
        foreach (var box in boxes)
            box.Remove("AP");
        RedactionFeatureStripper.RemoveSignatures(document, dictionaries > 0, refusals);
        document.Catalog.Remove("Legal");
        if (document.Resolve(document.Catalog.GetOptional("AcroForm") ?? PdfNull.Instance) is PdfDictionary form && form.Remove("SigFlags")
            && document.Catalog.GetOptional("AcroForm") is PdfDictionary)
            document.Catalog["AcroForm"] = form;   // a direct form: mark the catalog that holds it modified

        for (var number = 1; number <= document.PageCount; number++)
        {
            PdfPage page;
            try { page = document.GetPage(number); }
            catch (System.Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { continue; }
            if (document.Resolve(page.Dictionary.GetOptional("Annots") ?? PdfNull.Instance) is not PdfArray annotations
                || !annotations.Any(IsBox))
                continue;
            if (!keepsBoxes)
                page.Dictionary["Annots"] = new PdfArray(annotations.Where(a => !IsBox(a)).ToArray());
            // What a box shows is text of the page (#669).
            page.InvalidateTextExtractionCache();
        }
        return System.Math.Max(signed.Count, dictionaries);

        bool IsBox(PdfObject annotation) => document.Resolve(annotation) is PdfDictionary box && boxes.Contains(box);
    }
}
