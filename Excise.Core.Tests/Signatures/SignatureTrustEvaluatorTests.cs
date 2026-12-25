using AwesomeAssertions;
using Excise.Core.Signatures;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Xunit;

namespace Excise.Core.Tests.Signatures;

/// <summary>
/// Deterministic trust-chain tests for issue #466. Every trust anchor is
/// generated in-process and injected via the custom trust store — no network,
/// no dependence on the machine's OS trust store.
/// </summary>
public class SignatureTrustEvaluatorTests
{
    private static X509Certificate2 ToX509Certificate2(Org.BouncyCastle.X509.X509Certificate certificate) =>
        X509CertificateLoader.LoadCertificate(certificate.GetEncoded());

    [Fact]
    public void Evaluate_SelfSignedCertificate_EmptyCustomTrustStore_IsUntrusted()
    {
        var identity = TestCertificateFactory.CreateSelfSigned();
        var evaluator = new SignatureTrustEvaluator(Array.Empty<X509Certificate2>());

        var result = evaluator.Evaluate(identity.Certificate.GetEncoded(), Array.Empty<byte[]>());

        result.Status.Should().Be(SignatureTrustStatus.Untrusted);
        result.Details.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void Evaluate_LeafChainedToConfiguredRoot_IsTrusted()
    {
        var identity = TestCertificateFactory.CreateChainedToRoot();
        var evaluator = new SignatureTrustEvaluator(
            new List<X509Certificate2> { ToX509Certificate2(identity.TrustAnchor!) });

        var result = evaluator.Evaluate(
            identity.Certificate.GetEncoded(),
            identity.ChainCertificates.Select(c => c.GetEncoded()).ToList());

        result.Status.Should().Be(SignatureTrustStatus.Trusted);
        result.Details.Should().Contain("PDFe Test Root CA");
    }

    [Fact]
    public void Evaluate_LeafWithUnrelatedRootInTrustStore_IsUntrusted()
    {
        var identity = TestCertificateFactory.CreateChainedToRoot();
        var unrelated = TestCertificateFactory.CreateChainedToRoot("CN=Some Other Root");
        var evaluator = new SignatureTrustEvaluator(
            new List<X509Certificate2> { ToX509Certificate2(unrelated.TrustAnchor!) });

        var result = evaluator.Evaluate(
            identity.Certificate.GetEncoded(),
            identity.ChainCertificates.Select(c => c.GetEncoded()).ToList());

        result.Status.Should().Be(SignatureTrustStatus.Untrusted);
    }

    [Fact]
    public void Evaluate_SelfSignedAnchoredToItself_IsTrusted()
    {
        // A user can explicitly pin a self-signed certificate as its own anchor.
        var identity = TestCertificateFactory.CreateSelfSigned();
        var evaluator = new SignatureTrustEvaluator(
            new List<X509Certificate2> { ToX509Certificate2(identity.Certificate) });

        var result = evaluator.Evaluate(identity.Certificate.GetEncoded(), Array.Empty<byte[]>());

        result.Status.Should().Be(SignatureTrustStatus.Trusted);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Evaluate_ExpiredCertificate_SaysWhen_AndWhetherItsIssuerIsKnown(bool isKnown)
    {
        // #2701. The test certificates are valid for two days.
        var start = DateTime.UtcNow.AddDays(-10);
        var certificate = TestCertificateFactory.CreateSelfSigned(notBefore: start).Certificate;
        using var anchor = ToX509Certificate2(certificate);

        var result = new SignatureTrustEvaluator(isKnown ? [anchor] : []).Evaluate(certificate.GetEncoded(), []);

        result.Status.Should().Be(SignatureTrustStatus.Untrusted);
        result.ExpiredOn.Should().BeCloseTo(new DateTimeOffset(start.AddDays(2)), TimeSpan.FromSeconds(2));
        result.IsIssuerRecognised.Should().Be(isKnown);
        result.IsIssuerExpired.Should().BeFalse();
    }

    [Fact]
    public void Evaluate_GarbageCertificateBytes_IsIndeterminate()
    {
        var evaluator = new SignatureTrustEvaluator(Array.Empty<X509Certificate2>());

        var result = evaluator.Evaluate(new byte[] { 0x01, 0x02, 0x03 }, Array.Empty<byte[]>());

        result.Status.Should().Be(SignatureTrustStatus.Indeterminate);
        result.Details.Should().Contain("trust evaluation failed");
    }

    /// <summary>
    /// #2556: the certificate names an address to fetch its missing issuer from. This sees only a
    /// connection made while the chain is built, on the system the test runs on.
    /// </summary>
    [Fact]
    public void Evaluate_MissingIssuerWithADownloadAddress_MakesNoConnection()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;

        using var issuerKey = RSA.Create(2048);
        using var signerKey = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=Signer without issuer", signerKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509AuthorityInformationAccessExtension(
            ocspUris: null, caIssuersUris: [$"http://127.0.0.1:{port}/issuer.cer"]));
        using var signer = request.Create(
            new X500DistinguishedName("CN=Missing issuer"),
            X509SignatureGenerator.CreateForRSA(issuerKey, RSASignaturePadding.Pkcs1),
            DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), [1, 2, 3, 4]);

        var result = new SignatureTrustEvaluator().Evaluate(signer.RawData, Array.Empty<byte[]>());

        result.Status.Should().Be(SignatureTrustStatus.Untrusted);
        listener.Pending().Should().BeFalse("checking a signature never uses the network");
    }

    [Fact]
    public void Evaluate_NullArguments_Throw()
    {
        var evaluator = new SignatureTrustEvaluator();

        var nullSigner = () => evaluator.Evaluate(null!, Array.Empty<byte[]>());
        var nullCandidates = () => evaluator.Evaluate(new byte[] { 0x30 }, null!);

        nullSigner.Should().Throw<ArgumentNullException>();
        nullCandidates.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Constructor_NullCustomAnchors_Throws()
    {
        var action = () => new SignatureTrustEvaluator(null!);
        action.Should().Throw<ArgumentNullException>();
    }
}
