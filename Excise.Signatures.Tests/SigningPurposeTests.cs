using System;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AwesomeAssertions;
using Excise.Core.Signatures;
using Xunit;

namespace Excise.Core.Tests.Signatures;

/// <summary>What a certificate was issued for decides whether it can confirm a signer (#2713).</summary>
public class SigningPurposeTests
{
    private const string Website = "1.3.6.1.5.5.7.3.1";
    private const string WebsiteVisitor = "1.3.6.1.5.5.7.3.2";
    private const string Email = "1.3.6.1.5.5.7.3.4";
    private const string Timestamps = "1.3.6.1.5.5.7.3.8";
    private const string Documents = "1.3.6.1.5.5.7.3.36";

    [Theory]
    [InlineData(true)]
    [InlineData(true, Documents)]
    [InlineData(true, Email)]
    [InlineData(true, WebsiteVisitor, Email)]
    [InlineData(true, "2.5.29.37.0")]
    [InlineData(false, Website)]
    [InlineData(false, Website, WebsiteVisitor)]
    [InlineData(false, Timestamps)]
    public void ASigner_NeedsAPurposeThatFits_OrNoneStated(bool allowed, params string[] purposes)
    {
        using var certificate = Certificate(X509KeyUsageFlags.DigitalSignature, purposes);

        SigningPurpose.Allows(certificate, isTimestamp: false).Should().Be(allowed);
    }

    [Theory]
    [InlineData(true, Timestamps)]
    [InlineData(false, Website)]
    [InlineData(false)]
    public void ATimestampService_NeedsItsOwnPurpose(bool allowed, params string[] purposes)
    {
        using var certificate = Certificate(X509KeyUsageFlags.DigitalSignature, purposes);

        SigningPurpose.Allows(certificate, isTimestamp: true).Should().Be(allowed);
    }

    [Theory]
    [InlineData(X509KeyUsageFlags.NonRepudiation, true)]
    [InlineData(X509KeyUsageFlags.KeyEncipherment, false)]
    public void AKeyThatIsNotForSignatures_IsRefused(X509KeyUsageFlags usage, bool allowed)
    {
        using var certificate = Certificate(usage);

        SigningPurpose.Allows(certificate, isTimestamp: false).Should().Be(allowed);
    }

    private static X509Certificate2 Certificate(X509KeyUsageFlags usage, params string[] purposes)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Test", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(usage, critical: true));
        if (purposes.Length > 0)
        {
            var oids = new OidCollection();
            foreach (var purpose in purposes)
                oids.Add(new Oid(purpose));
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(oids, critical: false));
        }
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
    }
}
