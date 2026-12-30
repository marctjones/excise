using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using AwesomeAssertions;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.Core.Document.Signing;
using Excise.Core.Writing;
using Excise.Objects.Primitives;
using Excise.Signatures;
using Org.BouncyCastle.Asn1;
using Org.BouncyCastle.Asn1.Cms;
using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Cms;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Operators;
using Org.BouncyCastle.Math;
using Org.BouncyCastle.Ocsp;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Tsp;
using Org.BouncyCastle.Utilities.Collections;
using Org.BouncyCastle.X509;
using Xunit;
using BcCertificate = Org.BouncyCastle.X509.X509Certificate;

namespace Excise.App.Tests.Unit;

/// <summary>
/// Timestamps and saved answers about cancelled certificates inside a file: what they change, and what a
/// forged one must not.
/// </summary>
public sealed class SignatureEvidenceTests : IDisposable
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    // Keys take time to make, so the tests share them.
    private static readonly Lazy<Identity> Issuer = new(() => new Identity("CN=Issuer", null, isIssuer: true));
    private static readonly Lazy<Identity> Ann = new(() => new Identity("CN=Ann Lee", Issuer.Value));
    private static readonly Lazy<Identity> ExpiredAnn = new(() => new Identity("CN=Ann Lee", Issuer.Value, until: Now.AddDays(-1)));
    private static readonly Lazy<Identity> Stranger = new(() => new Identity("CN=Issuer", null, isIssuer: true));
    private static readonly Lazy<Identity> Clock = new(() => new Identity("CN=Time Service", Issuer.Value, purpose: "1.3.6.1.5.5.7.3.8"));

    private readonly string _dir = Directory.CreateTempSubdirectory("excise-evidence-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    // ── what follows the last signature ─────────────────────────────────────

    [Fact]
    public void EvidenceAddedAfterTheLastSignature_IsNoAddition()
    {
        var report = Check(AddTo(Signed(Ann.Value), WithStore(crl: Crl(Issuer.Value))));

        report.Severity.Should().Be(NoticeSeverity.Success);
        report.Title.Should().Be("Signed by Ann Lee");
        report.Message.Should().Be("What was signed has not changed.");
    }

    [Fact]
    public void EvidenceTogetherWithContent_IsAnAddition()
    {
        var path = AddTo(Signed(Ann.Value), update =>
        {
            WithStore(crl: Crl(Issuer.Value))(update);
            var page = update.Document.GetPage(1).Dictionary;
            page["Contents"] = update.Document.AddIndirectObject(new PdfStream(Encoding.ASCII.GetBytes("BT ET")));
            update.Include(page);
        });

        Check(path).Signatures[0].Finding.Should().Be(SignatureFinding.AddedTo);
    }

    [Theory]
    [InlineData("\n% a note\n")]
    [InlineData("\n9 0 obj\n<< /Type /Page >>\nendobj\nstartxref\n0\n%%EOF\n")]
    [InlineData("\n%%EOF\n")]
    public void LooseBytesAtTheEnd_AreAnAddition(string tail)
    {
        var path = Signed(Ann.Value);
        File.AppendAllText(path, tail);

        Check(path).Signatures[0].Finding.Should().Be(SignatureFinding.AddedTo);
    }

    // ── timestamps ──────────────────────────────────────────────────────────

    [Fact]
    public void ATrustedTimestamp_KeepsASignatureGoodAfterItsCertificateExpired()
    {
        var signed = Signed(ExpiredAnn.Value, claimed: Now.AddDays(-20));
        Check(signed).Signatures[0].Finding.Should().Be(SignatureFinding.CertificateExpired);

        var report = Check(Stamp(signed, Clock.Value, Now.AddDays(-19)));

        report.Severity.Should().Be(NoticeSeverity.Success);
        Row(report).Evidence.Should().StartWith("Dated ").And.EndWith("by Time Service.");
    }

    [Fact]
    public void ATimestampFromAfterTheExpiry_ProvesNothing() =>
        Check(Stamp(Signed(ExpiredAnn.Value, claimed: Now.AddDays(-20)), Clock.Value, Now.AddHours(-1)))
            .Signatures[0].Finding.Should().Be(SignatureFinding.CertificateExpired);

    [Fact]
    public void ATimestampFromSomeoneUnknown_IsOnlyAClaim()
    {
        var clock = new Identity("CN=Time Service", Stranger.Value, purpose: "1.3.6.1.5.5.7.3.8");
        var report = Check(Stamp(Signed(ExpiredAnn.Value, claimed: Now.AddDays(-20)), clock, Now.AddDays(-19)));

        report.Signatures[0].Finding.Should().Be(SignatureFinding.CertificateExpired);
        Row(report).Evidence.Should().EndWith("a timestamp service this computer does not recognise.");
    }

    [Fact]
    public void ATimestampOfAnotherSignature_IsIgnored()
    {
        var report = Check(Stamp(Signed(ExpiredAnn.Value, claimed: Now.AddDays(-20)), Clock.Value, Now.AddDays(-19), ofSomethingElse: true));

        report.Signatures[0].Finding.Should().Be(SignatureFinding.CertificateExpired);
        Row(report).Evidence.Should().BeEmpty();
    }

    // ── cancelled certificates ──────────────────────────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ACancelledCertificate_IsSaid(bool byOcsp)
    {
        var cancelled = Now.AddDays(-5);
        var report = Check(AddTo(Signed(Ann.Value), byOcsp
            ? WithStore(ocsp: Ocsp(Issuer.Value, Ann.Value, cancelled))
            : WithStore(crl: Crl(Issuer.Value, Ann.Value, cancelled))));

        report.Severity.Should().Be(NoticeSeverity.Warning);
        report.Title.Should().Be("Signed, certificate cancelled");
        report.Message.Should().Contain("Ann Lee's certificate was cancelled by its issuer on");
        Row(report).CanTrust.Should().BeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ACertificateThatWasNotCancelled_IsSaidInTheDetails(bool byOcsp)
    {
        var report = Check(AddTo(Signed(Ann.Value), byOcsp
            ? WithStore(ocsp: Ocsp(Issuer.Value, Ann.Value)) : WithStore(crl: Crl(Issuer.Value))));

        report.Severity.Should().Be(NoticeSeverity.Success);
        Row(report).Evidence.Should().Contain("had not been cancelled on");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnAnswerTheIssuerDidNotSign_IsIgnored(bool byOcsp)
    {
        // Same name, another key.
        var report = Check(AddTo(Signed(Ann.Value), byOcsp
            ? WithStore(ocsp: Ocsp(Issuer.Value, Ann.Value, signer: Stranger.Value)) : WithStore(crl: Crl(Stranger.Value))));

        Row(report).Evidence.Should().BeEmpty();
    }

    [Fact]
    public void AResponder_MustHoldTheIssuersPermission()
    {
        var responder = new Identity("CN=Responder", Issuer.Value, purpose: "1.3.6.1.5.5.7.3.9");
        Row(Check(AddTo(Signed(Ann.Value), WithStore(ocsp: Ocsp(Issuer.Value, Ann.Value, signer: responder)))))
            .Evidence.Should().Contain("had not been cancelled");
        // Ann has a certificate from the same issuer, but not for this.
        Row(Check(AddTo(Signed(Ann.Value), WithStore(ocsp: Ocsp(Issuer.Value, Ann.Value, signer: Ann.Value)))))
            .Evidence.Should().BeEmpty();
    }

    [Fact]
    public void ASignatureProvenOlderThanTheCancellation_StaysGood()
    {
        var stamped = Stamp(Signed(Ann.Value), Clock.Value, Now.AddDays(-9));
        var report = Check(AddTo(stamped, WithStore(crl: Crl(Issuer.Value, Ann.Value, Now.AddDays(-5)))));

        report.Severity.Should().Be(NoticeSeverity.Success);
        Row(report).Evidence.Should().Contain("after the signature was made");
    }

    [Fact]
    public void DamagedEvidence_IsAsIfThereWereNone()
    {
        var report = Check(AddTo(Signed(Ann.Value), WithStore(crl: [1, 2, 3], ocsp: [48, 3, 10, 1, 0])));

        report.Severity.Should().Be(NoticeSeverity.Success);
        Row(report).Evidence.Should().BeEmpty();
    }

    // ── a service's own date ────────────────────────────────────────────────

    private const string DocuSign = "CN=\"DocuSign, Inc.\", O=\"DocuSign, Inc.\"";
    private static readonly Lazy<Identity> ExpiredSeal = new(() => new Identity(DocuSign, Issuer.Value, until: Now.AddDays(-1)));

    [Fact]
    public void AnExpiredSeal_WithTheIssuersListFromThatWeek_StaysGood_AndSaysWhoseDateItIs()
    {
        var report = CheckSeal(Sealed(ExpiredSeal.Value, -20, ListFrom(-21)));

        report.Severity.Should().Be(NoticeSeverity.Success);
        report.Title.Should().Be("Sealed by DocuSign");
        report.Message.Should().Be("The file has not changed since DocuSign sealed it. The seal does not show who signed.");
        Row(report).Evidence.Should().Contain("The date is DocuSign's own. Its certificate expired later, on ");
    }

    [Theory]
    [InlineData("no list")]
    [InlineData("a list from later")]
    [InlineData("a list that had run out")]
    [InlineData("a list without an end")]
    [InlineData("a list from someone with the issuer's name")]
    [InlineData("a list outside the seal")]
    [InlineData("a second list that names it")]
    [InlineData("a date before the certificate")]
    [InlineData("a date after it expired")]
    [InlineData("another date in the file")]
    [InlineData("a timestamp from after it expired")]
    public void AnExpiredSeal_WithSomethingMissingOrAgainstIt_IsAWarning(string what)
    {
        var seal = ExpiredSeal.Value;
        var path = what switch
        {
            "no list" => Sealed(seal, -20),
            "a list from later" => Sealed(seal, -20, ListFrom(-19)),
            "a list that had run out" => Sealed(seal, -20, ListFrom(-40)),
            "a list without an end" => Sealed(seal, -20, Crl(Issuer.Value, from: -21, until: null)),
            "a list from someone with the issuer's name" => Sealed(seal, -20, Crl(Stranger.Value, from: -21, until: -14)),
            "a list outside the seal" => AddTo(Sealed(seal, -20), WithStore(crl: ListFrom(-21))),
            "a second list that names it" => Sealed(seal, -20, ListFrom(-21), Crl(Issuer.Value, seal, Now.AddDays(-30), from: -21, until: -14)),
            "a date before the certificate" => Sealed(seal, -500, ListFrom(-501)),
            "a date after it expired" => Sealed(seal, 0, ListFrom(-3)),
            "another date in the file" => Sealed(seal, -20, 0, [ListFrom(-21)]),
            "a timestamp from after it expired" => Stamp(Sealed(seal, -20, ListFrom(-21)), Clock.Value, Now.AddHours(-1)),
            _ => throw new ArgumentOutOfRangeException(nameof(what)),
        };

        var report = CheckSeal(path);

        report.Severity.Should().Be(NoticeSeverity.Warning);
        report.Title.Should().BeOneOf("Sealed by DocuSign, certificate expired", "Sealed by DocuSign, certificate cancelled",
            "Signature could not be checked"); // A date outside the certificate's life is not checked further.
        Row(report).Evidence.Should().NotContain("own");
    }

    [Fact]
    public void AnExpiredSeal_WhoseCertificateWasCancelled_IsAWarning_EvenIfThatCameLater()
    {
        var path = AddTo(Sealed(ExpiredSeal.Value, -20, ListFrom(-21)), WithStore(crl: Crl(Issuer.Value, ExpiredSeal.Value, Now.AddDays(-10))));

        CheckSeal(path).Title.Should().Be("Sealed by DocuSign, certificate cancelled");
    }

    [Fact]
    public void APersonsOwnDate_IsNeverEnough() =>
        CheckSeal(Sealed(ExpiredAnn.Value, -20, ListFrom(-21))).Signatures[0].Finding.Should().Be(SignatureFinding.CertificateExpired);

    [Fact]
    public void ABorrowedName_GetsNothingFromItsOwnList()
    {
        var forged = new Identity(DocuSign, Stranger.Value, until: Now.AddDays(-1));

        var report = CheckSeal(Sealed(forged, -20, Crl(Stranger.Value, from: -21, until: -14)));

        report.Severity.Should().Be(NoticeSeverity.Warning);
        report.Title.Should().NotContain("Sealed");
    }

    [Fact]
    public void AnExpiredSeal_OnAChangedFile_DoesNotMatch()
    {
        var path = Sealed(ExpiredSeal.Value, -20, ListFrom(-21));
        var bytes = File.ReadAllBytes(path);
        bytes[7] ^= 1; // The version in the first line.
        File.WriteAllBytes(path, bytes);

        CheckSeal(path).Severity.Should().Be(NoticeSeverity.Error);
    }

    private static byte[] ListFrom(int day) => Crl(Issuer.Value, from: day, until: day + 7);

    private string Sealed(Identity who, int day, params byte[][] list) => Sealed(who, day, day, list);

    private string Sealed(Identity who, int day, int statedDay, params byte[][] lists) =>
        Signed(who, Now.AddDays(day), Now.AddDays(statedDay), lists);

    private static SignatureReport CheckSeal(string path) => new(new SignatureVerificationService(trustEvaluator: new UserTrustEvaluator(
        new KnownCertificates(Microsoft.Extensions.Logging.Abstractions.NullLogger<KnownCertificates>.Instance),
        new SignatureTrustEvaluator([Issuer.Value.Platform]))).VerifySignatures(path));

    // ── helpers ─────────────────────────────────────────────────────────────

    private static SignatureReport Check(string path) => new(new SignatureVerificationService(
        trustEvaluator: new SignatureTrustEvaluator([Issuer.Value.Platform])).VerifySignatures(path));

    private static CertificateSignatureItem Row(SignatureReport report) =>
        new CertificateSignaturesDialogViewModel(report, _ => "", _ => null).Items[0];

    private string NewPath() => Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".pdf");

    private string Signed(Identity who, DateTimeOffset? claimed = null, DateTimeOffset? stated = null, params byte[][] lists)
    {
        var (unsigned, path) = (NewPath(), NewPath());
        TestPdfGenerator.CreateSimpleTextPdf(unsigned, "A contract");
        // Excise signs with the clock's time, so a signature from the past is made here.
        new SignatureApplicationService().SignFile(
            unsigned, path, claimed == null ? who.Platform : Ann.Value.Platform, new SignatureApplicationOptions { FieldName = "Ann" });
        if (claimed is not { } time)
            return path;
        return ReplaceSignature(path, (_, bytes, start, end) =>
        {
            if (stated is { } date)
            {
                var key = Encoding.Latin1.GetString(bytes).IndexOf("/M (D:", StringComparison.Ordinal);
                key.Should().BePositive();
                Encoding.ASCII.GetBytes(date.UtcDateTime.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture)).CopyTo(bytes, key + 6);
            }
            var attributes = new Asn1EncodableVector(new Org.BouncyCastle.Asn1.Cms.Attribute(
                CmsAttributes.SigningTime, new DerSet(new Org.BouncyCastle.Asn1.Cms.Time(time.UtcDateTime))));
            if (lists.Length > 0)
                attributes.Add(new Org.BouncyCastle.Asn1.Cms.Attribute(new DerObjectIdentifier("1.2.840.113583.1.1.8"),
                    new DerSet(new DerSequence(new DerTaggedObject(0, new DerSequence(lists.Select(l => (Asn1Encodable)Asn1Object.FromByteArray(l)).ToArray()))))));
            var generator = new CmsSignedDataGenerator();
            generator.AddSigner(who.Key, who.Bc, CmsSignedGenerator.DigestSha256, new Org.BouncyCastle.Asn1.Cms.AttributeTable(new DerSet(attributes)), null);
            generator.AddCertificates(CollectionUtilities.CreateStore(lists.Length > 0 ? [who.Bc, Issuer.Value.Bc] : new[] { who.Bc }));
            return generator.Generate(new CmsProcessableByteArray([.. bytes.AsSpan(0, start), .. bytes.AsSpan(end)]), false).GetEncoded(Asn1Encodable.Der);
        });
    }

    /// <summary>Write another signature into the room for it, which the signature does not cover.</summary>
    private string ReplaceSignature(string signed, Func<CmsSignedData, byte[], int, int, byte[]> replace)
    {
        var bytes = File.ReadAllBytes(signed);
        var text = Encoding.Latin1.GetString(bytes);
        var start = text.IndexOf("/Contents <", StringComparison.Ordinal) + "/Contents ".Length;
        var end = text.IndexOf('>', start) + 1;
        var cms = new CmsSignedData(SignatureContentsReader.Read(Convert.FromHexString(text.AsSpan(start + 1, end - start - 2))).CmsBytes);
        var hex = Convert.ToHexString(replace(cms, bytes, start, end)).PadRight(end - start - 2, '0');
        hex.Length.Should().Be(end - start - 2, "it must fit");
        Encoding.Latin1.GetBytes(hex).CopyTo(bytes, start + 1);
        var path = NewPath();
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private string AddTo(string signed, Action<PdfIncrementalUpdate> change)
    {
        var path = NewPath();
        using var update = PdfIncrementalUpdate.Open(File.OpenRead(signed));
        change(update);
        using var file = File.Create(path);
        update.WriteTo(file);
        return path;
    }

    private static Action<PdfIncrementalUpdate> WithStore(byte[]? crl = null, byte[]? ocsp = null) => update =>
    {
        PdfArray One(byte[] data) => [update.Document.AddIndirectObject(new PdfStream(data))];
        var store = new PdfDictionary { ["Certs"] = One(Issuer.Value.Bc.GetEncoded()) };
        if (crl != null)
            store["CRLs"] = One(crl);
        if (ocsp != null)
            store["OCSPs"] = One(ocsp);
        update.Document.Catalog["DSS"] = store;
        update.Include(update.Document.Catalog);
    };

    private static byte[] Crl(Identity issuer, Identity? cancelled = null, DateTimeOffset on = default, int from = -1, int? until = 6)
    {
        var generator = new X509V2CrlGenerator();
        generator.SetIssuerDN(issuer.Bc.SubjectDN);
        generator.SetThisUpdate(Now.AddDays(from).UtcDateTime);
        if (until is { } end)
            generator.SetNextUpdate(Now.AddDays(end).UtcDateTime);
        if (cancelled != null)
            generator.AddCrlEntry(cancelled.Bc.SerialNumber, on.UtcDateTime, CrlReason.CessationOfOperation);
        return generator.Generate(new Asn1SignatureFactory("SHA256WITHRSA", issuer.Key)).GetEncoded();
    }

    private static byte[] Ocsp(Identity issuer, Identity about, DateTimeOffset? cancelled = null, Identity? signer = null)
    {
        signer ??= issuer;
        var generator = new BasicOcspRespGenerator(new RespID(signer.Bc.SubjectDN));
        generator.AddResponse(new CertificateID(CertificateID.DigestSha1, issuer.Bc, about.Bc.SerialNumber),
            cancelled is { } on ? new Org.BouncyCastle.Ocsp.RevokedStatus(on.UtcDateTime, CrlReason.CessationOfOperation) : null,
            Now.AddDays(-1).UtcDateTime, Now.AddDays(6).UtcDateTime, null);
        var basic = generator.Generate("SHA256WITHRSA", signer.Key, [signer.Bc], Now.AddDays(-1).UtcDateTime);
        return new OCSPRespGenerator().Generate(OCSPRespGenerator.Successful, basic).GetEncoded();
    }

    private string Stamp(string signed, Identity clock, DateTimeOffset time, bool ofSomethingElse = false) => ReplaceSignature(signed, (cms, _, _, _) =>
    {
        var signer = cms.GetSignerInfos().GetSigners().Single();
        var requests = new TimeStampRequestGenerator();
        requests.SetCertReq(true);
        var request = requests.Generate(TspAlgorithms.Sha256,
            SHA256.HashData(ofSomethingElse ? [1] : signer.GetSignature()), BigInteger.One);
        var generator = new TimeStampTokenGenerator(clock.Key, clock.Bc, TspAlgorithms.Sha256, "1.2.3");
        generator.SetCertificates(CollectionUtilities.CreateStore([clock.Bc]));
        var token = generator.Generate(request, BigInteger.One, time.UtcDateTime).ToCmsSignedData().GetEncoded();

        var attribute = new Org.BouncyCastle.Asn1.Cms.Attribute(
            Org.BouncyCastle.Asn1.Pkcs.PkcsObjectIdentifiers.IdAASignatureTimeStampToken, new DerSet(Asn1Object.FromByteArray(token)));
        return CmsSignedData.ReplaceSigners(cms, new SignerInformationStore(SignerInformation.ReplaceUnsignedAttributes(
            signer, new Org.BouncyCastle.Asn1.Cms.AttributeTable(new DerSet(attribute))))).GetEncoded(Asn1Encodable.Der);
    });

    private sealed class Identity
    {
        internal Identity(string subject, Identity? issuer, bool isIssuer = false, string? purpose = null, DateTimeOffset? until = null)
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            if (isIssuer)
            {
                request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
                request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
            }
            if (purpose != null)
                request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(purpose)], critical: true));
            using var made = issuer == null
                ? request.CreateSelfSigned(Now.AddDays(-400), Now.AddDays(400))
                : request.Create(issuer.Platform, Now.AddDays(-300), until ?? Now.AddDays(300), RandomNumberGenerator.GetBytes(8).Select((b, i) => i == 0 ? (byte)(b & 0x7F | 1) : b).ToArray());
            using var withKey = made.HasPrivateKey ? X509CertificateLoader.LoadCertificate(made.RawData).CopyWithPrivateKey(key) : made.CopyWithPrivateKey(key);
            Platform = X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pkcs12, "x"), "x", X509KeyStorageFlags.Exportable);
            Bc = new X509CertificateParser().ReadCertificate(Platform.RawData);
            Key = DotNetUtilities.GetRsaKeyPair(key).Private;
        }

        internal X509Certificate2 Platform { get; }
        internal BcCertificate Bc { get; }
        internal AsymmetricKeyParameter Key { get; }
    }
}
