using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Redaction.Carriers;

namespace Excise.Redaction.Removals;

/// <summary>
/// Maximum flatten, then the signature dictionaries and the structure-tree
/// names of the form objects that flatten took off the pages. The stripper
/// orders this before the field-name strip; this owner keeps that sequence.
/// </summary>
internal static class RedactionFlattenStrip
{
    internal static int Apply(
        PdfDocument document,
        ICollection<CarrierResult> refusals,
        Action<string, int, string?> row,
        Func<List<PdfDictionary>> reachable)
    {
        // Before the name strip (#1857): the flatten removes /AcroForm, names and all.
        var (flattened, signatures, unpainted, formRemains) = MaximumInteractiveRemover.FlattenInteractive(document);
        row("interactive object(s) flattened into the page", flattened, null);
        row("signature field(s) removed", signatures,
            "a redacted copy cannot keep a valid signature; its appearance was not painted");
        row("form widget(s) removed without being painted", unpainted,
            "widgets the flattener could not paint, such as a widget outside /AcroForm");
        if (formRemains)
            refusals.Add(new CarrierResult("/AcroForm", false,
                "the form could not be flattened, so its field dictionaries and their values are still in the file"));
        var (signatureDictionaries, dss) = SignatureDictionaryRemover.RemoveSignatures(
            document, reachable().Any(d => SignatureDictionaries.Is(document, d)), refusals);
        row("signature dictionary(ies) removed", signatureDictionaries,
            "each named its signer; its /Perms entry (DocMDP, UR3) and every other reference to it went too");
        row("/DSS document security store", dss, "the certificates, OCSP responses and CRLs that name the signers");
        // #1881: after RemoveSignatures, whose walk reaches a signature through its widget.
        return formRemains ? 0 : StructureTreeObjectCut.CutFormObjects(document, reachable(), refusals);
    }
}
