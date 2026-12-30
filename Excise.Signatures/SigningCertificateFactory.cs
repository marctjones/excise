using System;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Excise.Core.Signatures;

/// <summary>
/// Creates and loads the signing identities <see cref="SignatureApplicationService"/>
/// consumes — deliberately limited to what issue #623 allows: a locally
/// generated self-signed certificate, or a PKCS#12 (.p12/.pfx) file already on
/// disk. No CA enrollment, no paid service, no network access.
/// </summary>
public static class SigningCertificateFactory
{
    /// <summary>
    /// Generate a fresh self-signed RSA-2048 signing certificate entirely
    /// in-process. <paramref name="subjectName"/> may be a bare common name
    /// (<c>"Jane Doe"</c>) or a full distinguished name (<c>"CN=Jane Doe, O=…"</c>).
    /// Such a signature verifies as cryptographically valid but untrusted in
    /// third-party readers (unknown issuer) — the correct, expected result
    /// for a self-signed identity.
    /// </summary>
    public static X509Certificate2 CreateSelfSigned(string subjectName, TimeSpan? lifetime = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(subjectName);

        var distinguishedName = subjectName.Contains('=', StringComparison.Ordinal)
            ? subjectName
            : $"CN={subjectName}";
        return CreateSelfSigned(new X500DistinguishedName(distinguishedName), email: null, lifetime ?? DefaultLifetime);
    }

    /// <summary>How long a new certificate lasts.</summary>
    internal static readonly TimeSpan DefaultLifetime = TimeSpan.FromDays(3 * 365);

    /// <summary>
    /// A new self-signed certificate for a person. The name and organization are taken as they are
    /// typed, commas and equals signs included.
    /// </summary>
    internal static X509Certificate2 CreateForPerson(string name, string? organization, string? email)
    {
        var subject = new X500DistinguishedNameBuilder();
        subject.AddCommonName(name);
        if (!string.IsNullOrEmpty(organization))
            subject.AddOrganizationName(organization);
        return CreateSelfSigned(subject.Build(), email, DefaultLifetime);
    }

    private static X509Certificate2 CreateSelfSigned(X500DistinguishedName subject, string? email, TimeSpan lifetime)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            subject,
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);

        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation,
            critical: true));
        if (!string.IsNullOrEmpty(email))
        {
            var names = new SubjectAlternativeNameBuilder();
            names.AddEmailAddress(email);
            request.CertificateExtensions.Add(names.Build());
        }

        // Backdate slightly so clock skew between signer and verifier can't
        // make a just-created certificate "not yet valid".
        var notBefore = DateTimeOffset.UtcNow.AddMinutes(-5);
        var notAfter = notBefore + lifetime;
        return request.CreateSelfSigned(notBefore, notAfter);
    }

    /// <summary>
    /// The certificate and its private key as a PKCS#12 file, encrypted with AES-256. The rounds that slow
    /// down guessing the password stay under the number .NET agrees to open.
    /// </summary>
    internal static byte[] ToPkcs12(X509Certificate2 certificate, string password) =>
        certificate.ExportPkcs12(new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 200_000), password);

    /// <summary>
    /// Load a signing identity from a PKCS#12 (.p12/.pfx) file on disk. The
    /// private key cannot be copied out of the result.
    /// </summary>
    public static X509Certificate2 LoadFromPkcs12(string path, string? password)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        // Not EphemeralKeySet: macOS does not support it.
        return X509CertificateLoader.LoadPkcs12FromFile(path, password);
    }
}
