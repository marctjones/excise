using System.Linq;
using System.Security.Cryptography.X509Certificates;

namespace Excise.Core.Signatures;

/// <summary>
/// Whether a certificate was issued for signing documents (#2713). An issuer the computer trusts also
/// issues certificates for websites, and one of those says nothing about who agreed to a document.
/// </summary>
internal static class SigningPurpose
{
    private const string AnyPurpose = "2.5.29.37.0";
    private const string TimeStamping = "1.3.6.1.5.5.7.3.8";

    private static readonly string[] ForDocuments =
    [
        AnyPurpose,
        "1.3.6.1.5.5.7.3.36",       // document signing, RFC 9336
        "1.3.6.1.4.1.311.10.3.12",  // document signing, Microsoft
        "1.2.840.113583.1.1.5",     // Adobe Authentic Documents Trust
        "1.3.6.1.5.5.7.3.4",        // email protection: what most personal certificates are issued for
        "1.3.6.1.5.5.7.3.3",        // code signing: names a publisher, and Acrobat accepts it
    ];

    /// <summary>RFC 5280 §4.2.1.3 and §4.2.1.12: a certificate without the extensions may be used for anything.</summary>
    internal static bool Allows(X509Certificate2 certificate, bool isTimestamp)
    {
        var usage = certificate.Extensions.OfType<X509KeyUsageExtension>().FirstOrDefault();
        if (usage != null && (usage.KeyUsages & (X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation)) == 0)
            return false;

        var purposes = certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>()
            .SelectMany(e => e.EnhancedKeyUsages.Cast<System.Security.Cryptography.Oid>()).Select(o => o.Value).ToList();
        if (isTimestamp)
            return purposes.Contains(TimeStamping);
        return purposes.Count == 0 || purposes.Intersect(ForDocuments).Any();
    }
}
