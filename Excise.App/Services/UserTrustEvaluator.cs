using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using Excise.Core.Signatures;

namespace Excise.App.Services;

/// <summary>
/// Whom the computer recognises, and then whom the user has chosen to trust: a person by their exact
/// certificate, or an issuer such as their firm's. The user's list is read at each check, so a change
/// counts at once. It also tells the seals of DocuSign and Acrobat Sign from people's signatures; the user's
/// own list has no say in that.
/// </summary>
/// <param name="known">The certificates the user knows.</param>
/// <param name="computer">Whom the computer recognises; null for its own list.</param>
/// <param name="adobeRoots">The issuers that make a seal Acrobat Sign's; null for Adobe's.</param>
internal sealed class UserTrustEvaluator(
    KnownCertificates known, SignatureTrustEvaluator? computer = null, IReadOnlyList<X509Certificate2>? adobeRoots = null)
    : SignatureTrustEvaluator
{
    private readonly SignatureTrustEvaluator _computer = computer ?? new SignatureTrustEvaluator();
    private readonly SignatureTrustEvaluator _adobe = new(adobeRoots ?? [PlatformSeals.LoadAdobeRoot()]);

    public override SignatureTrustResult Evaluate(byte[] signerCertificate, IReadOnlyList<byte[]> candidateChainCertificates)
    {
        var system = _computer.Evaluate(signerCertificate, candidateChainCertificates);
        using (var signer = X509CertificateLoader.LoadCertificate(signerCertificate))
        {
            if (system.IsIssuerRecognised && PlatformSeals.NamesDocuSign(signer))
            {
                system.SealedBy = PlatformSeals.DocuSign;
                return system;
            }
            if (PlatformSeals.NamesAcrobatSign(signer))
            {
                var adobe = _adobe.Evaluate(signerCertificate, candidateChainCertificates);
                if (adobe.IsIssuerRecognised)
                {
                    adobe.SealedBy = PlatformSeals.AcrobatSign;
                    return adobe;
                }
            }
        }
        if (system.Status == SignatureTrustStatus.Trusted)
            return system;

        var trusted = known.List();
        if (trusted.Any(c => c.Role == CertificateRole.Person && c.Certificate.AsSpan().SequenceEqual(signerCertificate)))
            return EvaluatePerson(signerCertificate);

        var issuers = trusted.Where(c => c.Role == CertificateRole.Issuer).Select(c => X509CertificateLoader.LoadCertificate(c.Certificate)).ToList();
        try
        {
            if (issuers.Count == 0)
                return system;
            var own = new SignatureTrustEvaluator(issuers).Evaluate(signerCertificate, candidateChainCertificates);
            return own.IsIssuerRecognised ? own : system;
        }
        finally
        {
            foreach (var issuer in issuers)
                issuer.Dispose();
        }
    }

    private static SignatureTrustResult EvaluatePerson(byte[] signerCertificate)
    {
        using var certificate = X509CertificateLoader.LoadCertificate(signerCertificate);
        var now = DateTime.Now;
        var isExpired = certificate.NotAfter < now;
        var isCurrent = !isExpired && certificate.NotBefore <= now;
        return new SignatureTrustResult
        {
            Status = isCurrent ? SignatureTrustStatus.Trusted : SignatureTrustStatus.Untrusted,
            // The user vouched for it, which stands in for an issuer.
            IsIssuerRecognised = isCurrent || isExpired,
            Valid = (new DateTimeOffset(certificate.NotBefore), new DateTimeOffset(certificate.NotAfter)),
            ExpiredOn = isExpired ? new DateTimeOffset(certificate.NotAfter) : null,
            Details = isCurrent ? "you chose to trust this certificate" : "you chose to trust this certificate, but its dates do not include today",
        };
    }
}
