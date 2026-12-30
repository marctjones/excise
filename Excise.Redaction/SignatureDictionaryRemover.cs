using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>
/// Removes signature dictionaries, /Perms references and the /DSS store after a flatten (#1861),
/// and the Standard-profile voided-signature pass.
/// </summary>
internal static class SignatureDictionaryRemover
{
    /// <summary>
    /// The certificate signatures that Standard takes out; Maximum's flatten has its own rows. After what the
    /// boxes show was searched, and before the certificates are, so that neither is reported wrongly.
    /// </summary>
    internal static RedactedFeatureRemoval? RemoveVoidedSignatures(
        PdfDocument document, RedactionOptions options, ICollection<CarrierResult> refusals) =>
        options.RemoveVoidedCertification && !options.FlattenInteractiveContent
        && Excise.Core.Signatures.VoidedSignatures.Remove(document, keepsBoxes: true, refusals) is > 0 and var count
            ? new RedactedFeatureRemoval("certificate signature(s)", count,
                "they do not match a redacted copy; the original keeps them")
            : null;

    /// <summary>
    /// #1861: with every signature field flattened away, a signature dictionary is
    /// still reached from <c>/Perms</c> (§12.8.4.1: DocMDP and UR3 each name one),
    /// or from a widget the structure tree still reaches, and <c>/DSS</c>
    /// (§12.8.4.3) holds the certificates, OCSP responses and CRLs that validate
    /// it. Every reference to a signature dictionary goes, and so does
    /// <c>/DSS</c>. A <c>/Perms</c> entry that is not a signature, and a signature
    /// dictionary the object graph still reaches after, are kept and refused.
    /// </summary>
    internal static (int Signatures, int Dss) RemoveSignatures(
        PdfDocument document, bool hadSignatures, ICollection<CarrierResult> refusals)
    {
        var removed = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        if (hadSignatures)
            foreach (var dict in RedactionObjectGraph.ReachableDictionaries(document).Where(d => !SignatureDictionaries.Is(document, d)))
                foreach (var key in dict.Keys.Select(k => k.Value).ToList())
                    if (RedactionObjectGraph.Resolve(document, dict.GetOptional(key) ?? PdfNull.Instance) is PdfDictionary sig
                        && SignatureDictionaries.Is(document, sig))
                    {
                        dict.Remove(key);
                        removed.Add(sig);
                    }

        if (RedactionObjectGraph.Resolve(document, document.Catalog.GetOptional("Perms") ?? PdfNull.Instance) is PdfDictionary perms)
        {
            if (perms.Count == 0) document.Catalog.Remove("Perms");
            else refusals.Add(new CarrierResult("/Perms", false,
                string.Join(", ", perms.Keys.Select(k => "/" + k.Value)) + " is not a signature dictionary, so it was kept"));
        }
        var dss = document.Catalog.Remove("DSS") ? 1 : 0;

        if (hadSignatures)
            foreach (var sig in SignatureDictionaries.All(document))
            {
                removed.Remove(sig);
                refusals.Add(new CarrierResult($"signature dictionary {document.GetReferenceTo(sig)?.ObjectNum ?? 0} 0 R", false,
                    "still reachable after every reference the object graph held was removed, so it still names the signer"));
            }
        return (removed.Count, dss);
    }
}
