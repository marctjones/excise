using System;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using Excise.Core.Signatures;

namespace Excise.App.Services;

/// <summary>How windows describe a certificate. Names in it are safe to show.</summary>
internal static class CertificateText
{
    /// <summary>How long before a certificate expires to say so.</summary>
    private static readonly TimeSpan Soon = TimeSpan.FromDays(30);

    internal static string NameOf(X509Certificate2 certificate) =>
        SignerName.Of(new Org.BouncyCastle.X509.X509CertificateParser().ReadCertificate(certificate.RawData)) ?? "No name";

    internal static bool IsSelfIssued(X509Certificate2 certificate) =>
        certificate.SubjectName.RawData.AsSpan().SequenceEqual(certificate.IssuerName.RawData);

    /// <summary>"Issued by Example CA, expires 1/2/2027".</summary>
    internal static string Detail(X509Certificate2 certificate, DateTimeOffset now)
    {
        var by = IsSelfIssued(certificate) ? "Self-signed" : $"Issued by {IssuerOf(certificate)}";
        return $"{by}, {Expiry(certificate, now)}";
    }

    internal static string IssuerOf(X509Certificate2 certificate) =>
        certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: true) is { } issuer && !string.IsNullOrWhiteSpace(issuer)
            ? Excise.Core.Primitives.UnicodeTextSafety.EscapeForDisplay(issuer) : "an issuer without a name";

    internal static bool IsExpiringOrExpired(X509Certificate2 certificate, DateTimeOffset now) =>
        certificate.NotAfter.ToUniversalTime() - now.UtcDateTime < Soon;

    private static string Expiry(X509Certificate2 certificate, DateTimeOffset now)
    {
        var left = certificate.NotAfter.ToUniversalTime() - now.UtcDateTime;
        var days = (int)Math.Ceiling(left.TotalDays);
        return left < TimeSpan.Zero ? string.Create(CultureInfo.CurrentCulture, $"expired {certificate.NotAfter:d}")
            : left >= Soon ? string.Create(CultureInfo.CurrentCulture, $"expires {certificate.NotAfter:d}")
            : string.Create(CultureInfo.CurrentCulture, $"expires {certificate.NotAfter:d}, in {days} {(days == 1 ? "day" : "days")}");
    }

    /// <summary>Whether it may issue certificates for others.</summary>
    internal static bool IsIssuer(X509Certificate2 certificate) =>
        certificate.Extensions.OfType<X509BasicConstraintsExtension>().Any(e => e.CertificateAuthority);
}
