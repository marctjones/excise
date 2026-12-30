using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using Excise.Objects;
using Excise.Objects.Localization;

namespace Excise.Signatures;

/// <summary>
/// Whether the signer certificate chains to a trusted root. Kept separate from
/// cryptographic signature validity: a signature can be cryptographically valid
/// while the signer is untrusted, and the two must never collapse into one
/// state. See issue #466.
/// </summary>
public enum SignatureTrustStatus
{
    /// <summary>Trust was not evaluated (e.g. the signature itself was not cryptographically valid).</summary>
    NotEvaluated = 0,

    /// <summary>The signer certificate chains to a configured trust anchor (OS trust store by default).</summary>
    Trusted,

    /// <summary>Chain building completed but the signer does not chain to any trusted root, or the chain has errors.</summary>
    Untrusted,

    /// <summary>Trust evaluation was attempted but could not produce an answer (malformed certificate, platform error).</summary>
    Indeterminate
}

/// <summary>Outcome of a trust-chain evaluation for one signer certificate.</summary>
public sealed class SignatureTrustResult
{
    public SignatureTrustStatus Status { get; init; }
    public string Details { get; init; } = string.Empty;

    /// <summary>
    /// When a certificate in the chain expired, if one has: the signer's, or else its issuer's (#2701).
    /// Whether it was valid at the time of signing is another question, which a clock nobody vouches for cannot answer.
    /// </summary>
    internal DateTimeOffset? ExpiredOn { get; init; }

    /// <summary>It is an issuer's certificate that expired, not the signer's.</summary>
    internal bool IsIssuerExpired { get; init; }

    /// <summary>
    /// The time in which every certificate in the chain is valid. A signature proven to be from that time
    /// stays good after a certificate has expired.
    /// </summary>
    internal (DateTimeOffset From, DateTimeOffset To)? Valid { get; init; }

    /// <summary>The chain ends at a trusted root, whatever the dates in it say.</summary>
    internal bool IsIssuerRecognised { get; init; }

    /// <summary>
    /// The signing service this certificate belongs to, such as DocuSign; null for anyone else. Its signature
    /// is a seal: it does not show who signed.
    /// </summary>
    internal string? SealedBy { get; set; }
}

/// <summary>
/// Builds and evaluates the signer certificate chain for a PDF signature.
/// By default the chain is validated against the OS/.NET system trust store;
/// tests (and callers wanting a pinned trust policy) can inject explicit trust
/// anchors so results are deterministic and machine-independent.
///
/// Revocation (CRL/OCSP) is deliberately NOT checked: it requires network
/// access and would make verification non-deterministic. The formatter states
/// this limitation to the user. See issue #466.
/// </summary>
public class SignatureTrustEvaluator
{
    private readonly IReadOnlyList<X509Certificate2>? _customTrustAnchors;

    /// <summary>Creates an evaluator that trusts the OS/.NET system root store.</summary>
    public SignatureTrustEvaluator()
    {
    }

    /// <summary>
    /// Creates an evaluator that trusts ONLY the supplied anchors
    /// (X509ChainTrustMode.CustomRootTrust). An empty list means nothing is
    /// trusted — useful for deterministic tests.
    /// </summary>
    public SignatureTrustEvaluator(IReadOnlyList<X509Certificate2> customTrustAnchors)
    {
        ArgumentNullException.ThrowIfNull(customTrustAnchors);
        _customTrustAnchors = customTrustAnchors;
    }

    /// <summary>
    /// Evaluates whether the DER-encoded signer certificate chains to a trusted
    /// root. <paramref name="candidateChainCertificates"/> carries the other
    /// DER-encoded certificates embedded in the CMS bundle so intermediates can
    /// be resolved without touching the network.
    /// </summary>
    public virtual SignatureTrustResult Evaluate(
        byte[] signerCertificate,
        IReadOnlyList<byte[]> candidateChainCertificates)
    {
        ArgumentNullException.ThrowIfNull(signerCertificate);
        ArgumentNullException.ThrowIfNull(candidateChainCertificates);

        var extraCertificates = new List<X509Certificate2>();
        try
        {
            using var signer = X509CertificateLoader.LoadCertificate(signerCertificate);
            foreach (var der in candidateChainCertificates)
                extraCertificates.Add(X509CertificateLoader.LoadCertificate(der));

            using var chain = NewChain(extraCertificates, X509VerificationFlags.NoFlag);
            if (chain.Build(signer))
            {
                var root = chain.ChainElements.Count > 0
                    ? chain.ChainElements[^1].Certificate.Subject
                    : signer.Subject;
                return new SignatureTrustResult
                {
                    Status = SignatureTrustStatus.Trusted,
                    IsIssuerRecognised = true,
                    Details = MessageText.Format(Messages.SignerChainsToTrustedRoot, root)
                };
            }

            var statusText = string.Join("; ", chain.ChainStatus
                .Select(s => string.IsNullOrWhiteSpace(s.StatusInformation)
                    ? s.Status.ToString()
                    : s.StatusInformation.Trim())
                .Distinct());
            using var undated = NewChain(extraCertificates, X509VerificationFlags.IgnoreNotTimeValid);
            var isIssuerRecognised = undated.Build(signer);
            var now = DateTime.Now;
            var expired = undated.ChainElements.Select(e => e.Certificate.NotAfter).Where(end => end < now).ToList();
            return new SignatureTrustResult
            {
                Status = SignatureTrustStatus.Untrusted,
                IsIssuerRecognised = isIssuerRecognised,
                Valid = isIssuerRecognised
                    ? (new DateTimeOffset(undated.ChainElements.Max(e => e.Certificate.NotBefore)),
                        new DateTimeOffset(undated.ChainElements.Min(e => e.Certificate.NotAfter)))
                    : null,
                IsIssuerExpired = signer.NotAfter >= now && expired.Count > 0,
                ExpiredOn = signer.NotAfter < now ? new DateTimeOffset(signer.NotAfter)
                    : expired.Count > 0 ? new DateTimeOffset(expired.Min()) : null,
                Details = string.IsNullOrWhiteSpace(statusText)
                    ? Messages.SignerDoesNotChainToA
                    : statusText
            };
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            return new SignatureTrustResult
            {
                Status = SignatureTrustStatus.Indeterminate,
                Details = MessageText.Format(Messages.TrustEvaluationFailed, ex.Message)
            };
        }
        finally
        {
            foreach (var candidate in extraCertificates)
            {
                candidate.Dispose();
            }
        }
    }

    /// <summary>A chain that stays offline and is the same every time. The summary tells the user so (#466).</summary>
    private X509Chain NewChain(List<X509Certificate2> candidates, X509VerificationFlags flags)
    {
        var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.VerificationFlags = flags;
        // #2556: a missing issuer would otherwise be fetched from an address
        // written in the certificate, which whoever made the PDF chose.
        chain.ChainPolicy.DisableCertificateDownloads = true;
        foreach (var candidate in candidates)
            chain.ChainPolicy.ExtraStore.Add(candidate);

        if (_customTrustAnchors is not null)
        {
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            foreach (var anchor in _customTrustAnchors)
                chain.ChainPolicy.CustomTrustStore.Add(anchor);
        }
        return chain;
    }
}
