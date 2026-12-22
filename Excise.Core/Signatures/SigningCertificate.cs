using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography.X509Certificates;

namespace Excise.Core.Signatures;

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

    internal IReadOnlyList<X509Certificate2> Issuers { get; }

    /// <summary>Who it names, safe to show.</summary>
    internal string Name { get; }

    /// <summary>The identity in a PKCS#12 file.</summary>
    /// <exception cref="System.Security.Cryptography.CryptographicException">Not such a file, or the wrong password.</exception>
    internal static SigningCertificate FromFile(string path, string? password)
    {
        var all = X509CertificateLoader.LoadPkcs12CollectionFromFile(path, password, X509KeyStorageFlags.Exportable);
        var own = all.FirstOrDefault(c => c.HasPrivateKey) ?? all.FirstOrDefault()
            ?? throw new InvalidOperationException("The file holds no certificate.");
        return new SigningCertificate(own, all.Where(c => !ReferenceEquals(c, own)).ToList());
    }

    /// <summary>Why it cannot sign at <paramref name="now"/>, or null when it can.</summary>
    internal string? Problem(DateTimeOffset now) => Problem(Certificate, now);

    /// <inheritdoc cref="Problem(DateTimeOffset)"/>
    internal static string? Problem(X509Certificate2 certificate, DateTimeOffset now)
    {
        if (!certificate.HasPrivateKey)
            return "It has no private key.";
        if (certificate.PublicKey.Oid.Value is not (Rsa or EllipticCurve))
            return "Its kind of key cannot sign a PDF.";
        if (now.UtcDateTime > certificate.NotAfter.ToUniversalTime())
            return $"It expired on {certificate.NotAfter:d}.";
        if (now.UtcDateTime < certificate.NotBefore.ToUniversalTime())
            return $"It is not valid before {certificate.NotBefore:d}.";
        // RFC 5280 §4.2.1.3: without the extension every use is allowed.
        var usage = certificate.Extensions.OfType<X509KeyUsageExtension>().FirstOrDefault();
        return usage != null && (usage.KeyUsages & (X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation)) == 0
            ? "It is not meant for signing."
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
