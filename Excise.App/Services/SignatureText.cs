using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Excise.App.Services;

/// <summary>How sentences about certificate signatures name the people who signed.</summary>
internal static class SignatureText
{
    /// <summary>"Signed by Ann Lee", or "Signed by 2 people".</summary>
    internal static string SignedBy(IReadOnlyList<string> signers) => signers.Distinct().ToList() switch
    {
        [var only] => UiText.Format(Strings.SignedBy, only),
        var several => UiText.Plural(nameof(Strings.SignedByPeople_Other), several.Count),
    };

    /// <summary>"Sealed by DocuSign", or "Signed by Ann Lee, sealed by DocuSign".</summary>
    internal static string SignedBy(IReadOnlyList<string> signers, IReadOnlyList<string> services)
    {
        if (services.Count == 0)
            return SignedBy(signers);
        var sealedBy = UiText.List(services.Distinct().ToList());
        return signers.Count == 0 ? UiText.Format(Strings.SealedBy, sealedBy) : UiText.Format(Strings.SealedBy2, SignedBy(signers), sealedBy);
    }

    /// <summary>"Ann Lee's signature", or "the signatures in it".</summary>
    internal static string SignatureOf(IReadOnlyList<string> signers) =>
        signers is [var only] ? UiText.Format(Strings.SSignature, only) : Strings.TheSignaturesInIt;

    /// <summary>What a redacted, cleaned or flattened copy lost.</summary>
    internal static string RemovedFromCopy(int count) => count == 1
        ? Strings.ItsCertificateSignatureWasLeftOut
        : Strings.ItsCertificateSignaturesWereLeftOut;
}
