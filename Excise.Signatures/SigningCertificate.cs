using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Excise.Core.Document.Signing;
using Excise.Objects.Localization;

namespace Excise.Signatures;

/// <summary>
/// A certificate to sign with, its private key, and the issuers' certificates found with it, which go
/// into the signature so that a reader can follow the chain without the network (#2557).
/// </summary>
internal sealed class SigningCertificate : IDisposable
{
    internal SigningCertificate(X509Certificate2 certificate, IReadOnlyList<X509Certificate2> issuers)
    {
        Certificate = certificate;
        Issuers = issuers;
        Name = SignerName.Of(new Org.BouncyCastle.X509.X509CertificateParser().ReadCertificate(certificate.RawData))
            ?? "Unknown signer";
    }

    internal X509Certificate2 Certificate { get; }

    internal IReadOnlyList<X509Certificate2> Issuers { get; private set; }

    /// <summary>Who it names, safe to show.</summary>
    internal string Name { get; }

    /// <summary>The identity in a PKCS#12 file.</summary>
    /// <exception cref="System.Security.Cryptography.CryptographicException">Not such a file, or the wrong password.</exception>
    internal static SigningCertificate FromFile(string path, string? password)
    {
        var all = X509CertificateLoader.LoadPkcs12CollectionFromFile(path, password);
        var own = all.FirstOrDefault(c => c.HasPrivateKey) ?? all.FirstOrDefault()
            ?? throw new InvalidOperationException(Messages.TheFileHoldsNoCertificate);
        return new SigningCertificate(own, all.Where(c => !ReferenceEquals(c, own)).ToList());
    }

    /// <summary>
    /// Add the issuers' certificates this computer has, without the network. Which of them it trusts does
    /// not matter here: the reader decides that.
    /// </summary>
    internal void FindIssuers()
    {
        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.DisableCertificateDownloads = true;
        foreach (var issuer in Issuers)
            chain.ChainPolicy.ExtraStore.Add(issuer);
        chain.Build(Certificate);
        var known = Issuers.Append(Certificate).Select(c => c.Thumbprint).ToHashSet();
        Issuers = Issuers.Concat(chain.ChainElements
            .Where(element => known.Add(element.Certificate.Thumbprint))
            // A copy: the chain disposes its own.
            .Select(element => X509CertificateLoader.LoadCertificate(element.Certificate.RawData))).ToList();
    }

    /// <summary>
    /// Whether signing failed because the user cancelled the system's question about using the key (#2559).
    /// </summary>
    internal static bool WasCancelled(Exception exception)
    {
        for (Exception? ex = exception; ex != null; ex = ex.InnerException)
        {
            if (ex is CryptographicException && ex.HResult is
                -128                            // macOS: errSecUserCanceled
                or unchecked((int)0x80090036)   // Windows: NTE_USER_CANCELLED
                or unchecked((int)0x800704C7)   // Windows: ERROR_CANCELLED
                or unchecked((int)0x8010006E))  // Windows, smart cards: SCARD_W_CANCELLED_BY_USER
                return true;
        }
        return false;
    }

    /// <summary>Why it cannot sign at <paramref name="now"/>, or null when it can.</summary>
    internal string? Problem(DateTimeOffset now) => Problem(Certificate, now);

    /// <inheritdoc cref="Problem(DateTimeOffset)"/>
    internal static string? Problem(X509Certificate2 certificate, DateTimeOffset now)
    {
        if (!certificate.HasPrivateKey)
            return Messages.ItHasNoPrivateKey;
        if (certificate.PublicKey.Oid.Value is not (Rsa or EllipticCurve))
            return Messages.ItsKindOfKeyCannotSign;
        if (now.UtcDateTime > certificate.NotAfter.ToUniversalTime())
            return MessageText.Format(Messages.ItExpiredOn, certificate.NotAfter);
        if (now.UtcDateTime < certificate.NotBefore.ToUniversalTime())
            return MessageText.Format(Messages.ItIsNotValidBefore, certificate.NotBefore);
        // RFC 5280 §4.2.1.3: without the extension every use is allowed.
        var usage = certificate.Extensions.OfType<X509KeyUsageExtension>().FirstOrDefault();
        return usage != null && (usage.KeyUsages & (X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation)) == 0
            ? Messages.ItIsNotMeantForSigning
            : null;
    }

    private const string Rsa = "1.2.840.113549.1.1.1";
    private const string EllipticCurve = "1.2.840.10045.2.1";

    public void Dispose()
    {
        Certificate.Dispose();
        foreach (var issuer in Issuers)
            issuer.Dispose();
    }
}
