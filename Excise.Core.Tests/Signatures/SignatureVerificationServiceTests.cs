using AwesomeAssertions;
using Org.BouncyCastle.Asn1;
using Org.BouncyCastle.Cms;
using Org.BouncyCastle.Crypto.Operators;
using Org.BouncyCastle.Security;
using Excise.Core.Signatures;
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Xunit;
using Asn1Cms = Org.BouncyCastle.Asn1.Cms;

namespace Excise.Core.Tests.Signatures;

/// <summary>
/// Unit tests for SignatureVerificationService.
/// Tests signature result objects and edge cases.
/// </summary>
public class SignatureVerificationServiceTests
{
    private const int SignaturePlaceholderByteCount = 8192;
    private const int SignaturePlaceholderHexLength = SignaturePlaceholderByteCount * 2;
    private static readonly string SignaturePlaceholderHex = new('F', SignaturePlaceholderHexLength);

    private readonly SignatureVerificationService _service;

    public SignatureVerificationServiceTests()
    {
        _service = new SignatureVerificationService();
    }

    // ========================================================================
    // SIGNATURE VERIFICATION RESULT TESTS
    // ========================================================================

    /// <summary>
    /// A result nobody has filled in must read as "not verified", never as a pass.
    /// These defaults are the fail-closed half of the verdict: a producer that
    /// forgets to set a field cannot accidentally produce a valid or trusted result.
    /// </summary>
    [Theory]
    [InlineData(nameof(SignatureVerificationResult.IsValid), false)]
    [InlineData(nameof(SignatureVerificationResult.CoversWholeDocument), false)]
    [InlineData(nameof(SignatureVerificationResult.ByteRangeStructureChecked), false)]
    [InlineData(nameof(SignatureVerificationResult.ByteRangeStructureValid), false)]
    [InlineData(nameof(SignatureVerificationResult.ByteRangeIntegrityChecked), false)]
    [InlineData(nameof(SignatureVerificationResult.ByteRangeIntegrityValid), false)]
    [InlineData(nameof(SignatureVerificationResult.State), SignatureVerificationState.Indeterminate)]
    [InlineData(nameof(SignatureVerificationResult.TrustStatus), SignatureTrustStatus.NotEvaluated)]
    public void SignatureVerificationResult_DefaultsFailClosed(string property, object expected)
    {
        var actual = typeof(SignatureVerificationResult).GetProperty(property)!
            .GetValue(new SignatureVerificationResult());

        actual.Should().Be(expected);
    }

    // ========================================================================
    // VERIFY SIGNATURES - ERROR HANDLING
    // ========================================================================

    [Fact]
    public void VerifySignatures_NonExistentFile_ReturnsErrorResult()
    {
        var results = _service.VerifySignatures("/nonexistent/file.pdf");

        results.Should().NotBeNull();
        results.Should().HaveCount(1);
        results[0].IsValid.Should().BeFalse();
        results[0].StatusMessage.Should().StartWith("Error:");
    }

    [Fact]
    public void VerifySignatures_NullPath_ReturnsErrorResult()
    {
        var results = _service.VerifySignatures(null!);

        results.Should().NotBeNull();
        results.Should().HaveCount(1);
        results[0].IsValid.Should().BeFalse();
    }

    [Fact]
    public void SignatureVerificationService_ReportsProgressToTheDiagnosticsCallback()
    {
        var messages = new List<string>();
        var service = new SignatureVerificationService(messages.Add);

        var path = Path.Combine(Path.GetTempPath(), $"excise-sigdiag-{Guid.NewGuid():N}.pdf");
        try
        {
            using (var document = Excise.Core.Document.PdfDocument.CreateNew())
            {
                document.Pages.AddBlank(300, 400);
                document.Save(path);
            }

            service.VerifySignatures(path);
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }

        messages.Should().Contain(m => m.Contains("Verifying signatures for"));
    }

    // ========================================================================
    // VERIFY SIGNATURES - PDF STRUCTURE TESTS
    // ========================================================================

    [Fact]
    public void VerifySignatures_PdfWithNoAcroForm_ReturnsEmptyList()
    {
        var pdfBytes = MakePdfWithoutAcroForm();
        var pdfPath = WriteTempPdf(pdfBytes);

        try
        {
            var results = _service.VerifySignatures(pdfPath);

            results.Should().NotBeNull();
            results.Should().BeEmpty();
        }
        finally
        {
            File.Delete(pdfPath);
        }
    }

    [Fact]
    public void VerifySignatures_PdfWithAcroFormNoFields_ReturnsEmptyList()
    {
        var pdfBytes = MakePdfWithAcroFormNoFields();
        var pdfPath = WriteTempPdf(pdfBytes);

        try
        {
            var results = _service.VerifySignatures(pdfPath);

            results.Should().NotBeNull();
            results.Should().BeEmpty();
        }
        finally
        {
            File.Delete(pdfPath);
        }
    }

    [Fact]
    public void VerifySignatures_PdfWithNonSigField_ReturnsEmptyList()
    {
        var pdfBytes = MakePdfWithNonSigField();
        var pdfPath = WriteTempPdf(pdfBytes);

        try
        {
            var results = _service.VerifySignatures(pdfPath);

            results.Should().NotBeNull();
            results.Should().BeEmpty();
        }
        finally
        {
            File.Delete(pdfPath);
        }
    }

    [Fact]
    public void VerifySignatures_PdfWithUnsignedSigField_ReturnsEmptyList()
    {
        var pdfBytes = MakePdfWithUnsignedSigField();
        var pdfPath = WriteTempPdf(pdfBytes);

        try
        {
            var results = _service.VerifySignatures(pdfPath);

            results.Should().NotBeNull();
            results.Should().BeEmpty();
        }
        finally
        {
            File.Delete(pdfPath);
        }
    }

    [Fact]
    public void VerifySignatures_PdfWithSigFieldInvalidByteRange_ReturnsFailedResult()
    {
        var pdfBytes = MakePdfWithInvalidByteRange();
        var pdfPath = WriteTempPdf(pdfBytes);

        try
        {
            var results = _service.VerifySignatures(pdfPath);

            results.Should().NotBeNull();
            results.Should().HaveCount(1);
            results[0].IsValid.Should().BeFalse();
            results[0].StatusMessage.Should().Contain("ByteRange");
            results[0].SignatureName.Should().Be("TestSig");
            results[0].ByteRangeStructureChecked.Should().BeTrue();
            results[0].ByteRangeStructureValid.Should().BeFalse();
            results[0].ByteRangeIntegrityChecked.Should().BeFalse();
            results[0].ByteRangeIntegrityValid.Should().BeFalse();
        }
        finally
        {
            File.Delete(pdfPath);
        }
    }

    [Fact]
    public void VerifySignatures_PdfWithSigFieldEmptyContents_ReturnsFailedResult()
    {
        var pdfBytes = MakePdfWithEmptyContents();
        var pdfPath = WriteTempPdf(pdfBytes);

        try
        {
            var results = _service.VerifySignatures(pdfPath);

            results.Should().NotBeNull();
            results.Should().HaveCount(1);
            results[0].IsValid.Should().BeFalse();
            results[0].StatusMessage.Should().Contain("Empty");
            results[0].SignatureName.Should().Be("TestSig");
        }
        finally
        {
            File.Delete(pdfPath);
        }
    }

    [Fact]
    public void VerifySignatures_PdfWithSigFieldInvalidSignatureBytes_ReturnsErrorResult()
    {
        var pdfBytes = MakePdfWithInvalidSignatureBytes();
        var pdfPath = WriteTempPdf(pdfBytes);

        try
        {
            var results = _service.VerifySignatures(pdfPath);

            results.Should().NotBeNull();
            results.Should().HaveCount(1);
            results[0].IsValid.Should().BeFalse();
            results[0].SignatureName.Should().Be("TestSig");
            results[0].ByteRangeStructureChecked.Should().BeTrue();
            results[0].ByteRangeStructureValid.Should().BeTrue();
            results[0].ByteRangeIntegrityChecked.Should().BeFalse();
            results[0].ByteRangeIntegrityValid.Should().BeFalse();
            // #1494: the bytes are rejected by the ASN.1 reader before any CMS parse, and the
            // message now names that instead of the opaque "BouncyCastle verification failed"
            // this asserted before. Same verdict, same unchecked integrity — a specific reason.
            results[0].StatusMessage.Should().Contain("Invalid signature content");
            results[0].State.Should().Be(SignatureVerificationState.Indeterminate);
        }
        finally
        {
            File.Delete(pdfPath);
        }
    }

    [Fact]
    public void VerifySignatures_PdfWithValidDetachedCmsAndByteRange_ReturnsValidResult()
    {
        var pdfBytes = MakePdfWithValidDetachedCmsSignature();
        var pdfPath = WriteTempPdf(pdfBytes);

        try
        {
            var results = _service.VerifySignatures(pdfPath);

            results.Should().NotBeNull();
            results.Should().HaveCount(1);
            results[0].IsValid.Should().BeTrue();
            results[0].SignatureName.Should().Be("TestSig");
            results[0].SignedBy.Should().Contain("PDFe Test Signer");
            results[0].ByteRangeStructureChecked.Should().BeTrue();
            results[0].ByteRangeStructureValid.Should().BeTrue();
            results[0].ByteRangeIntegrityChecked.Should().BeTrue();
            results[0].ByteRangeIntegrityValid.Should().BeTrue();
            results[0].CoversWholeDocument.Should().BeTrue();
            results[0].StatusMessage.Should().Contain("ByteRange digest matches");
        }
        finally
        {
            File.Delete(pdfPath);
        }
    }

    /// <summary>#2590: Adobe's form designer files signature fields under subforms.</summary>
    [Theory]
    [InlineData("", "/FT /Sig ")]
    [InlineData("/FT /Sig ", "")]
    public void VerifySignatures_SignatureInsideAFieldGroup_IsCheckedUnderItsFullName(string groupType, string fieldType)
    {
        var pdf = MakePdfWithSignaturePlaceholder(
            field: $"<< {fieldType}/T (TestSig) /Parent 7 0 R /V 6 0 R >>",
            group: $"<< {groupType}/T (form1) /Kids [5 0 R] >>");
        var pdfPath = WriteTempPdf(SignPlaceholder(pdf, TestCertificateFactory.CreateSelfSigned()));

        try
        {
            var results = _service.VerifySignatures(pdfPath);

            results.Should().ContainSingle();
            results[0].SignatureName.Should().Be("form1.TestSig");
            results[0].IsValid.Should().BeTrue(results[0].StatusMessage);
        }
        finally
        {
            File.Delete(pdfPath);
        }
    }

    [Fact]
    public void VerifySignatures_PdfWithTamperedSignedBytes_ReturnsDigestMismatch()
    {
        var pdfBytes = MakePdfWithValidDetachedCmsSignature();
        ReplaceAsciiMarker(pdfBytes, "ORIGINAL", "TAMPERED");
        var pdfPath = WriteTempPdf(pdfBytes);

        try
        {
            var results = _service.VerifySignatures(pdfPath);

            results.Should().NotBeNull();
            results.Should().HaveCount(1);
            results[0].IsValid.Should().BeFalse();
            results[0].SignatureName.Should().Be("TestSig");
            results[0].ByteRangeStructureChecked.Should().BeTrue();
            results[0].ByteRangeStructureValid.Should().BeTrue();
            results[0].ByteRangeIntegrityChecked.Should().BeTrue();
            results[0].ByteRangeIntegrityValid.Should().BeFalse();
            results[0].CoversWholeDocument.Should().BeTrue();
            results[0].StatusMessage.Should().Contain("ByteRange digest mismatch");
        }
        finally
        {
            File.Delete(pdfPath);
        }
    }

    [Fact]
    public void VerifySignatures_ByteRangeGapWithExtraUnsignedByte_ReturnsInvalidByteRange()
    {
        var pdfText = MakePdfWithInvalidByteRangeGap();
        var pdfPath = WriteTempPdf(Encoding.Latin1.GetBytes(pdfText));

        try
        {
            var results = _service.VerifySignatures(pdfPath);

            results.Should().NotBeNull();
            results.Should().HaveCount(1);
            results[0].IsValid.Should().BeFalse();
            results[0].SignatureName.Should().Be("TestSig");
            results[0].ByteRangeStructureChecked.Should().BeTrue();
            results[0].ByteRangeStructureValid.Should().BeFalse();
            results[0].ByteRangeIntegrityChecked.Should().BeFalse();
            results[0].ByteRangeIntegrityValid.Should().BeFalse();
            results[0].StatusMessage.Should().Contain("Contents value does not exactly match");
        }
        finally
        {
            File.Delete(pdfPath);
        }
    }

    // ========================================================================
    // TRUST-CHAIN VALIDATION AND CONSOLIDATED STATES (#466)
    // All trust anchors are generated in-process and injected via
    // SignatureTrustEvaluator's custom trust store, so these assertions are
    // deterministic and never depend on the machine trust store or network.
    // ========================================================================

    private static SignatureVerificationService CreateServiceWithTrustAnchors(
        params Org.BouncyCastle.X509.X509Certificate[] anchors)
    {
        var anchorCertificates = new List<X509Certificate2>();
        foreach (var anchor in anchors)
        {
            anchorCertificates.Add(X509CertificateLoader.LoadCertificate(anchor.GetEncoded()));
        }

        return new SignatureVerificationService(
            null,
            new SignatureTrustEvaluator(anchorCertificates));
    }

    [Fact]
    public void VerifySignatures_ValidSelfSignedSignature_EmptyTrustStore_IsValidButUntrusted()
    {
        var pdfBytes = MakePdfWithValidDetachedCmsSignature(TestCertificateFactory.CreateSelfSigned());
        var pdfPath = WriteTempPdf(pdfBytes);
        var service = CreateServiceWithTrustAnchors(); // custom trust store with no anchors

        try
        {
            var results = service.VerifySignatures(pdfPath);

            results.Should().HaveCount(1);
            results[0].IsValid.Should().BeTrue("the CMS signature itself is cryptographically valid");
            results[0].ByteRangeIntegrityValid.Should().BeTrue();
            results[0].TrustStatus.Should().Be(SignatureTrustStatus.Untrusted,
                "a self-signed certificate must not be reported as trusted");
            results[0].State.Should().Be(SignatureVerificationState.ValidUntrusted);
        }
        finally
        {
            File.Delete(pdfPath);
        }
    }

    [Fact]
    public void VerifySignatures_ValidSignatureChainedToConfiguredRoot_IsValidAndTrusted()
    {
        var identity = TestCertificateFactory.CreateChainedToRoot();
        var pdfBytes = MakePdfWithValidDetachedCmsSignature(identity);
        var pdfPath = WriteTempPdf(pdfBytes);
        var service = CreateServiceWithTrustAnchors(identity.TrustAnchor!);

        try
        {
            var results = service.VerifySignatures(pdfPath);

            results.Should().HaveCount(1);
            results[0].IsValid.Should().BeTrue();
            results[0].SignedBy.Should().Contain("PDFe Test Chained Signer");
            results[0].TrustStatus.Should().Be(SignatureTrustStatus.Trusted);
            results[0].TrustDetails.Should().Contain("PDFe Test Root CA");
            results[0].State.Should().Be(SignatureVerificationState.ValidTrusted);
        }
        finally
        {
            File.Delete(pdfPath);
        }
    }

    [Fact]
    public void VerifySignatures_ChainedSignature_RootNotInTrustStore_IsValidButUntrusted()
    {
        var identity = TestCertificateFactory.CreateChainedToRoot();
        var unrelatedRoot = TestCertificateFactory.CreateChainedToRoot("CN=Unrelated Root").TrustAnchor!;
        var pdfBytes = MakePdfWithValidDetachedCmsSignature(identity);
        var pdfPath = WriteTempPdf(pdfBytes);
        var service = CreateServiceWithTrustAnchors(unrelatedRoot);

        try
        {
            var results = service.VerifySignatures(pdfPath);

            results.Should().HaveCount(1);
            results[0].IsValid.Should().BeTrue();
            results[0].TrustStatus.Should().Be(SignatureTrustStatus.Untrusted,
                "the chain roots in a CA that is not a configured trust anchor");
            results[0].State.Should().Be(SignatureVerificationState.ValidUntrusted);
        }
        finally
        {
            File.Delete(pdfPath);
        }
    }

    [Fact]
    public void VerifySignatures_TamperedDocument_StateIsInvalid_TrustNotEvaluated()
    {
        var pdfBytes = MakePdfWithValidDetachedCmsSignature();
        ReplaceAsciiMarker(pdfBytes, "ORIGINAL", "TAMPERED");
        var pdfPath = WriteTempPdf(pdfBytes);
        var service = CreateServiceWithTrustAnchors();

        try
        {
            var results = service.VerifySignatures(pdfPath);

            results.Should().HaveCount(1);
            results[0].IsValid.Should().BeFalse();
            results[0].State.Should().Be(SignatureVerificationState.Invalid,
                "a digest mismatch is proven tampering, not an indeterminate result");
            results[0].TrustStatus.Should().Be(SignatureTrustStatus.NotEvaluated,
                "trust must not be evaluated (or reported) for a signature that failed verification");
        }
        finally
        {
            File.Delete(pdfPath);
        }
    }

    [Fact]
    public void VerifySignatures_MalformedSignatureBytes_StateIsIndeterminate()
    {
        var pdfBytes = MakePdfWithInvalidSignatureBytes();
        var pdfPath = WriteTempPdf(pdfBytes);

        try
        {
            var results = _service.VerifySignatures(pdfPath);

            results.Should().HaveCount(1);
            results[0].IsValid.Should().BeFalse();
            results[0].State.Should().Be(SignatureVerificationState.Indeterminate,
                "an unparseable signature is 'could not verify', not proven tampering");
            results[0].TrustStatus.Should().Be(SignatureTrustStatus.NotEvaluated);
        }
        finally
        {
            File.Delete(pdfPath);
        }
    }

    [Fact]
    public void VerifySignatures_InvalidByteRangeStructure_StateIsInvalid()
    {
        var pdfText = MakePdfWithInvalidByteRangeGap();
        var pdfPath = WriteTempPdf(Encoding.Latin1.GetBytes(pdfText));

        try
        {
            var results = _service.VerifySignatures(pdfPath);

            results.Should().HaveCount(1);
            results[0].State.Should().Be(SignatureVerificationState.Invalid,
                "a ByteRange that leaves unsigned gaps fails verification rather than being indeterminate");
        }
        finally
        {
            File.Delete(pdfPath);
        }
    }

    [Fact]
    public void VerifySignatures_DefaultSystemTrustEvaluator_NeverTrustsAFreshSelfSignedCertificate()
    {
        // Machine-independent even against the real OS store: the certificate
        // was generated seconds ago from a random key, so no trust store can
        // contain it. Asserts trust was evaluated and did NOT come back trusted.
        var pdfBytes = MakePdfWithValidDetachedCmsSignature();
        var pdfPath = WriteTempPdf(pdfBytes);

        try
        {
            var results = _service.VerifySignatures(pdfPath);

            results.Should().HaveCount(1);
            results[0].IsValid.Should().BeTrue();
            results[0].TrustStatus.Should().NotBe(SignatureTrustStatus.NotEvaluated,
                "a valid signature must get a trust evaluation");
            results[0].TrustStatus.Should().NotBe(SignatureTrustStatus.Trusted,
                "a just-generated self-signed certificate cannot chain to any trusted root");
            results[0].State.Should().NotBe(SignatureVerificationState.ValidTrusted);
        }
        finally
        {
            File.Delete(pdfPath);
        }
    }

    [Fact]
    public void VerifySignatures_ValidSignature_ExtractsSigningTimeFromSignedAttributes()
    {
        var pdfBytes = MakePdfWithValidDetachedCmsSignature();
        var pdfPath = WriteTempPdf(pdfBytes);

        try
        {
            var results = _service.VerifySignatures(pdfPath);

            results.Should().HaveCount(1);
            results[0].SigningTime.Should().NotBe(default(DateTime),
                "BouncyCastle's default signed attributes include pkcs#9 signingTime");
            results[0].SigningTime.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(10));
        }
        finally
        {
            File.Delete(pdfPath);
        }
    }

    // ------------------------------------------------------------------------
    // CMS extent inside the zero-padded /Contents placeholder (#1494)
    // ------------------------------------------------------------------------

    [Fact]
    public void VerifySignatures_BerIndefiniteLengthCms_VerifiesTheSameAsDer()
    {
        // BouncyCastle's generator defaults to BER, so every signature excise applied
        // before #1494 starts `30 80` with an end-of-contents marker and no length
        // header. Those documents exist; the verifier must still read them. This is the
        // regression that hid behind BouncyCastle 2.6.2's lenient byte[] parsing: the
        // hand-rolled DER length trimmer gave up on indefinite length and handed
        // BouncyCastle the whole padded 8 KiB value.
        var pdfBytes = MakePdfWithValidDetachedCmsSignature(
            TestCertificateFactory.CreateSelfSigned(), definiteLength: false);
        var pdfPath = WriteTempPdf(pdfBytes);

        try
        {
            var results = _service.VerifySignatures(pdfPath);

            results.Should().HaveCount(1);
            results[0].IsValid.Should().BeTrue(
                "a BER indefinite-length CMS object is still a valid detached signature");
            results[0].ByteRangeIntegrityChecked.Should().BeTrue();
            results[0].ByteRangeIntegrityValid.Should().BeTrue();
            results[0].SignedBy.Should().Contain("PDFe Test Signer");
            results[0].UnsignedTrailingContentBytes.Should().Be(0);
        }
        finally
        {
            File.Delete(pdfPath);
        }
    }

    [Fact]
    public void VerifySignatures_TamperedBerIndefiniteLengthCms_StillDetectsTheDigestMismatch()
    {
        // The indefinite-length path must not become a way to bypass integrity: the
        // signature has to be really verified, not merely parsed.
        var pdfBytes = MakePdfWithValidDetachedCmsSignature(
            TestCertificateFactory.CreateSelfSigned(), definiteLength: false);
        ReplaceAsciiMarker(pdfBytes, "ORIGINAL", "TAMPERED");
        var pdfPath = WriteTempPdf(pdfBytes);

        try
        {
            var results = _service.VerifySignatures(pdfPath);

            results.Should().HaveCount(1);
            results[0].IsValid.Should().BeFalse();
            results[0].ByteRangeIntegrityChecked.Should().BeTrue();
            results[0].ByteRangeIntegrityValid.Should().BeFalse();
            results[0].State.Should().Be(SignatureVerificationState.Invalid);
        }
        finally
        {
            File.Delete(pdfPath);
        }
    }

    [Fact]
    public void VerifySignatures_NonZeroBytesAfterTheCmsObject_AreReportedWithoutInvalidatingTheSignature()
    {
        // ISO 32000-2 12.8.3.3.1 requires /Contents to be "padded with zeros". Bytes that
        // are not zero are authenticated by neither /ByteRange nor the CMS object, so they
        // are somewhere to hide data — but they say nothing about whether the signature
        // itself is sound. Surface them; do not silently drop them, and do not manufacture
        // a verification failure out of them.
        var pdfBytes = MakePdfWithValidDetachedCmsSignature(
            TestCertificateFactory.CreateSelfSigned(), padCharacter: 'A');
        var pdfPath = WriteTempPdf(pdfBytes);

        try
        {
            var results = _service.VerifySignatures(pdfPath);

            results.Should().HaveCount(1);
            results[0].IsValid.Should().BeTrue(
                "non-zero padding is a conformance defect in the writer, not a broken signature");
            results[0].ByteRangeIntegrityValid.Should().BeTrue();
            results[0].UnsignedTrailingContentBytes.Should().BeGreaterThan(0,
                "the unauthenticated trailing bytes must be reported to the caller");
        }
        finally
        {
            File.Delete(pdfPath);
        }
    }

    [Fact]
    public void VerifySignatures_CertificateNotYetValidAtSigningTime_IsIndeterminateNotADigestMismatch()
    {
        // BouncyCastle checks the signer certificate against the signingTime attribute and
        // throws BEFORE computing any digest. Reporting that as "ByteRange digest mismatch"
        // would claim the document had been modified, which was never tested for (#1494).
        var identity = TestCertificateFactory.CreateSelfSigned(
            "CN=PDFe Not Yet Valid Signer", notBefore: DateTime.UtcNow.AddDays(1));
        var pdfBytes = MakePdfWithValidDetachedCmsSignature(identity);
        var pdfPath = WriteTempPdf(pdfBytes);

        try
        {
            var results = _service.VerifySignatures(pdfPath);

            results.Should().HaveCount(1);
            results[0].IsValid.Should().BeFalse();
            results[0].StatusMessage.Should().Contain("not valid at the claimed signing time");
            results[0].ByteRangeIntegrityChecked.Should().BeFalse(
                "the digest was never computed, so integrity is unknown, not failed");
            results[0].ByteRangeStructureValid.Should().BeTrue();
            results[0].State.Should().Be(SignatureVerificationState.Indeterminate,
                "an unusable certificate is not proof the document was modified");
            results[0].TrustStatus.Should().Be(SignatureTrustStatus.NotEvaluated);
        }
        finally
        {
            File.Delete(pdfPath);
        }
    }

    [Fact]
    public void VerifySignatures_ZeroPaddedContents_ReportsNoUnsignedTrailingBytes()
    {
        var pdfBytes = MakePdfWithValidDetachedCmsSignature();
        var pdfPath = WriteTempPdf(pdfBytes);

        try
        {
            var results = _service.VerifySignatures(pdfPath);

            results.Should().HaveCount(1);
            results[0].UnsignedTrailingContentBytes.Should().Be(0);
        }
        finally
        {
            File.Delete(pdfPath);
        }
    }

    // ------------------------------------------------------------------------
    // Consolidated state model (pure, no I/O)
    // ------------------------------------------------------------------------

    /// <summary>
    /// Acrobat names the curve in the signature algorithm, which BouncyCastle refuses (#2644). A signature
    /// that cannot be checked is reported as that, and as a changed file only when the digest differs.
    /// </summary>
    [Theory]
    [InlineData("1.2.840.10045.4.3.2", false, SignatureVerificationState.ValidUntrusted)]
    [InlineData("1.2.840.10045.4.3.2", true, SignatureVerificationState.Invalid)]
    [InlineData("1.2.3.4", false, SignatureVerificationState.Indeterminate)]
    [InlineData("1.2.3.4", true, SignatureVerificationState.Invalid)]
    public void VerifySignatures_EcdsaAlgorithmNamingTheCurve_IsChecked(
        string algorithm, bool isTampered, SignatureVerificationState expected)
    {
        var pdf = FillByteRange(MakePdfWithSignaturePlaceholder());
        var cms = NameTheCurve(CreateEcdsaCmsSignature(ExtractSignedContent(Encoding.Latin1.GetBytes(pdf))), algorithm);
        var bytes = Encoding.Latin1.GetBytes(pdf.Replace(
            SignaturePlaceholderHex, Convert.ToHexString(cms).PadRight(SignaturePlaceholderHexLength, '0'), StringComparison.Ordinal));
        if (isTampered)
            ReplaceAsciiMarker(bytes, "ORIGINAL", "TAMPERED");
        var pdfPath = WriteTempPdf(bytes);

        try
        {
            CreateServiceWithTrustAnchors().VerifySignatures(pdfPath).Should().ContainSingle()
                .Which.State.Should().Be(expected);
        }
        finally
        {
            File.Delete(pdfPath);
        }
    }

    private static byte[] CreateEcdsaCmsSignature(byte[] signedContent)
    {
        using var key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        using var certificate = new CertificateRequest("CN=Curve Signer", key, System.Security.Cryptography.HashAlgorithmName.SHA256)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var signer = DotNetUtilities.FromX509Certificate(certificate);
        var generator = new CmsSignedDataGenerator { UseDefiniteLength = true };
        generator.AddSignerInfoGenerator(new SignerInfoGeneratorBuilder().Build(
            new Asn1SignatureFactory("SHA256WITHECDSA", DotNetUtilities.GetECDsaKeyPair(key).Private), signer));
        generator.AddCertificate(signer);
        return generator.Generate(new CmsProcessableByteArray(signedContent), encapsulate: false).GetEncoded("DER");
    }

    private static byte[] NameTheCurve(byte[] cms, string algorithm)
    {
        var content = Asn1Cms.ContentInfo.GetInstance(Asn1Object.FromByteArray(cms));
        var data = Asn1Cms.SignedData.GetInstance(content.Content);
        var signer = Asn1Cms.SignerInfo.GetInstance(data.SignerInfos[0]);
        var named = new Asn1Cms.SignerInfo(
            signer.SignerID, signer.DigestAlgorithm, signer.SignedAttrs,
            new Org.BouncyCastle.Asn1.X509.AlgorithmIdentifier(
                new DerObjectIdentifier(algorithm), Org.BouncyCastle.Asn1.X9.X9ObjectIdentifiers.Prime256v1),
            signer.Signature, signer.UnsignedAttrs);
        return new Asn1Cms.ContentInfo(content.ContentType, new Asn1Cms.SignedData(
            data.DigestAlgorithms, data.EncapContentInfo, data.Certificates, data.CRLs, new DerSet(named))).GetEncoded("DER");
    }

    /// <summary>adbe.pkcs7.sha1 signs the SHA-1 digest it carries, so that has to be the file's own (#2558).</summary>
    [Theory]
    [InlineData(false, SignatureVerificationState.ValidUntrusted)]
    [InlineData(true, SignatureVerificationState.Invalid)]
    public void VerifySignatures_Pkcs7Sha1_ComparesTheCarriedDigestWithTheFile(bool isTampered, SignatureVerificationState expected)
    {
        var pdf = FillByteRange(MakePdfWithSignaturePlaceholder()
            .Replace("/adbe.pkcs7.detached", "/adbe.pkcs7.sha1", StringComparison.Ordinal));
#pragma warning disable CA5350 // The format under test
        var digest = System.Security.Cryptography.SHA1.HashData(ExtractSignedContent(Encoding.Latin1.GetBytes(pdf)));
#pragma warning restore CA5350
        var cms = CreateDetachedCmsSignature(digest, TestCertificateFactory.CreateSelfSigned(), encapsulate: true);
        var bytes = Encoding.Latin1.GetBytes(pdf.Replace(
            SignaturePlaceholderHex, Convert.ToHexString(cms).PadRight(SignaturePlaceholderHexLength, '0'), StringComparison.Ordinal));
        if (isTampered)
            ReplaceAsciiMarker(bytes, "ORIGINAL", "TAMPERED");
        var pdfPath = WriteTempPdf(bytes);

        try
        {
            var result = CreateServiceWithTrustAnchors().VerifySignatures(pdfPath).Should().ContainSingle().Subject;
            result.State.Should().Be(expected);
            result.SignedLength.Should().Be(bytes.Length);
            result.SignerName.Should().NotBeNullOrEmpty();
        }
        finally
        {
            File.Delete(pdfPath);
        }
    }

    [Fact]
    public void State_DefaultResult_IsIndeterminate()
    {
        new SignatureVerificationResult().State
            .Should().Be(SignatureVerificationState.Indeterminate);
    }

    [Theory]
    [InlineData(SignatureTrustStatus.Trusted, SignatureVerificationState.ValidTrusted)]
    [InlineData(SignatureTrustStatus.Untrusted, SignatureVerificationState.ValidUntrusted)]
    [InlineData(SignatureTrustStatus.NotEvaluated, SignatureVerificationState.ValidTrustUnknown)]
    [InlineData(SignatureTrustStatus.Indeterminate, SignatureVerificationState.ValidTrustUnknown)]
    public void State_ValidSignature_MapsTrustStatusToState(
        SignatureTrustStatus trustStatus, SignatureVerificationState expected)
    {
        var result = new SignatureVerificationResult { IsValid = true, TrustStatus = trustStatus };
        result.State.Should().Be(expected);
    }

    [Fact]
    public void State_TrustedStatusOnInvalidSignature_NeverReportsValidTrusted()
    {
        // Defensive invariant: even if a bug set TrustStatus on an invalid
        // signature, the consolidated state must not overclaim.
        var result = new SignatureVerificationResult
        {
            IsValid = false,
            ByteRangeIntegrityChecked = true,
            ByteRangeIntegrityValid = false,
            TrustStatus = SignatureTrustStatus.Trusted
        };

        result.State.Should().Be(SignatureVerificationState.Invalid);
    }

    // ========================================================================
    // PDF BUILDER HELPERS
    // ========================================================================

    private static string WriteTempPdf(byte[] bytes)
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-sigverify-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static byte[] MakePdfWithoutAcroForm()
    {
        var sb = new StringBuilder();
        sb.AppendLine("%PDF-1.7");

        long obj1Pos, obj2Pos, obj3Pos;

        obj1Pos = sb.Length;
        sb.AppendLine("1 0 obj");
        sb.AppendLine("<< /Type /Catalog /Pages 2 0 R >>");
        sb.AppendLine("endobj");

        obj2Pos = sb.Length;
        sb.AppendLine("2 0 obj");
        sb.AppendLine("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        sb.AppendLine("endobj");

        obj3Pos = sb.Length;
        sb.AppendLine("3 0 obj");
        sb.AppendLine("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>");
        sb.AppendLine("endobj");

        long xrefPos = sb.Length;
        sb.AppendLine("xref");
        sb.AppendLine("0 4");
        sb.AppendLine("0000000000 65535 f ");
        sb.AppendLine($"{obj1Pos:D10} 00000 n ");
        sb.AppendLine($"{obj2Pos:D10} 00000 n ");
        sb.AppendLine($"{obj3Pos:D10} 00000 n ");
        sb.AppendLine("trailer");
        sb.AppendLine("<< /Size 4 /Root 1 0 R >>");
        sb.AppendLine("startxref");
        sb.AppendLine(xrefPos.ToString());
        sb.AppendLine("%%EOF");

        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    private static byte[] MakePdfWithAcroFormNoFields()
    {
        var sb = new StringBuilder();
        sb.AppendLine("%PDF-1.7");

        long obj1Pos, obj2Pos, obj3Pos, obj4Pos;

        obj1Pos = sb.Length;
        sb.AppendLine("1 0 obj");
        sb.AppendLine("<< /Type /Catalog /Pages 2 0 R /AcroForm 4 0 R >>");
        sb.AppendLine("endobj");

        obj2Pos = sb.Length;
        sb.AppendLine("2 0 obj");
        sb.AppendLine("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        sb.AppendLine("endobj");

        obj3Pos = sb.Length;
        sb.AppendLine("3 0 obj");
        sb.AppendLine("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>");
        sb.AppendLine("endobj");

        obj4Pos = sb.Length;
        sb.AppendLine("4 0 obj");
        sb.AppendLine("<< /Fields [] >>");
        sb.AppendLine("endobj");

        long xrefPos = sb.Length;
        sb.AppendLine("xref");
        sb.AppendLine("0 5");
        sb.AppendLine("0000000000 65535 f ");
        sb.AppendLine($"{obj1Pos:D10} 00000 n ");
        sb.AppendLine($"{obj2Pos:D10} 00000 n ");
        sb.AppendLine($"{obj3Pos:D10} 00000 n ");
        sb.AppendLine($"{obj4Pos:D10} 00000 n ");
        sb.AppendLine("trailer");
        sb.AppendLine("<< /Size 5 /Root 1 0 R >>");
        sb.AppendLine("startxref");
        sb.AppendLine(xrefPos.ToString());
        sb.AppendLine("%%EOF");

        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    private static byte[] MakePdfWithNonSigField()
    {
        var sb = new StringBuilder();
        sb.AppendLine("%PDF-1.7");

        long obj1Pos, obj2Pos, obj3Pos, obj4Pos, obj5Pos;

        obj1Pos = sb.Length;
        sb.AppendLine("1 0 obj");
        sb.AppendLine("<< /Type /Catalog /Pages 2 0 R /AcroForm 4 0 R >>");
        sb.AppendLine("endobj");

        obj2Pos = sb.Length;
        sb.AppendLine("2 0 obj");
        sb.AppendLine("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        sb.AppendLine("endobj");

        obj3Pos = sb.Length;
        sb.AppendLine("3 0 obj");
        sb.AppendLine("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>");
        sb.AppendLine("endobj");

        obj4Pos = sb.Length;
        sb.AppendLine("4 0 obj");
        sb.AppendLine("<< /Fields [5 0 R] >>");
        sb.AppendLine("endobj");

        obj5Pos = sb.Length;
        sb.AppendLine("5 0 obj");
        sb.AppendLine("<< /FT /Tx /T (TextField) >>");
        sb.AppendLine("endobj");

        long xrefPos = sb.Length;
        sb.AppendLine("xref");
        sb.AppendLine("0 6");
        sb.AppendLine("0000000000 65535 f ");
        sb.AppendLine($"{obj1Pos:D10} 00000 n ");
        sb.AppendLine($"{obj2Pos:D10} 00000 n ");
        sb.AppendLine($"{obj3Pos:D10} 00000 n ");
        sb.AppendLine($"{obj4Pos:D10} 00000 n ");
        sb.AppendLine($"{obj5Pos:D10} 00000 n ");
        sb.AppendLine("trailer");
        sb.AppendLine("<< /Size 6 /Root 1 0 R >>");
        sb.AppendLine("startxref");
        sb.AppendLine(xrefPos.ToString());
        sb.AppendLine("%%EOF");

        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    private static byte[] MakePdfWithUnsignedSigField()
    {
        var sb = new StringBuilder();
        sb.AppendLine("%PDF-1.7");

        long obj1Pos, obj2Pos, obj3Pos, obj4Pos, obj5Pos;

        obj1Pos = sb.Length;
        sb.AppendLine("1 0 obj");
        sb.AppendLine("<< /Type /Catalog /Pages 2 0 R /AcroForm 4 0 R >>");
        sb.AppendLine("endobj");

        obj2Pos = sb.Length;
        sb.AppendLine("2 0 obj");
        sb.AppendLine("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        sb.AppendLine("endobj");

        obj3Pos = sb.Length;
        sb.AppendLine("3 0 obj");
        sb.AppendLine("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>");
        sb.AppendLine("endobj");

        obj4Pos = sb.Length;
        sb.AppendLine("4 0 obj");
        sb.AppendLine("<< /Fields [5 0 R] >>");
        sb.AppendLine("endobj");

        obj5Pos = sb.Length;
        sb.AppendLine("5 0 obj");
        sb.AppendLine("<< /FT /Sig /T (TestSig) >>");
        sb.AppendLine("endobj");

        long xrefPos = sb.Length;
        sb.AppendLine("xref");
        sb.AppendLine("0 6");
        sb.AppendLine("0000000000 65535 f ");
        sb.AppendLine($"{obj1Pos:D10} 00000 n ");
        sb.AppendLine($"{obj2Pos:D10} 00000 n ");
        sb.AppendLine($"{obj3Pos:D10} 00000 n ");
        sb.AppendLine($"{obj4Pos:D10} 00000 n ");
        sb.AppendLine($"{obj5Pos:D10} 00000 n ");
        sb.AppendLine("trailer");
        sb.AppendLine("<< /Size 6 /Root 1 0 R >>");
        sb.AppendLine("startxref");
        sb.AppendLine(xrefPos.ToString());
        sb.AppendLine("%%EOF");

        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    private static byte[] MakePdfWithInvalidByteRange()
    {
        var sb = new StringBuilder();
        sb.AppendLine("%PDF-1.7");

        long obj1Pos, obj2Pos, obj3Pos, obj4Pos, obj5Pos, obj6Pos;

        obj1Pos = sb.Length;
        sb.AppendLine("1 0 obj");
        sb.AppendLine("<< /Type /Catalog /Pages 2 0 R /AcroForm 4 0 R >>");
        sb.AppendLine("endobj");

        obj2Pos = sb.Length;
        sb.AppendLine("2 0 obj");
        sb.AppendLine("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        sb.AppendLine("endobj");

        obj3Pos = sb.Length;
        sb.AppendLine("3 0 obj");
        sb.AppendLine("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>");
        sb.AppendLine("endobj");

        obj4Pos = sb.Length;
        sb.AppendLine("4 0 obj");
        sb.AppendLine("<< /Fields [5 0 R] >>");
        sb.AppendLine("endobj");

        obj5Pos = sb.Length;
        sb.AppendLine("5 0 obj");
        sb.AppendLine("<< /FT /Sig /T (TestSig) /V 6 0 R >>");
        sb.AppendLine("endobj");

        obj6Pos = sb.Length;
        sb.AppendLine("6 0 obj");
        sb.AppendLine("<< /ByteRange [0 100 200 50] /Contents <AABBCCDD> >>");
        sb.AppendLine("endobj");

        long xrefPos = sb.Length;
        sb.AppendLine("xref");
        sb.AppendLine("0 7");
        sb.AppendLine("0000000000 65535 f ");
        sb.AppendLine($"{obj1Pos:D10} 00000 n ");
        sb.AppendLine($"{obj2Pos:D10} 00000 n ");
        sb.AppendLine($"{obj3Pos:D10} 00000 n ");
        sb.AppendLine($"{obj4Pos:D10} 00000 n ");
        sb.AppendLine($"{obj5Pos:D10} 00000 n ");
        sb.AppendLine($"{obj6Pos:D10} 00000 n ");
        sb.AppendLine("trailer");
        sb.AppendLine("<< /Size 7 /Root 1 0 R >>");
        sb.AppendLine("startxref");
        sb.AppendLine(xrefPos.ToString());
        sb.AppendLine("%%EOF");

        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    private static byte[] MakePdfWithEmptyContents()
    {
        var sb = new StringBuilder();
        sb.AppendLine("%PDF-1.7");

        long obj1Pos, obj2Pos, obj3Pos, obj4Pos, obj5Pos, obj6Pos;

        obj1Pos = sb.Length;
        sb.AppendLine("1 0 obj");
        sb.AppendLine("<< /Type /Catalog /Pages 2 0 R /AcroForm 4 0 R >>");
        sb.AppendLine("endobj");

        obj2Pos = sb.Length;
        sb.AppendLine("2 0 obj");
        sb.AppendLine("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        sb.AppendLine("endobj");

        obj3Pos = sb.Length;
        sb.AppendLine("3 0 obj");
        sb.AppendLine("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>");
        sb.AppendLine("endobj");

        obj4Pos = sb.Length;
        sb.AppendLine("4 0 obj");
        sb.AppendLine("<< /Fields [5 0 R] >>");
        sb.AppendLine("endobj");

        obj5Pos = sb.Length;
        sb.AppendLine("5 0 obj");
        sb.AppendLine("<< /FT /Sig /T (TestSig) /V 6 0 R >>");
        sb.AppendLine("endobj");

        obj6Pos = sb.Length;
        sb.AppendLine("6 0 obj");
        sb.AppendLine("<< /ByteRange [0 100 200 50] /Contents <> >>");
        sb.AppendLine("endobj");

        long xrefPos = sb.Length;
        sb.AppendLine("xref");
        sb.AppendLine("0 7");
        sb.AppendLine("0000000000 65535 f ");
        sb.AppendLine($"{obj1Pos:D10} 00000 n ");
        sb.AppendLine($"{obj2Pos:D10} 00000 n ");
        sb.AppendLine($"{obj3Pos:D10} 00000 n ");
        sb.AppendLine($"{obj4Pos:D10} 00000 n ");
        sb.AppendLine($"{obj5Pos:D10} 00000 n ");
        sb.AppendLine($"{obj6Pos:D10} 00000 n ");
        sb.AppendLine("trailer");
        sb.AppendLine("<< /Size 7 /Root 1 0 R >>");
        sb.AppendLine("startxref");
        sb.AppendLine(xrefPos.ToString());
        sb.AppendLine("%%EOF");

        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    private static byte[] MakePdfWithInvalidSignatureBytes()
    {
        var sb = new StringBuilder();
        sb.AppendLine("%PDF-1.7");

        long obj1Pos, obj2Pos, obj3Pos, obj4Pos, obj5Pos, obj6Pos;

        obj1Pos = sb.Length;
        sb.AppendLine("1 0 obj");
        sb.AppendLine("<< /Type /Catalog /Pages 2 0 R /AcroForm 4 0 R >>");
        sb.AppendLine("endobj");

        obj2Pos = sb.Length;
        sb.AppendLine("2 0 obj");
        sb.AppendLine("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        sb.AppendLine("endobj");

        obj3Pos = sb.Length;
        sb.AppendLine("3 0 obj");
        sb.AppendLine("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>");
        sb.AppendLine("endobj");

        obj4Pos = sb.Length;
        sb.AppendLine("4 0 obj");
        sb.AppendLine("<< /Fields [5 0 R] >>");
        sb.AppendLine("endobj");

        obj5Pos = sb.Length;
        sb.AppendLine("5 0 obj");
        sb.AppendLine("<< /FT /Sig /T (TestSig) /V 6 0 R >>");
        sb.AppendLine("endobj");

        obj6Pos = sb.Length;
        sb.AppendLine("6 0 obj");
        sb.AppendLine("<< /ByteRange [0 AAAAAAAAAA BBBBBBBBBB CCCCCCCCCC] /Contents <DEADBEEFCAFEBABE0102030405060708090A0B0C0D0E0F101112131415161718191A1B1C1D1E1F> >>");
        sb.AppendLine("endobj");

        long xrefPos = sb.Length;
        sb.AppendLine("xref");
        sb.AppendLine("0 7");
        sb.AppendLine("0000000000 65535 f ");
        sb.AppendLine($"{obj1Pos:D10} 00000 n ");
        sb.AppendLine($"{obj2Pos:D10} 00000 n ");
        sb.AppendLine($"{obj3Pos:D10} 00000 n ");
        sb.AppendLine($"{obj4Pos:D10} 00000 n ");
        sb.AppendLine($"{obj5Pos:D10} 00000 n ");
        sb.AppendLine($"{obj6Pos:D10} 00000 n ");
        sb.AppendLine("trailer");
        sb.AppendLine("<< /Size 7 /Root 1 0 R >>");
        sb.AppendLine("startxref");
        sb.AppendLine(xrefPos.ToString());
        sb.AppendLine("%%EOF");

        return Encoding.Latin1.GetBytes(FillByteRange(sb.ToString()));
    }

    private static byte[] MakePdfWithValidDetachedCmsSignature() =>
        MakePdfWithValidDetachedCmsSignature(TestCertificateFactory.CreateSelfSigned());

    private static byte[] MakePdfWithValidDetachedCmsSignature(
        TestSigningIdentity identity, bool definiteLength = true, char padCharacter = '0') =>
        SignPlaceholder(MakePdfWithSignaturePlaceholder(), identity, definiteLength, padCharacter);

    private static byte[] SignPlaceholder(
        string pdf, TestSigningIdentity identity, bool definiteLength = true, char padCharacter = '0')
    {
        var pdfWithByteRange = FillByteRange(pdf);
        var signedContent = ExtractSignedContent(Encoding.Latin1.GetBytes(pdfWithByteRange));
        var cmsSignature = CreateDetachedCmsSignature(signedContent, identity, definiteLength);
        var signatureHex = Convert.ToHexString(cmsSignature);
        signatureHex.Length.Should().BeLessThan(SignaturePlaceholderHexLength);

        var paddedSignatureHex = signatureHex.PadRight(SignaturePlaceholderHexLength, padCharacter);
        return Encoding.Latin1.GetBytes(
            pdfWithByteRange.Replace(SignaturePlaceholderHex, paddedSignatureHex, StringComparison.Ordinal));
    }

    private static void ReplaceAsciiMarker(byte[] bytes, string marker, string replacement)
    {
        marker.Length.Should().Be(replacement.Length);

        var markerBytes = Encoding.ASCII.GetBytes(marker);
        var replacementBytes = Encoding.ASCII.GetBytes(replacement);
        var index = bytes.AsSpan().IndexOf(markerBytes);
        index.Should().BeGreaterThanOrEqualTo(0);
        replacementBytes.CopyTo(bytes.AsSpan(index, replacementBytes.Length));
    }

    /// <param name="field">Object 5, the signature field.</param>
    /// <param name="group">Object 7, a field group that then is the form's only root field; null for none.</param>
    private static string MakePdfWithSignaturePlaceholder(
        string field = "<< /FT /Sig /T (TestSig) /V 6 0 R >>", string? group = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine("%PDF-1.7");

        long obj1Pos, obj2Pos, obj3Pos, obj4Pos, obj5Pos, obj6Pos;

        obj1Pos = sb.Length;
        sb.AppendLine("1 0 obj");
        sb.AppendLine("<< /Type /Catalog /Pages 2 0 R /AcroForm 4 0 R /ExciseTestMarker (ORIGINAL) >>");
        sb.AppendLine("endobj");

        obj2Pos = sb.Length;
        sb.AppendLine("2 0 obj");
        sb.AppendLine("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        sb.AppendLine("endobj");

        obj3Pos = sb.Length;
        sb.AppendLine("3 0 obj");
        sb.AppendLine("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>");
        sb.AppendLine("endobj");

        obj4Pos = sb.Length;
        sb.AppendLine("4 0 obj");
        sb.AppendLine(group == null ? "<< /Fields [5 0 R] >>" : "<< /Fields [7 0 R] >>");
        sb.AppendLine("endobj");

        obj5Pos = sb.Length;
        sb.AppendLine("5 0 obj");
        sb.AppendLine(field);
        sb.AppendLine("endobj");

        obj6Pos = sb.Length;
        sb.AppendLine("6 0 obj");
        sb.AppendLine($"<< /Type /Sig /Filter /Adobe.PPKLite /SubFilter /adbe.pkcs7.detached /ByteRange [0 AAAAAAAAAA BBBBBBBBBB CCCCCCCCCC] /Contents <{SignaturePlaceholderHex}> >>");
        sb.AppendLine("endobj");

        long obj7Pos = sb.Length;
        if (group != null)
        {
            sb.AppendLine("7 0 obj");
            sb.AppendLine(group);
            sb.AppendLine("endobj");
        }

        var size = group == null ? 7 : 8;
        long xrefPos = sb.Length;
        sb.AppendLine("xref");
        sb.AppendLine($"0 {size}");
        sb.AppendLine("0000000000 65535 f ");
        sb.AppendLine($"{obj1Pos:D10} 00000 n ");
        sb.AppendLine($"{obj2Pos:D10} 00000 n ");
        sb.AppendLine($"{obj3Pos:D10} 00000 n ");
        sb.AppendLine($"{obj4Pos:D10} 00000 n ");
        sb.AppendLine($"{obj5Pos:D10} 00000 n ");
        sb.AppendLine($"{obj6Pos:D10} 00000 n ");
        if (group != null)
            sb.AppendLine($"{obj7Pos:D10} 00000 n ");
        sb.AppendLine("trailer");
        sb.AppendLine($"<< /Size {size} /Root 1 0 R >>");
        sb.AppendLine("startxref");
        sb.AppendLine(xrefPos.ToString());
        sb.AppendLine("%%EOF");

        return sb.ToString();
    }

    private static string MakePdfWithInvalidByteRangeGap()
    {
        var pdf = FillByteRange(MakePdfWithSignaturePlaceholder());
        var contentsStart = pdf.IndexOf('<', pdf.IndexOf("/Contents", StringComparison.Ordinal));
        var contentsEnd = pdf.IndexOf('>', contentsStart);
        contentsStart.Should().BeGreaterThanOrEqualTo(0);
        contentsEnd.Should().BeGreaterThan(contentsStart);

        var extraUnsignedGapStart = contentsStart - 1;
        var secondRangeStart = contentsEnd + 1;
        var secondRangeLength = pdf.Length - secondRangeStart;

        return MakePdfWithSignaturePlaceholder()
            .Replace("AAAAAAAAAA", extraUnsignedGapStart.ToString("D10"), StringComparison.Ordinal)
            .Replace("BBBBBBBBBB", secondRangeStart.ToString("D10"), StringComparison.Ordinal)
            .Replace("CCCCCCCCCC", secondRangeLength.ToString("D10"), StringComparison.Ordinal);
    }

    private static byte[] ExtractSignedContent(byte[] pdfBytes)
    {
        var pdf = Encoding.Latin1.GetString(pdfBytes);
        var contentsStart = pdf.IndexOf('<', pdf.IndexOf("/Contents", StringComparison.Ordinal));
        var contentsEnd = pdf.IndexOf('>', contentsStart);
        contentsStart.Should().BeGreaterThanOrEqualTo(0);
        contentsEnd.Should().BeGreaterThan(contentsStart);

        var secondRangeStart = contentsEnd + 1;
        var signedContent = new byte[contentsStart + pdfBytes.Length - secondRangeStart];
        Buffer.BlockCopy(pdfBytes, 0, signedContent, 0, contentsStart);
        Buffer.BlockCopy(pdfBytes, secondRangeStart, signedContent, contentsStart, pdfBytes.Length - secondRangeStart);
        return signedContent;
    }

    /// <summary>
    /// Mirrors <c>SignatureApplicationService.CreateDetachedCmsSignature</c>. With
    /// <paramref name="definiteLength"/> true this is what excise signs with today: DER, as
    /// ISO 32000-2 12.8.3.3.1 requires. With it false it is BouncyCastle's default BER
    /// indefinite-length encoding (<c>30 80 … 00 00</c>) — what excise emitted before #1494,
    /// and therefore what already-signed documents in the wild carry.
    /// </summary>
    private static byte[] CreateDetachedCmsSignature(
        byte[] signedContent, TestSigningIdentity identity, bool definiteLength = true, bool encapsulate = false)
    {
        var random = new SecureRandom();

        var signerInfoGenerator = new SignerInfoGeneratorBuilder()
            .Build(
                new Asn1SignatureFactory("SHA256WITHRSA", identity.KeyPair.Private, random),
                identity.Certificate);

        var generator = new CmsSignedDataGenerator { UseDefiniteLength = definiteLength };
        generator.AddSignerInfoGenerator(signerInfoGenerator);
        generator.AddCertificate(identity.Certificate);
        foreach (var chainCertificate in identity.ChainCertificates)
        {
            generator.AddCertificate(chainCertificate);
        }

        var cms = generator.Generate(new CmsProcessableByteArray(signedContent), encapsulate);
        return definiteLength
            ? cms.GetEncoded(Org.BouncyCastle.Asn1.Asn1Encodable.Der)
            : cms.GetEncoded();
    }

    private static string FillByteRange(string pdf)
    {
        var contentsStart = pdf.IndexOf('<', pdf.IndexOf("/Contents", StringComparison.Ordinal));
        var contentsEnd = pdf.IndexOf('>', contentsStart);
        contentsStart.Should().BeGreaterThanOrEqualTo(0);
        contentsEnd.Should().BeGreaterThan(contentsStart);

        var secondRangeStart = contentsEnd + 1;
        var secondRangeLength = pdf.Length - secondRangeStart;

        return pdf
            .Replace("AAAAAAAAAA", contentsStart.ToString("D10"), StringComparison.Ordinal)
            .Replace("BBBBBBBBBB", secondRangeStart.ToString("D10"), StringComparison.Ordinal)
            .Replace("CCCCCCCCCC", secondRangeLength.ToString("D10"), StringComparison.Ordinal);
    }
}
