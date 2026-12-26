using System.Text;
using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>Term-scrubs signer strings; a term inside a certificate is refused, not cut (#1861).</summary>
internal static class SignatureCarrierScrubber
{
    /// <summary>
    /// #1861 — a signature dictionary's <c>/Name</c>, <c>/Reason</c>, <c>/Location</c>
    /// and <c>/ContactInfo</c> are cut like any kept carrier. A certificate is DER,
    /// and removing the signature is the form flatten's (Maximum), so a term in
    /// one is refused rather than cut.
    /// </summary>
    internal static bool ScrubSignatures(PdfDocument document, CarrierScrub scrub)
    {
        var changed = false;
        var signatures = Excise.Core.Redaction.RedactionFeatureStripper.SignatureDictionaries(document);
        foreach (var sig in signatures)
            foreach (var key in Excise.Core.Redaction.RedactionFeatureStripper.SignerKeys)
            {
                if (!scrub.TryApply(CarrierStringReader.ResolveStringOrNull(document, sig, key), out var scrubbed)) continue;
                if (scrubbed.Length == 0) sig.Remove(key);
                else sig[key] = new PdfString(scrubbed);
                changed = true;
            }
        if (Excise.Core.Redaction.RedactionFeatureStripper.CertificateData(document, signatures).Any(
                bytes => scrub.Hits(Encoding.UTF8.GetString(bytes)) || scrub.Hits(Encoding.BigEndianUnicode.GetString(bytes))))
            scrub.Unexamined = "a certificate (a signature's /Contents or /Cert, or the /DSS) holds the term and was kept: "
                + "a name cannot be cut out of DER, and the maximum profile removes the signature";
        return changed;
    }
}
