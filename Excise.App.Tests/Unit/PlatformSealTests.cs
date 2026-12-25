using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AwesomeAssertions;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.Core.Signatures;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>
/// DocuSign and Acrobat Sign seal a file with their own certificate. The notice names the service and does not
/// say that it signed, and a certificate that only borrows the name gets nothing.
/// </summary>
public sealed class PlatformSealTests : IDisposable
{
    private const string DocuSign = "CN=\"DocuSign, Inc.\", C=US, O=\"DocuSign, Inc.\", L=San Francisco, ST=California";
    private const string AcrobatSign = "CN=Adobe Acrobat Sign, C=US, OU=prod-hsm, L=San Jose, ST=California";

    private readonly string _dir = Directory.CreateTempSubdirectory("excise-seal-").FullName;
    private readonly X509Certificate2 _public = Certificate("CN=Public Issuer", isIssuer: true);
    private readonly X509Certificate2 _adobe = Certificate("CN=Adobe Root", isIssuer: true);
    private readonly KnownCertificates _known = new(NullLogger<KnownCertificates>.Instance);

    public PlatformSealTests() => File.Delete(AppPaths.CertificatesPath);

    public void Dispose()
    {
        File.Delete(AppPaths.CertificatesPath);
        _public.Dispose();
        _adobe.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void ADocuSignSeal_NamesTheService_AndDoesNotSayWhoSigned()
    {
        using var seal = Certificate(DocuSign, _public);

        var report = Check(Signed(seal));

        report.Severity.Should().Be(NoticeSeverity.Success);
        report.Title.Should().Be("Sealed by DocuSign");
        report.Message.Should().Be("The file has not changed since DocuSign sealed it. The seal does not show who signed.");
        var row = Row(report);
        row.Signer.Should().Be("DocuSign");
        row.Date.Should().StartWith("Sealed ");
        row.Evidence.Should().Contain("Certificate of Completion");
    }

    [Fact]
    public void AnAcrobatSignSeal_IsRecognisedByAdobesRootAlone()
    {
        using var seal = Certificate(AcrobatSign, _adobe);

        var report = Check(Signed(seal));

        report.Severity.Should().Be(NoticeSeverity.Success);
        report.Title.Should().Be("Sealed by Acrobat Sign");
        Row(report).Evidence.Should().Contain("Final Audit Report");
    }

    [Fact]
    public void AdobesRoot_RecognisesNobodyElse()
    {
        using var other = Certificate("CN=Ann Lee", _adobe);

        Check(Signed(other)).Title.Should().Be("Signed, signer not confirmed");
    }

    [Theory]
    [InlineData(DocuSign)]
    [InlineData(AcrobatSign)]
    public void ABorrowedName_IsNoSeal_EvenIfTheUserTrustsTheCertificateOrItsIssuer(string name)
    {
        using var issuer = Certificate("CN=Someone", isIssuer: true);
        using var forged = Certificate(name, issuer);
        var file = Signed(forged);

        var report = Check(file);
        report.Severity.Should().Be(NoticeSeverity.Warning);
        report.Title.Should().Be("Signed, signer not confirmed");

        _known.Add(new KnownCertificate { Role = CertificateRole.Issuer, Certificate = issuer.RawData });
        Check(file).Title.Should().NotContain("Sealed");
        _known.Add(new KnownCertificate { Role = CertificateRole.Person, Certificate = forged.RawData });
        Check(file).Title.Should().NotContain("Sealed");
    }

    [Theory]
    [InlineData("CN=\"DocuSign, Inc.\", O=Someone Else")]
    [InlineData("CN=Ann Lee, O=\"DocuSign, Inc.\"")]
    [InlineData("CN=DocuSign")]
    public void AnotherCertificateFromARecognisedIssuer_IsAPersonsSignature(string name)
    {
        using var person = Certificate(name, _public);

        Check(Signed(person)).Title.Should().StartWith("Signed by ");
    }

    [Fact]
    public void AnExpiredSeal_SaysSo()
    {
        using var seal = Certificate(AcrobatSign, _adobe, until: DateTimeOffset.Now.AddSeconds(3));
        var file = Signed(seal);
        System.Threading.Thread.Sleep(4000);

        var report = Check(file);

        report.Severity.Should().Be(NoticeSeverity.Warning);
        report.Title.Should().Be("Sealed by Acrobat Sign, certificate expired");
        report.Message.Should().StartWith("The file has not changed since Acrobat Sign sealed it, but the seal's certificate expired on ")
            .And.EndWith("The seal does not show who signed.");
    }

    [Fact]
    public void ASealedFileThatWasAddedTo_IsAWarning()
    {
        using var seal = Certificate(DocuSign, _public);
        var file = Signed(seal);
        File.AppendAllText(file, "\n% more\n");

        var report = Check(file);

        report.Severity.Should().Be(NoticeSeverity.Warning);
        report.Title.Should().Be("Sealed by DocuSign, then added to");
        report.Message.Should().StartWith("Something was added to the file after DocuSign sealed it.");
    }

    [Fact]
    public void APersonWhoSignsASealedFile_IsNamedBesideTheSeal()
    {
        using var seal = Certificate(DocuSign, _public);
        using var ann = Certificate("CN=Ann Lee", _public);
        var both = Path.Combine(_dir, "both.pdf");
        new SignatureApplicationService().SignFile(Signed(seal), both, ann, new SignatureApplicationOptions { FieldName = "Ann" });

        var report = Check(both);

        report.Title.Should().Be("Signed by Ann Lee, sealed by DocuSign");
        report.Signatures[0].Sentence.Should().Be("What DocuSign sealed has not changed. The seal does not show who signed.");
    }

    [Fact]
    public void TheShippedAdobeRoot_IsTheOneInRealFiles()
    {
        using var root = PlatformSeals.LoadAdobeRoot();

        root.GetCertHashString(HashAlgorithmName.SHA256).Should().Be("458E0E219698B18D2D4093D6336A12547953A54C05DD967C3A5A268B772D1B22");
        root.HasPrivateKey.Should().BeFalse();
    }

    private SignatureReport Check(string path) => new(new SignatureVerificationService(
        trustEvaluator: new UserTrustEvaluator(_known, new SignatureTrustEvaluator([_public]), [_adobe])).VerifySignatures(path));

    private static CertificateSignatureItem Row(SignatureReport report) =>
        new CertificateSignaturesDialogViewModel(report, _ => "", _ => null).Items.Single();

    private string Signed(X509Certificate2 certificate)
    {
        var plain = Path.Combine(_dir, "contract.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(plain, "A contract");
        var signed = Path.Combine(_dir, $"{Guid.NewGuid():N}.pdf");
        new SignatureApplicationService().SignFile(plain, signed, certificate, new SignatureApplicationOptions { FieldName = "Seal" });
        return signed;
    }

    private static X509Certificate2 Certificate(
        string subject, X509Certificate2? issuer = null, bool isIssuer = false, DateTimeOffset? until = null)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(isIssuer
            ? new X509BasicConstraintsExtension(true, false, 0, true)
            : new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        var now = DateTimeOffset.Now;
        using var made = issuer == null
            ? request.CreateSelfSigned(now.AddDays(-60), now.AddDays(400))
            : request.Create(issuer, now.AddDays(-30), until ?? now.AddDays(300), RandomNumberGenerator.GetBytes(8));
        if (made.HasPrivateKey)
            return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12, "x"), "x", X509KeyStorageFlags.Exportable);
        using var withKey = made.CopyWithPrivateKey(key);
        return X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pkcs12, "x"), "x", X509KeyStorageFlags.Exportable);
    }
}
