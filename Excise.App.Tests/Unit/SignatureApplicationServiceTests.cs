using AwesomeAssertions;
using Excise.App.Tests.Utilities;
using Excise.Core.Document;
using Excise.Core.Document.Signing;
using Excise.Forms;
using Excise.Objects.Primitives;
using Excise.Signatures;
using Excise.ReferenceTools;
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>
/// Tests for SignatureApplicationService (#623): apply a PKCS#7/CMS detached
/// signature with a self-signed, locally-held certificate.
///
/// The round-trip oracle is SignatureVerificationService (#466) — an
/// independent implementation of ByteRange extraction and CMS verification.
/// The signer proving itself against the verifier avoids a tool being its own
/// oracle for the property it guarantees: the two sides were built separately
/// and must agree on the exact byte layout.
///
/// All certificates are generated in-process; no network, no machine trust
/// store dependence (trust assertions use explicit custom anchors).
/// </summary>
public class SignatureApplicationServiceTests : IDisposable
{
    private readonly SignatureApplicationService _signer;
    private readonly List<string> _tempFiles = new();

    public SignatureApplicationServiceTests()
    {
        _signer = new SignatureApplicationService(
            null);
    }

    public void Dispose()
    {
        foreach (var file in _tempFiles)
        {
            try { File.Delete(file); } catch (IOException) { }
        }
        GC.SuppressFinalize(this);
    }

    // ── round-trip through the #466 verifier ────────────────────────────────

    [Fact]
    public void SignDocument_SelfSigned_VerifiesValidThroughIndependentVerifier()
    {
        using var certificate = SigningCertificateFactory.CreateSelfSigned("Excise Signing Test");
        var signedPath = SignSamplePdf(certificate);

        var results = CreateVerifier().VerifySignatures(signedPath);

        results.Should().HaveCount(1);
        var result = results[0];
        result.IsValid.Should().BeTrue("the signature must verify through the independent #466 verifier");
        result.ByteRangeStructureChecked.Should().BeTrue();
        result.ByteRangeStructureValid.Should().BeTrue(
            "the two-pass ByteRange must exclude exactly the /Contents value: {0}",
            result.ByteRangeStructureMessage);
        result.ByteRangeIntegrityChecked.Should().BeTrue();
        result.ByteRangeIntegrityValid.Should().BeTrue("the digest over both ranges must match");
        result.CoversWholeDocument.Should().BeTrue("the signature must cover the whole file except the hole");
        result.SignedBy.Should().Contain("Excise Signing Test");
        result.StatusMessage.Should().Contain("ByteRange digest matches");
    }

    /// <summary>
    /// ISO 32000-1 12.8.3.3.1 and ISO 32000-2 12.8.3.3.1: the value of <c>/Contents</c>
    /// "shall be a DER-encoded" PKCS#7 / CMS binary data object. BouncyCastle's
    /// <c>CmsSignedDataGenerator</c> defaults to BER, so before #1494 excise emitted an
    /// indefinite-length object beginning <c>30 80</c> — legal CMS, but a "shall" violation
    /// of the PDF spec, and with no length header for a reader to find the object's end
    /// inside the zero-padded placeholder.
    /// </summary>
    [Fact]
    public void SignDocument_CmsObject_IsDerDefiniteLengthAsIso32000Requires()
    {
        using var certificate = TestSigningCertificates.CreateSelfSigned("DER Encoding Check");
        var signedPath = SignSamplePdf(certificate);

        var contents = ExtractSignatureContentsBytes(File.ReadAllBytes(signedPath));

        contents[0].Should().Be(0x30, "the CMS ContentInfo is a SEQUENCE");
        contents[1].Should().NotBe(0x80,
            "0x80 is the BER indefinite-length marker; ISO 32000 requires DER definite length");
        ((contents[1] & 0x80) != 0).Should().BeTrue(
            "a CMS object is longer than 127 bytes, so it uses the long-form definite length");

        var read = SignatureContentsReader.Read(contents);
        read.IsValid.Should().BeTrue("the CMS object must be locatable inside the padded value");
        read.PaddingIsAllZero.Should().BeTrue(
            "ISO 32000-2 12.8.3.3.1: /Contents shall be padded with zeros");
        read.PaddingLength.Should().BeGreaterThan(0, "the placeholder is wider than the CMS object");

        // The strict parser BouncyCastle 2.7.0 now routes CmsSignedData(byte[]) through.
        var parse = () => Org.BouncyCastle.Asn1.Asn1Object.FromByteArray(read.CmsBytes);
        parse.Should().NotThrow("the CMS object must be exactly one complete ASN.1 object");
    }

    /// <summary>
    /// Returns the raw bytes of the signature dictionary's <c>/Contents</c> hex string,
    /// padding included — the exact value a verifier is handed.
    /// </summary>
    private static byte[] ExtractSignatureContentsBytes(byte[] pdfBytes)
    {
        // Located via /ByteRange rather than by searching for "/Contents": the gap
        // /ByteRange leaves IS the signature's /Contents token, and an annotation can carry
        // a /Contents key of its own.
        var match = Regex.Match(Encoding.Latin1.GetString(pdfBytes), @"/ByteRange \[(\d+) (\d+) (\d+) (\d+)\]");
        match.Success.Should().BeTrue("the signed file must carry a numeric /ByteRange");
        var gapStart = int.Parse(match.Groups[2].Value);
        var gapEnd = int.Parse(match.Groups[3].Value);

        pdfBytes[gapStart].Should().Be((byte)'<');
        pdfBytes[gapEnd - 1].Should().Be((byte)'>');

        var hex = Encoding.Latin1.GetString(pdfBytes, gapStart + 1, gapEnd - gapStart - 2);
        return Convert.FromHexString(hex);
    }

    [Fact]
    public void SignDocument_ByteRangeOffsets_AreByteExact()
    {
        using var certificate = TestSigningCertificates.CreateSelfSigned("Offset Check");
        var signedPath = SignSamplePdf(certificate);
        var fileBytes = File.ReadAllBytes(signedPath);
        var text = Encoding.Latin1.GetString(fileBytes);

        var match = Regex.Match(text, @"/ByteRange \[(\d+) (\d+) (\d+) (\d+)\]");
        match.Success.Should().BeTrue("the signed file must carry a numeric /ByteRange");
        var start1 = long.Parse(match.Groups[1].Value);
        var length1 = long.Parse(match.Groups[2].Value);
        var start2 = long.Parse(match.Groups[3].Value);
        var length2 = long.Parse(match.Groups[4].Value);

        start1.Should().Be(0, "the first range must start at the first byte of the file");
        start2.Should().BeGreaterThan(length1);
        (start2 + length2).Should().Be(fileBytes.Length, "the second range must run to end of file");

        // The excluded gap must be exactly the hex string token: '<' at the
        // first excluded byte, '>' at the last.
        fileBytes[length1].Should().Be((byte)'<');
        fileBytes[start2 - 1].Should().Be((byte)'>');

        // Gap = default 8192-byte capacity as hex plus the delimiters.
        (start2 - length1).Should().Be(8192 * 2 + 2);

        // Everything inside the gap is hex.
        for (var i = length1 + 1; i < start2 - 1; i++)
        {
            var c = (char)fileBytes[i];
            Uri.IsHexDigit(c).Should().BeTrue($"byte {i} inside /Contents must be a hex digit, got '{c}'");
        }
    }

    // ── tamper detection ────────────────────────────────────────────────────

    [Fact]
    public void SignDocument_TamperedSignedByte_VerifierReportsInvalid()
    {
        using var certificate = TestSigningCertificates.CreateSelfSigned("Tamper Test");
        var signedPath = SignSamplePdf(certificate, new SignatureApplicationOptions
        {
            Reason = "ORIGINAL-REASON"
        });

        // Flip bytes inside the signed range (the /Reason string sits in the
        // signature dictionary, outside the /Contents hole) without breaking
        // PDF syntax.
        var fileBytes = File.ReadAllBytes(signedPath);
        ReplaceAsciiMarker(fileBytes, "ORIGINAL-REASON", "TAMPERED-REASON");
        File.WriteAllBytes(signedPath, fileBytes);

        var results = CreateVerifier().VerifySignatures(signedPath);

        results.Should().HaveCount(1);
        results[0].IsValid.Should().BeFalse("a modified byte inside the signed range must fail verification");
        results[0].ByteRangeStructureValid.Should().BeTrue("the ByteRange itself is still well-formed");
        results[0].ByteRangeIntegrityChecked.Should().BeTrue();
        results[0].ByteRangeIntegrityValid.Should().BeFalse();
        results[0].State.Should().Be(SignatureVerificationState.Invalid,
            "a digest mismatch is proven tampering");
    }

    // ── trust: self-signed is valid-but-untrusted; injected anchor flips it ──

    [Fact]
    public void SignDocument_SelfSigned_EmptyTrustAnchors_IsValidUntrusted()
    {
        using var certificate = TestSigningCertificates.CreateSelfSigned("Untrusted Signer");
        var signedPath = SignSamplePdf(certificate);

        var results = CreateVerifier().VerifySignatures(signedPath); // no anchors

        results.Should().HaveCount(1);
        results[0].IsValid.Should().BeTrue("cryptographic validity is independent of trust");
        results[0].TrustStatus.Should().Be(SignatureTrustStatus.Untrusted,
            "a self-signed signer has no trust anchor — the correct, expected result (#623)");
        results[0].State.Should().Be(SignatureVerificationState.ValidUntrusted);
    }

    [Fact]
    public void SignDocument_SelfSignedInjectedAsTrustAnchor_IsValidTrusted()
    {
        using var certificate = TestSigningCertificates.CreateSelfSigned("Pinned Signer");
        var signedPath = SignSamplePdf(certificate);

        var results = CreateVerifier(certificate).VerifySignatures(signedPath);

        results.Should().HaveCount(1);
        results[0].IsValid.Should().BeTrue();
        results[0].TrustStatus.Should().Be(SignatureTrustStatus.Trusted,
            "explicitly pinning the self-signed certificate as an anchor makes it trusted");
        results[0].State.Should().Be(SignatureVerificationState.ValidTrusted);
    }

    // ── signing an existing (authored) empty signature field ────────────────

    [Fact]
    public void SignDocument_ExistingEmptySignatureField_SignsThatField()
    {
        using var certificate = TestSigningCertificates.CreateSelfSigned("Field Signer");
        var basePath = CreateBasePdf();

        using var document = PdfDocument.Open(basePath);
        document.AddSignatureField(
            pageNumber: 1,
            rect: new PdfRectangle(72, 700, 244, 740),
            fieldName: "ApproverSignature");

        var signedBytes = _signer.SignDocument(document, certificate,
            new SignatureApplicationOptions { FieldName = "ApproverSignature" });
        var signedPath = WriteTempFile(signedBytes);

        var results = CreateVerifier().VerifySignatures(signedPath);

        results.Should().HaveCount(1, "the existing field must be signed, not a second field added");
        results[0].SignatureName.Should().Be("ApproverSignature");
        results[0].IsValid.Should().BeTrue();
        results[0].CoversWholeDocument.Should().BeTrue();
    }

    // ── visible signature appearance (#623, last bullet) ────────────────────
    //
    // No-self-oracle: excise reading its own /AP stream and declaring it
    // present proves nothing about whether a real viewer draws it. These
    // assertions render the signed page with mutool — an implementation we
    // do not own — and measure ink in the widget rectangle.

    [Fact]
    public void SignDocument_VisibleRect_IndependentRendererShowsInkInSignatureRect_AndStillVerifies()
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");

        // CreateSimpleTextPdf's own text sits near the top of the page
        // (pdfY ~= 692), so the widget goes in an otherwise-empty region
        // near the bottom — any ink measured there can only be the baked
        // appearance, not the base document's own content.
        var rect = new PdfRectangle(72, 100, 300, 160);
        var basePath = CreateBasePdf();

        // Baseline: confirm the region is genuinely blank *before* signing,
        // so a positive result after signing can't be attributed to
        // pre-existing content in that rectangle.
        using (var unsigned = MutoolReferenceRenderer.RenderPage(basePath, 1, dpi: 150))
        {
            unsigned.Should().NotBeNull();
            InkFractionIn(unsigned!, rect, pageHeight: 792, dpi: 150).Should().BeLessThan(0.001,
                "fixture sanity — the measurement rectangle must be blank before signing, or a " +
                "positive ink reading after signing would prove nothing about the appearance");
        }

        using var certificate = TestSigningCertificates.CreateSelfSigned("Visible Signer");

        // Author the field and sign it on the SAME open document instance —
        // signing reopens nothing, so the field must exist on the instance
        // SignDocument receives (mirrors SignDocument_ExistingEmptySignatureField_SignsThatField).
        using var document = PdfDocument.Open(basePath);
        document.AddSignatureField(pageNumber: 1, rect: rect, fieldName: "VisibleSignature");

        var signedBytes = _signer.SignDocument(document, certificate, new SignatureApplicationOptions
        {
            FieldName = "VisibleSignature",
            Reason = "Approval",
            Location = "Remote"
        });
        var signedPath = WriteTempFile(signedBytes);

        // The appearance must not corrupt the CMS/ByteRange it sits beside.
        var results = CreateVerifier().VerifySignatures(signedPath);
        results.Should().HaveCount(1);
        results[0].IsValid.Should().BeTrue(
            "baking a visible appearance stream must not disturb the signed ByteRange or CMS");
        results[0].CoversWholeDocument.Should().BeTrue();

        using var rendered = MutoolReferenceRenderer.RenderPage(signedPath, 1, dpi: 150);
        rendered.Should().NotBeNull("mutool must be able to render the signed page at all");

        var ink = InkFractionIn(rendered!, rect, pageHeight: 792, dpi: 150);
        ink.Should().BeGreaterThan(0.005,
            "an independent renderer must draw *something* inside the signature widget's /Rect — " +
            "the whole point of a baked /AP /N is that a third-party viewer honors it without " +
            "excise's own rendering code in the loop. The region was confirmed blank before signing.");
    }

    [Fact]
    public void SignDocument_DefaultZeroRectField_StaysAppearanceLess()
    {
        // FindOrCreateSignatureField authors a fresh field at Rect(0,0,0,0)
        // when none exists (the invisible-signature default). That must
        // remain untouched — invisible signatures are still fully valid
        // per #623's acceptance criteria — not retrofitted with an /AP.
        using var certificate = TestSigningCertificates.CreateSelfSigned("Invisible Signer");
        var signedPath = SignSamplePdf(certificate);

        using var reopened = PdfDocument.Open(signedPath);
        var field = reopened.GetAcroForm()?.FindField("Signature1");
        field.Should().NotBeNull();
        field!.RawDictionary.GetOptional("AP").Should().BeNull(
            "a zero-size /Rect signature field must stay appearance-less, not gain a baked /AP");
    }

    /// <summary>
    /// Fraction of non-white pixels inside <paramref name="box"/> (PDF content
    /// coordinates, bottom-left origin) of a page rendered at <paramref name="dpi"/>.
    /// Mirrors RedactionReferenceVerificationTests's InkFractionIn — the same
    /// "is there ink here" measurement, applied to a signature widget instead
    /// of a redaction target.
    /// </summary>
    private static double InkFractionIn(SKBitmap bmp, PdfRectangle box, double pageHeight, int dpi)
    {
        double scale = dpi / 72.0;

        int x0 = Math.Max(0, (int)(box.Left * scale));
        int x1 = Math.Min(bmp.Width - 1, (int)(box.Right * scale));
        int y0 = Math.Max(0, (int)((pageHeight - box.Top) * scale));
        int y1 = Math.Min(bmp.Height - 1, (int)((pageHeight - box.Bottom) * scale));

        if (x1 <= x0 || y1 <= y0) return 0;

        int ink = 0, total = 0;
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                var p = bmp.GetPixel(x, y);
                total++;
                if (p.Red < 200 || p.Green < 200 || p.Blue < 200) ink++;
            }

        return total == 0 ? 0 : (double)ink / total;
    }

    [Fact]
    public void SignDocument_FieldNameCollidesWithNonSignatureField_Throws()
    {
        using var certificate = TestSigningCertificates.CreateSelfSigned("Collision");
        var basePath = CreateBasePdf();

        using var document = PdfDocument.Open(basePath);
        document.AddTextField(
            pageNumber: 1,
            rect: new PdfRectangle(72, 600, 244, 620),
            fieldName: "NotASignature");

        var act = () => _signer.SignDocument(document, certificate,
            new SignatureApplicationOptions { FieldName = "NotASignature" });

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*not a signature field*");
    }

    // ── full-rewrite save invalidates prior signatures: refuse re-signing ───

    [Fact]
    public void SignDocument_AlreadySignedDocument_Throws()
    {
        using var certificate = TestSigningCertificates.CreateSelfSigned("First Signer");
        var signedPath = SignSamplePdf(certificate);

        using var reopened = PdfDocument.Open(signedPath);
        using var secondCertificate = TestSigningCertificates.CreateSelfSigned("Second Signer");

        var act = () => _signer.SignDocument(reopened, secondCertificate,
            new SignatureApplicationOptions { FieldName = "Signature2" });

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*already contains a signed signature*",
                "a full-rewrite save would silently invalidate the existing signature");
    }

    [Fact]
    public void SignDocument_EncryptedSource_FailsClosed()
    {
        // Signing serializes through the plaintext save path; silently writing
        // an encrypted source back without its protection is the loss
        // #638/#641 guard against, so signing must refuse instead.
        var basePath = CreateBasePdf();
        var encryptedPath = basePath + ".enc.pdf";
        _tempFiles.Add(encryptedPath);
        using (var plain = PdfDocument.Open(basePath))
        {
            plain.Save(encryptedPath, new Excise.Objects.Encryption.PdfEncryptionOptions
            {
                UserPassword = "user-pw",
                OwnerPassword = "owner-pw"
            });
        }

        using var certificate = TestSigningCertificates.CreateSelfSigned("Encrypted Source");
        using var encrypted = PdfDocument.Open(encryptedPath, new PdfOpenOptions { UserPassword = "user-pw" });

        var act = () => _signer.SignDocument(encrypted, certificate);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*encrypted*", "signing must not silently strip document protection");
    }

    // ── signing time ────────────────────────────────────────────────────────

    [Fact]
    public void SignDocument_VerifierExtractsSigningTimeFromSignedAttributes()
    {
        using var certificate = TestSigningCertificates.CreateSelfSigned("Timed Signer");
        var signedPath = SignSamplePdf(certificate);

        var results = CreateVerifier().VerifySignatures(signedPath);

        results.Should().HaveCount(1);
        results[0].SigningTime.Should().NotBe(default(DateTime));
        results[0].SigningTime.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(10));
    }

    // ── PKCS#12 load path ───────────────────────────────────────────────────

    [Fact]
    public void SignFile_IdentityLoadedFromPkcs12_VerifiesValid()
    {
        var pfxPath = NewTempPath(".pfx");
        _tempFiles.Add(pfxPath);
        using (var original = TestSigningCertificates.CreateSelfSigned("P12 Signer"))
        {
            File.WriteAllBytes(pfxPath, original.Export(X509ContentType.Pkcs12, "test-password"));
        }

        using var loaded = SigningCertificateFactory.LoadFromPkcs12(pfxPath, "test-password");
        loaded.HasPrivateKey.Should().BeTrue();

        var basePath = CreateBasePdf();
        var signedPath = basePath + ".signed.pdf";
        _tempFiles.Add(signedPath);
        _signer.SignFile(basePath, signedPath, loaded);

        var results = CreateVerifier().VerifySignatures(signedPath);
        results.Should().HaveCount(1);
        results[0].IsValid.Should().BeTrue();
        results[0].SignedBy.Should().Contain("P12 Signer");
        results[0].CoversWholeDocument.Should().BeTrue();
    }

    // ── keys that stay where they are (#2591) ───────────────────────────────

    [Theory]
    [InlineData("RSA")]
    [InlineData("P-256")]
    [InlineData("P-384")]
    public void AKeyThatMayNotBeCopied_Signs(string kind)
    {
        var pfx = SelfSignedPkcs12(kind);
        using var certificate = X509CertificateLoader.LoadPkcs12(pfx, "test-password");

        var results = CreateVerifier().VerifySignatures(SignSamplePdf(certificate));

        results.Should().ContainSingle().Which.IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("RSA")]
    [InlineData("P-256")]
    public async Task AKeyThatMayNotBeCopied_IsAcceptedByPdfsig(string kind)
    {
        var pdfsig = FindPdfsig();
        Assert.SkipWhen(pdfsig is null, "poppler's pdfsig is not installed");
        using var certificate = X509CertificateLoader.LoadPkcs12(SelfSignedPkcs12(kind), "test-password");

        var report = await RunPdfsigAsync(pdfsig!, SignSamplePdf(certificate));

        report.Should().Contain("Signature is Valid.");
    }

    [Fact]
    public void ALongChain_GetsTheRoomItNeeds()
    {
        using var certificate = TestSigningCertificates.CreateSelfSigned("Signer");
        var chain = Enumerable.Range(1, 12).Select(i => TestSigningCertificates.CreateSelfSigned($"Issuer {i}")).ToList();
        chain.Sum(c => c.RawData.Length).Should().BeGreaterThan(8192, "the default room must be too small");

        var results = CreateVerifier().VerifySignatures(SignSamplePdf(
            certificate, new SignatureApplicationOptions { AdditionalCertificates = chain }));

        results.Should().ContainSingle().Which.IsValid.Should().BeTrue();
        chain.ForEach(c => c.Dispose());
    }

    private static byte[] SelfSignedPkcs12(string kind)
    {
        using System.Security.Cryptography.AsymmetricAlgorithm key = kind switch
        {
            "RSA" => System.Security.Cryptography.RSA.Create(2048),
            "P-256" => System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256),
            _ => System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP384),
        };
        var name = new X500DistinguishedName($"CN={kind} signer");
        var sha256 = System.Security.Cryptography.HashAlgorithmName.SHA256;
        var request = key is System.Security.Cryptography.RSA rsa
            ? new CertificateRequest(name, rsa, sha256, System.Security.Cryptography.RSASignaturePadding.Pkcs1)
            : new CertificateRequest(name, (System.Security.Cryptography.ECDsa)key, sha256);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        return certificate.Export(X509ContentType.Pkcs12, "test-password");
    }

    // ── external oracle: poppler pdfsig ─────────────────────────────────────

    /// <summary>
    /// The #466 verifier shares this repo; poppler's pdfsig shares nothing.
    /// "A tool must not be its own oracle for the property it exists to
    /// guarantee" — this asserts a third-party reader sees exactly what the
    /// issue #623 acceptance criteria demand: signature valid, total document
    /// signed, issuer unknown (self-signed ⇒ valid-but-untrusted, not corrupt).
    /// </summary>
    [Fact]
    public async Task SignDocument_ExternalOracle_PdfsigReportsValidUntrustedSignature()
    {
        var pdfsig = FindPdfsig();
        Assert.SkipWhen(pdfsig == null, "poppler pdfsig not installed on this machine");

        using var certificate = TestSigningCertificates.CreateSelfSigned("External Oracle Signer");
        var signedPath = SignSamplePdf(certificate);

        var output = await RunPdfsigAsync(pdfsig!, signedPath);

        output.Should().Contain("Signature is Valid.",
            "an independent reader must accept the CMS signature and digest");
        output.Should().Contain("Total document signed",
            "the two-pass ByteRange must cover the whole file except the /Contents hole");
        output.Should().Contain("Certificate issuer is unknown",
            "self-signed must be valid-but-untrusted, never trusted, never corrupt");
        output.Should().Contain("adbe.pkcs7.detached");
        output.Should().Contain("External Oracle Signer");
    }

    /// <summary>
    /// A SECOND independent engine on our own output (#1494). pdfsig is Poppler; this is
    /// OpenSSL, which parses the CMS object itself rather than through a PDF reader. It is
    /// the check that would have caught excise emitting BER where ISO 32000 12.8.3.3.1 says
    /// DER, and — because OpenSSL 3.x validates the RFC 6211 cmsAlgorithmProtect attribute
    /// when it is present — it also exercises the attribute BouncyCastle 2.7.0 started
    /// emitting.
    /// </summary>
    [Fact]
    public async Task SignDocument_ExternalOracle_OpensslVerifiesTheDetachedCms()
    {
        var openssl = FindTool("openssl");
        Assert.SkipWhen(openssl == null, "openssl not installed on this machine");

        using var certificate = TestSigningCertificates.CreateSelfSigned("OpenSSL Oracle Signer");
        var signedPath = SignSamplePdf(certificate);
        var fileBytes = File.ReadAllBytes(signedPath);

        // The detached CMS object, sized exactly, and the bytes /ByteRange says it signs.
        var cms = SignatureContentsReader.Read(ExtractSignatureContentsBytes(fileBytes));
        cms.IsValid.Should().BeTrue();

        var match = Regex.Match(Encoding.Latin1.GetString(fileBytes), @"/ByteRange \[(\d+) (\d+) (\d+) (\d+)\]");
        match.Success.Should().BeTrue();
        var length1 = int.Parse(match.Groups[2].Value);
        var start2 = int.Parse(match.Groups[3].Value);
        var length2 = int.Parse(match.Groups[4].Value);

        var signedContent = new byte[length1 + length2];
        Buffer.BlockCopy(fileBytes, 0, signedContent, 0, length1);
        Buffer.BlockCopy(fileBytes, start2, signedContent, length1, length2);

        var cmsPath = Path.GetTempFileName();
        var contentPath = Path.GetTempFileName();
        var opensslOutPath = Path.GetTempFileName();
        _tempFiles.Add(cmsPath);
        _tempFiles.Add(contentPath);
        _tempFiles.Add(opensslOutPath);
        File.WriteAllBytes(cmsPath, cms.CmsBytes);
        File.WriteAllBytes(contentPath, signedContent);

        var startInfo = new System.Diagnostics.ProcessStartInfo
        {
            FileName = openssl,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (var argument in new[]
                 {
                     "cms", "-verify", "-inform", "DER", "-in", cmsPath,
                     "-content", contentPath, "-binary",
                     // Self-signed and deliberately not in any trust store: this asserts the
                     // CMS structure and the message digest, never signer trust (that is
                     // SignatureTrustEvaluator's job, and pdfsig's "issuer is unknown").
                     "-noverify", "-out", opensslOutPath
                 })
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = System.Diagnostics.Process.Start(startInfo)!;
        // #925: drain both pipes concurrently or a chatty stderr wedges the child.
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        process.WaitForExit(30_000).Should().BeTrue("openssl must terminate");
        _ = await stdoutTask;
        var stderr = await stderrTask;

        process.ExitCode.Should().Be(0,
            "an engine that is not excise and not Poppler must accept the CMS object and its " +
            "message digest over the /ByteRange bytes. openssl said: {0}", stderr);
        stderr.Should().Contain("Verification successful");
    }

    private static string? FindTool(string name)
    {
        var pathDirs = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        var candidates = new List<string>();
        foreach (var dir in pathDirs)
        {
            candidates.Add(Path.Combine(dir, name));
        }
        candidates.Add($"/opt/homebrew/bin/{name}");
        candidates.Add($"/usr/local/bin/{name}");
        candidates.Add($"/usr/bin/{name}");

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static async Task<string> RunPdfsigAsync(string pdfsig, string signedPath)
    {
        var startInfo = new System.Diagnostics.ProcessStartInfo
        {
            FileName = pdfsig,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        startInfo.ArgumentList.Add(signedPath);
        using var process = System.Diagnostics.Process.Start(startInfo)!;
        // #925: drain both redirected pipes concurrently, or a chatty stderr
        // wedges the child and this read never returns.
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        process.WaitForExit(30_000).Should().BeTrue("pdfsig must terminate");
        _ = await stderrTask;
        return await stdoutTask;
    }

    private static string? FindPdfsig() => FindTool("pdfsig");

    // ── argument validation ─────────────────────────────────────────────────

    [Fact]
    public void SignDocument_CertificateWithoutPrivateKey_Throws()
    {
        using var withKey = TestSigningCertificates.CreateSelfSigned("Public Only");
        using var publicOnly = X509CertificateLoader.LoadCertificate(withKey.RawData);
        var basePath = CreateBasePdf();
        using var document = PdfDocument.Open(basePath);

        var act = () => _signer.SignDocument(document, publicOnly);

        act.Should().Throw<ArgumentException>()
            .WithMessage("*private key*");
    }

    [Fact]
    public void SignDocument_TooSmallSignatureCapacity_Throws()
    {
        using var certificate = TestSigningCertificates.CreateSelfSigned("Tiny Capacity");
        var basePath = CreateBasePdf();
        using var document = PdfDocument.Open(basePath);

        var act = () => _signer.SignDocument(document, certificate,
            new SignatureApplicationOptions { SignatureCapacityBytes = 100 });

        act.Should().Throw<ArgumentException>()
            .WithMessage("*at least 2048*");
    }

    // ── a second signature is added to the end of the file (#2592) ──────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SignFile_AlreadySigned_KeepsTheFirstSignatureValid(bool existingFields)
    {
        var basePath = CreateBasePdf();
        if (existingFields)
        {
            using var document = PdfDocument.Open(basePath);
            document.AddSignatureField(1, new PdfRectangle(100, 100, 300, 160), "First");
            document.AddSignatureField(1, new PdfRectangle(100, 200, 300, 260), "Second");
            File.WriteAllBytes(basePath, document.SaveToBytes());
        }

        var (first, second) = SignTwice(basePath);

        var firstBytes = File.ReadAllBytes(first);
        File.ReadAllBytes(second).AsSpan(0, firstBytes.Length).SequenceEqual(firstBytes)
            .Should().BeTrue("the signed file is only added to");
        var results = CreateVerifier().VerifySignatures(second);
        results.Should().HaveCount(2).And.OnlyContain(r => r.IsValid);
        results.Should().ContainSingle(r => r.CoversWholeDocument)
            .Which.SignedBy.Should().Contain("Second Signer");
        results.Should().ContainSingle(r => !r.CoversWholeDocument)
            .Which.SignedBy.Should().Contain("First Signer");
    }

    [Fact]
    public void SignFile_AlreadySigned_OntoItself_Works()
    {
        var (_, second) = SignTwice(CreateBasePdf(), inPlace: true);

        CreateVerifier().VerifySignatures(second).Should().HaveCount(2).And.OnlyContain(r => r.IsValid);
    }

    [Fact]
    public void SignFile_LockedByAnEarlierSignature_IsRefusedAndWritesNothing()
    {
        var basePath = CreateBasePdf();
        using (var document = PdfDocument.Open(File.ReadAllBytes(basePath)))
        {
            var field = document.AddSignatureField(1, new PdfRectangle(100, 100, 300, 160), "First");
            field.RawDictionary["Lock"] = new PdfDictionary
            {
                ["Type"] = new PdfName("SigFieldLock"),
                ["Action"] = new PdfName("All"),
                ["P"] = new PdfInteger(1),
            };
            File.WriteAllBytes(basePath, document.SaveToBytes());
        }

        var act = () => SignTwice(basePath);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("First Signer locked this file when signing. Nobody can add a signature.");
        File.Exists(_tempFiles[^1]).Should().BeFalse();
    }

    /// <summary>
    /// Signing a field with a lock writes the lock into the signature (ISO 32000-2 §12.8.2.4); without it
    /// Acrobat calls the signature invalid, which pdfsig does not notice (#2616).
    /// </summary>
    [Theory]
    [InlineData("First", false)]
    [InlineData("Second", true)]
    public void SignFile_FieldWithALock_WritesTheLockIntoTheSignature(string lockedField, bool isIndirect)
    {
        var basePath = CreateBasePdf();
        using (var document = PdfDocument.Open(File.ReadAllBytes(basePath)))
        {
            document.AddSignatureField(1, new PdfRectangle(100, 100, 300, 160), "First");
            document.AddSignatureField(1, new PdfRectangle(100, 200, 300, 260), "Second");
            var fields = new PdfArray((PdfObject)new PdfString("PrintedName"));
            var fieldLock = new PdfDictionary
            {
                ["Type"] = new PdfName("SigFieldLock"),
                ["Action"] = new PdfName("Include"),
                ["Fields"] = isIndirect ? document.AddIndirectObject(fields) : fields,
            };
            document.GetAcroForm()!.FindField(lockedField)!.RawDictionary["Lock"] =
                isIndirect ? document.AddIndirectObject(fieldLock) : fieldLock;
            File.WriteAllBytes(basePath, document.SaveToBytes());
        }

        var (_, second) = SignTwice(basePath);

        CreateVerifier().VerifySignatures(second).Should().HaveCount(2).And.OnlyContain(r => r.IsValid);
        using var signed = PdfDocument.Open(second);
        var reference = $"/Data {signed.Trailer["Root"]}";
        foreach (var name in new[] { "First", "Second" })
        {
            var value = signed.GetAcroForm()!.FindField(name)!.RawDictionary["V"];
            var signature = (PdfDictionary)signed.Resolve(value);
            signature.ContainsKey("Reference").Should().Be(name == lockedField);
            if (name == lockedField)
                signature["Reference"].ToString().Should()
                    .Contain("/TransformMethod /FieldMDP").And.Contain("/Action /Include")
                    .And.Contain("/Fields [(PrintedName)]").And.Contain("/V /1.2").And.Contain(reference);
        }
    }

    /// <summary>The locked fields become read-only in what is signed, whether that is the first signature or a later one (#2616).</summary>
    [Theory]
    [InlineData("Include", true, false)]
    [InlineData("Exclude", false, true)]
    [InlineData("All", true, true)]
    public void SignFile_FieldWithALock_MakesTheLockedFieldsReadOnly(string action, bool isNameLocked, bool isCityLocked)
    {
        foreach (var lockedField in new[] { "First", "Second" })
        {
            var basePath = CreateBasePdf();
            using (var document = PdfDocument.Open(File.ReadAllBytes(basePath)))
            {
                document.AddTextField(1, new PdfRectangle(100, 500, 300, 520), "Name");
                document.AddTextField(1, new PdfRectangle(100, 540, 300, 560), "City").RawDictionary["Ff"] = new PdfInteger(2);
                document.AddSignatureField(1, new PdfRectangle(100, 100, 300, 160), "First");
                document.AddSignatureField(1, new PdfRectangle(100, 200, 300, 260), "Second");
                document.GetAcroForm()!.FindField(lockedField)!.RawDictionary["Lock"] = new PdfDictionary
                {
                    ["Action"] = new PdfName(action),
                    ["Fields"] = new PdfArray((PdfObject)new PdfString("Name")),
                };
                File.WriteAllBytes(basePath, document.SaveToBytes());
            }

            var signed = NewTempPath(".pdf");
            _tempFiles.Add(signed);
            using var certificate = TestSigningCertificates.CreateSelfSigned("Signer");
            if (lockedField == "First")
                _signer.SignFile(basePath, signed, certificate, new SignatureApplicationOptions { FieldName = "First" });
            else
                signed = SignTwice(basePath).Second;

            CreateVerifier().VerifySignatures(signed).Should().OnlyContain(r => r.IsValid);
            using var result = PdfDocument.Open(signed);
            var form = result.GetAcroForm()!;
            form.FindField("Name")!.RawDictionary.GetDirectInt("Ff", 0).Should().Be(isNameLocked ? 1 : 0);
            form.FindField("City")!.RawDictionary.GetDirectInt("Ff", 0).Should().Be(isCityLocked ? 3 : 2);
        }
    }

    /// <summary>#2663: the last signer locks the document, also over a lock the form's author gave the field.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void SignFile_LockingTheDocument_LetsNobodySignOrFillInAfterwards(bool isSecondSigner, bool hasOtherLock)
    {
        var path = CreateBasePdf();
        using (var document = PdfDocument.Open(File.ReadAllBytes(path)))
        {
            document.AddTextField(1, new PdfRectangle(100, 500, 300, 520), "Name");
            var last = document.AddSignatureField(1, new PdfRectangle(100, 100, 300, 160), "Last");
            document.AddSignatureField(1, new PdfRectangle(100, 200, 300, 260), "Empty");
            if (hasOtherLock)
                last.RawDictionary["Lock"] = document.AddIndirectObject(new PdfDictionary
                {
                    ["Action"] = new PdfName("Include"),
                    ["Fields"] = new PdfArray((PdfObject)new PdfString("Other")),
                });
            File.WriteAllBytes(path, document.SaveToBytes());
        }
        using var ann = TestSigningCertificates.CreateSelfSigned("Ann Lee");
        using var bo = TestSigningCertificates.CreateSelfSigned("Bo Chen");
        string Signed(string from, X509Certificate2 by, SignatureApplicationOptions options)
        {
            var to = NewTempPath(".pdf");
            _tempFiles.Add(to);
            _signer.SignFile(from, to, by, options);
            return to;
        }
        if (isSecondSigner)
            path = Signed(path, ann, new SignatureApplicationOptions { FieldName = "Before" });

        var locked = Signed(path, bo, new SignatureApplicationOptions { FieldName = "Last", LockDocument = true });

        CreateVerifier().VerifySignatures(locked).Should().HaveCount(isSecondSigner ? 2 : 1).And.OnlyContain(r => r.IsValid);
        using (var document = PdfDocument.Open(locked))
        {
            var field = document.GetAcroForm()!.FindField("Last")!.RawDictionary;
            document.Resolve(field["Lock"]).ToString().Should().Contain("/Action /All").And.Contain("/P 1");
            ((PdfDictionary)document.Resolve(field["V"]))["Reference"].ToString().Should()
                .Contain("/TransformMethod /FieldMDP").And.Contain("/Action /All").And.Contain("/P 1");
            document.GetAcroForm()!.FindField("Name")!.IsReadOnly.Should().BeTrue();
            SigningRules.For(document).RefusalToFill("Name").Should().Be("Bo Chen locked this file when signing.");
        }
        var again = () => Signed(locked, ann, new SignatureApplicationOptions { FieldName = "Empty" });
        again.Should().Throw<InvalidOperationException>()
            .WithMessage("Bo Chen locked this file when signing. Nobody can add a signature.");

        if (FindPdfsig() is { } pdfsig)
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(pdfsig, [locked]) { RedirectStandardOutput = true })!;
            var output = process.StandardOutput.ReadToEnd();
            output.Split("Signature is Valid.").Should().HaveCount(isSecondSigner ? 3 : 2, output);
        }
    }

    [Fact]
    public void SignFile_ThatFails_LeavesNoFile()
    {
        var output = NewTempPath(".pdf");
        using var certificate = TestSigningCertificates.CreateSelfSigned("First Signer");
        using var withoutKey = X509CertificateLoader.LoadCertificate(certificate.RawData);

        var act = () => _signer.SignFile(CreateBasePdf(), output, withoutKey);

        act.Should().Throw<ArgumentException>();
        File.Exists(output).Should().BeFalse();
    }

    [Fact]
    public async Task SignFile_Twice_ExternalOracles_SeeTwoIntactSignatures()
    {
        var pdfsig = FindPdfsig();
        Assert.SkipWhen(pdfsig == null, "poppler pdfsig not installed on this machine");
        var (_, second) = SignTwice(CreateBasePdf());

        var startInfo = new System.Diagnostics.ProcessStartInfo
        {
            FileName = pdfsig,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        startInfo.ArgumentList.Add(second);
        using var process = System.Diagnostics.Process.Start(startInfo)!;
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        process.WaitForExit(30_000).Should().BeTrue("pdfsig must terminate");
        var output = await stdoutTask;
        _ = await stderrTask;

        Regex.Count(output, "Signature is Valid\\.").Should().Be(2, "pdfsig said: {0}", output);
        Regex.Count(output, "Total document signed").Should().Be(1, "only the last signature covers the whole file");

        Assert.SkipUnless(QpdfReferenceTool.IsAvailable, "qpdf not installed on this machine");
        var check = QpdfReferenceTool.Check(second);
        check.Should().NotBeNull();
        check!.Value.Success.Should().BeTrue("qpdf said: {0}", check.Value.Output);
    }

    private (string First, string Second) SignTwice(string basePath, bool inPlace = false)
    {
        using var firstSigner = TestSigningCertificates.CreateSelfSigned("First Signer");
        using var secondSigner = TestSigningCertificates.CreateSelfSigned("Second Signer");
        var first = NewTempPath(".pdf");
        _tempFiles.Add(first);
        var second = inPlace ? first : NewTempPath(".pdf");
        _tempFiles.Add(second);
        _signer.SignFile(basePath, first, firstSigner, new SignatureApplicationOptions { FieldName = "First" });
        _signer.SignFile(first, second, secondSigner, new SignatureApplicationOptions { FieldName = "Second" });
        return (first, second);
    }

    // ── helpers ─────────────────────────────────────────────────────────────

    private static SignatureVerificationService CreateVerifier(params X509Certificate2[] anchors)
    {
        // Custom trust anchors (possibly none) keep trust assertions
        // deterministic and machine-independent (#466).
        var anchorList = new List<X509Certificate2>(anchors);
        return new SignatureVerificationService(
            null,
            new SignatureTrustEvaluator(anchorList));
    }

    // GetTempFileName() creates a zero-byte file and returns its extensionless
    // path; appending ".pdf" then leaves that twin behind on every call.
    private static string NewTempPath(string extension) =>
        Path.Combine(Path.GetTempPath(), $"excise-sigapply-{Guid.NewGuid():N}{extension}");

    private string CreateBasePdf()
    {
        var path = NewTempPath(".pdf");
        _tempFiles.Add(path);
        TestPdfGenerator.CreateSimpleTextPdf(path, "Signature application test document");
        return path;
    }

    private string SignSamplePdf(X509Certificate2 certificate, SignatureApplicationOptions? options = null)
    {
        var basePath = CreateBasePdf();
        using var document = PdfDocument.Open(basePath);
        var signedBytes = _signer.SignDocument(document, certificate, options);
        return WriteTempFile(signedBytes);
    }

    private string WriteTempFile(byte[] bytes)
    {
        var path = NewTempPath(".pdf");
        _tempFiles.Add(path);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static void ReplaceAsciiMarker(byte[] bytes, string marker, string replacement)
    {
        marker.Length.Should().Be(replacement.Length);
        var index = bytes.AsSpan().IndexOf(Encoding.ASCII.GetBytes(marker));
        index.Should().BeGreaterThanOrEqualTo(0, $"marker '{marker}' must appear in the signed file");
        Encoding.ASCII.GetBytes(replacement).CopyTo(bytes.AsSpan(index));
    }
}
