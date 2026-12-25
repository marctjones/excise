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
        [var only] => $"Signed by {only}",
        var several => string.Create(CultureInfo.InvariantCulture, $"Signed by {several.Count} people"),
    };

    /// <summary>"Sealed by DocuSign", or "Signed by Ann Lee, sealed by DocuSign".</summary>
    internal static string SignedBy(IReadOnlyList<string> signers, IReadOnlyList<string> services)
    {
        if (services.Count == 0)
            return SignedBy(signers);
        var sealedBy = $"ealed by {string.Join(" and ", services.Distinct())}";
        return signers.Count == 0 ? $"S{sealedBy}" : $"{SignedBy(signers)}, s{sealedBy}";
    }

    /// <summary>"Ann Lee's signature", or "the signatures in it".</summary>
    internal static string SignatureOf(IReadOnlyList<string> signers) =>
        signers is [var only] ? $"{only}'s signature" : "the signatures in it";

    /// <summary>What a redacted, cleaned or flattened copy lost.</summary>
    internal static string RemovedFromCopy(int count) => count == 1
        ? "Its certificate signature was left out, because it would not match the copy."
        : "Its certificate signatures were left out, because they would not match the copy.";
}
