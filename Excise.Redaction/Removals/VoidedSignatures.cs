using System.Collections.Generic;
using System.Linq;
using Excise.Annotations;
using Excise.Core.Document;
using Excise.Core.Document.Signing;
using Excise.Objects.Primitives;

namespace Excise.Redaction.Removals;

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
    /// <summary>
    /// The certificate signatures that Standard takes out; Maximum's flatten has its own rows. After what the
    /// boxes show was searched, and before the certificates are, so that neither is reported wrongly.
    /// </summary>
    internal static RedactedFeatureRemoval? RemoveUnder(
        PdfDocument document, RedactionOptions options, ICollection<CarrierResult> refusals) =>
        options.RemoveVoidedCertification && !options.FlattenInteractiveContent
        && Remove(document, keepsBoxes: true, refusals) is > 0 and var count
            ? new RedactedFeatureRemoval("certificate signature(s)", count,
                "they do not match a redacted copy; the original keeps them")
            : null;

    /// <summary>Remove them, with their boxes unless the form stays to be signed again. Returns how many there were.</summary>
    /// <param name="keepsBoxes">Keep each signature field, empty.</param>
    /// <param name="refusals">Gets what the file still reaches.</param>
    internal static int Remove(PdfDocument document, bool keepsBoxes, ICollection<CarrierResult> refusals)
    {
        var signed = FieldTree.Walk(document)
            .Where(f => f.Field.GetOptional("V") != null && SignedFieldDetector.IsSignatureField(document, f.Field))
            .Select(f => f.Field).ToList();
        var dictionaries = SignatureDictionaries.All(document).Count;
        // The certificates and answers kept to check signatures name the signers too, and can outlive them.
        if (signed.Count == 0 && dictionaries == 0 && !document.Catalog.ContainsKey("DSS"))
            return 0;

        var boxes = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        foreach (var field in signed)
        {
            field.Remove("V");
            boxes.UnionWith(FieldTree.Boxes(document.Resolve, field));
        }
        foreach (var box in boxes)
            box.Remove("AP");
        SignatureDictionaryRemover.RemoveSignatures(document, dictionaries > 0, refusals);
        document.Catalog.Remove("Legal");
        if (document.Catalog.ResolveDictionary(document, "AcroForm") is { } form && form.Remove("SigFlags")
            && document.Catalog.GetOptional("AcroForm") is PdfDictionary)
            document.Catalog["AcroForm"] = form;   // a direct form: mark the catalog that holds it modified

        foreach (var page in RedactionObjectGraph.SafePages(document))
        {
            if (!keepsBoxes)
                PageAnnotations.Remove(document, page, boxes.Contains);
            else if (boxes.Count > 0)
                page.InvalidateTextExtractionCache();   // what a box showed is text of the page (#669)
        }
        return System.Math.Max(signed.Count, dictionaries);
    }
}
