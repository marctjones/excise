using System;
using System.Collections.Generic;
using System.Linq;
using Excise.App.Models;
using Excise.Core.Signatures;

namespace Excise.App.Services;

/// <summary>What one certificate signature comes to, from the least to the most serious.</summary>
internal enum SignatureFinding
{
    Confirmed,

    /// <summary>Intact, but this computer does not recognise who issued the certificate.</summary>
    SignerNotConfirmed,

    /// <summary>Intact, and the file has more in it than the last signature covers.</summary>
    AddedTo,

    CouldNotCheck,
    DoesNotMatch,
}

/// <summary>One signature and its finding.</summary>
internal sealed record CheckedSignature(SignatureVerificationResult Result, SignatureFinding Finding)
{
    internal string? Signer => Result.SignerName;

    /// <summary>One sentence for the notice and the window: what holds, and what does not.</summary>
    internal string Sentence
    {
        get
        {
            var issuer = Signer is { } name ? $"{name}'s certificate" : "the signer's certificate";
            return Finding switch
            {
                // An earlier signer's part is intact, but the file has the later signatures in it too.
                SignatureFinding.Confirmed when !Result.CoversWholeDocument => "What was signed has not changed.",
                SignatureFinding.Confirmed => "Not changed since signing.",
                SignatureFinding.SignerNotConfirmed =>
                    $"{(Result.CoversWholeDocument ? "The file has not changed since signing" : "What was signed has not changed")}, but this computer does not recognise who issued {issuer}.",
                SignatureFinding.AddedTo when Result.State == SignatureVerificationState.ValidTrusted =>
                    "Something was added to the file after this signature.",
                SignatureFinding.AddedTo =>
                    $"Something was added to the file after this signature, and this computer does not recognise who issued {issuer}.",
                SignatureFinding.DoesNotMatch =>
                    $"The file changed after {Signer ?? "it"} {(Signer == null ? "was signed" : "signed it")}, or the signature is damaged.",
                _ => $"Excise could not check it: {Excise.Core.Primitives.UnicodeTextSafety.EscapeForDisplay(Result.StatusMessage).TrimEnd('.')}.",
            };
        }
    }
}

/// <summary>
/// The certificate signatures of a file, checked (#2558), in the order they were made, with the notice
/// that sums them up.
/// </summary>
/// <remarks>
/// A signature that is intact but no longer covers the whole file is not "unchanged": what was added
/// later can cover what was signed, so that is said before whether the signer is recognised.
/// </remarks>
internal sealed class SignatureReport
{
    internal SignatureReport(IEnumerable<SignatureVerificationResult> results)
    {
        var inOrder = results.OrderBy(r => r.SignedLength).ToList();
        // A timestamp is a service's word for the date. It is no signer, so the last person's signature counts.
        var last = inOrder.FindLast(r => !r.IsTimestamp) ?? inOrder.LastOrDefault();
        Signatures = inOrder.Select(r => new CheckedSignature(r, Find(r, isLast: ReferenceEquals(r, last)))).ToList();
        (Severity, Title, Message) = Summarize(Signatures);
    }

    internal IReadOnlyList<CheckedSignature> Signatures { get; }

    internal NoticeSeverity Severity { get; }

    internal string Title { get; }

    internal string Message { get; }

    private static SignatureFinding Find(SignatureVerificationResult result, bool isLast) => result.State switch
    {
        SignatureVerificationState.Invalid => SignatureFinding.DoesNotMatch,
        SignatureVerificationState.Indeterminate => SignatureFinding.CouldNotCheck,
        _ when isLast && !result.CoversWholeDocument => SignatureFinding.AddedTo,
        SignatureVerificationState.ValidTrusted => SignatureFinding.Confirmed,
        _ => SignatureFinding.SignerNotConfirmed,
    };

    private static (NoticeSeverity, string, string) Summarize(IReadOnlyList<CheckedSignature> signatures)
    {
        if (signatures.Count == 0)
            return (NoticeSeverity.Informational, "No certificate signatures", "Nobody signed this file with a certificate.");

        var people = signatures.Where(s => !s.Result.IsTimestamp).ToList();
        var worst = signatures.MaxBy(s => s.Finding)!;
        if (people.Count == 0 && worst.Finding == SignatureFinding.Confirmed)
            return (NoticeSeverity.Success, "Dated by a timestamp service", worst.Sentence);
        var isOne = people.Count <= 1;
        var signedBy = SignatureText.SignedBy(people.Select(s => s.Signer ?? "someone").ToList());
        return worst.Finding switch
        {
            SignatureFinding.DoesNotMatch =>
                (NoticeSeverity.Error, isOne ? "Signature does not match" : "A signature does not match", worst.Sentence),
            SignatureFinding.CouldNotCheck =>
                (NoticeSeverity.Warning, isOne ? "Signature could not be checked" : "A signature could not be checked", worst.Sentence),
            // A name is only given as a fact when the certificate is recognised.
            SignatureFinding.AddedTo =>
                (NoticeSeverity.Warning,
                    signatures.Any(s => s.Finding == SignatureFinding.SignerNotConfirmed || s.Result.State != SignatureVerificationState.ValidTrusted)
                        ? "Signed, then added to" : $"{signedBy}, then added to",
                    worst.Sentence),
            SignatureFinding.SignerNotConfirmed =>
                (NoticeSeverity.Warning, isOne ? "Signed, signer not confirmed" : "Signed, not every signer confirmed",
                    isOne ? worst.Sentence
                        : "The file has not changed since the last signature, but this computer does not recognise who issued every certificate."),
            _ => (NoticeSeverity.Success, signedBy, isOne ? worst.Sentence : LastCoversAll),
        };
    }

    private const string LastCoversAll = "The last signature covers the whole file.";
}
