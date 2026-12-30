using Excise.Core.Document;
using Excise.Core.Document.Signing;
using Excise.Objects;
using Excise.Objects.Localization;
using Excise.Objects.Primitives;
using System;
using System.Collections.Generic;
using System.IO;
using Org.BouncyCastle.Asn1;
using Org.BouncyCastle.Asn1.Cms;
using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Asn1.X9;
using Org.BouncyCastle.Cms;
using Org.BouncyCastle.X509;
using System.Linq;
using System.Threading;

namespace Excise.Signatures;

/// <summary>
/// Consolidated per-signature verdict combining cryptographic validity and
/// signer trust. Derived from the underlying check fields so the UI and tests
/// consume the same structured state and cannot disagree (#466).
/// </summary>
public enum SignatureVerificationState
{
    /// <summary>The signature could not be parsed or verified (malformed object, missing data, engine error).</summary>
    Indeterminate = 0,

    /// <summary>Verification ran and FAILED: the signed bytes do not match the signature, or the ByteRange does not cover the document correctly. Treat as modified-after-signing or a broken signature.</summary>
    Invalid,

    /// <summary>Cryptographically valid signature, but the signer certificate does NOT chain to a trusted root.</summary>
    ValidUntrusted,

    /// <summary>Cryptographically valid signature; signer trust was not evaluated or could not be determined.</summary>
    ValidTrustUnknown,

    /// <summary>Cryptographically valid signature AND the signer chains to a trusted root.</summary>
    ValidTrusted
}

public class SignatureVerificationResult
{
    // #1836 rule 6: produced by the service, never by a caller.
    internal SignatureVerificationResult() { }

    public string SignatureName { get; internal set; } = string.Empty;
    public bool IsValid { get; internal set; }
    public string SignedBy { get; internal set; } = string.Empty;
    public DateTime SigningTime { get; internal set; }

    /// <summary>The name to call the signer by, safe to show; null when neither the certificate nor the signature gives one.</summary>
    internal string? SignerName { get; set; }

    /// <summary>When the signature says it was made, by the signer's own clock; null when it does not say.</summary>
    internal DateTimeOffset? ClaimedTime { get; set; }

    /// <summary>The date in the signature dictionary's <c>/M</c>, which should agree with the one inside the signature.</summary>
    internal DateTimeOffset? StatedTime { get; init; }

    /// <summary>The <c>/Reason</c> the signer gave, as stored.</summary>
    internal string? Reason { get; set; }

    /// <summary>Where the signed part of the file ends: that many bytes are the version that was signed.</summary>
    internal long SignedLength { get; set; }

    /// <summary>A document timestamp (ISO 32000-2 §12.8.5): a service's word for the date, not a person's signature.</summary>
    internal bool IsTimestamp { get; set; }

    /// <summary>It is around the file, in a <c>.p7m</c>, and not in the PDF: it has no field and no <c>/ByteRange</c>.</summary>
    internal bool IsAroundFile { get; init; }

    /// <summary>What else was added before the next signature. The next signer signed it, this one did not (#2712).</summary>
    internal ChangesBeforeNextSignature BeforeNext { get; set; } = ChangesBeforeNextSignature.None;

    /// <summary>What was added after the last signature, which nobody signed (#2714).</summary>
    internal ChangesBeforeNextSignature AfterLast { get; set; } = ChangesBeforeNextSignature.None;

    /// <summary>The signer's certificate (DER), for the user to look at; null when there is none to read.</summary>
    internal byte[]? SignerCertificate { get; set; }

    /// <inheritdoc cref="SignatureTrustResult.ExpiredOn"/>
    internal DateTimeOffset? ExpiredOn { get; set; }

    /// <inheritdoc cref="SignatureTrustResult.IsIssuerExpired"/>
    internal bool IsIssuerExpired { get; set; }

    /// <inheritdoc cref="SignatureTrustResult.IsIssuerRecognised"/>
    internal bool IsIssuerRecognised { get; set; }

    /// <inheritdoc cref="SignatureTrustResult.SealedBy"/>
    internal string? SealedBy { get; set; }

    /// <inheritdoc cref="SignatureTrustResult.Valid"/>
    internal (DateTimeOffset From, DateTimeOffset To)? CertificateValid { get; set; }

    /// <summary>When a timestamp service says the signature existed: one inside the signature.</summary>
    internal DateTimeOffset? StampedTime { get; set; }

    /// <summary>The name of the service behind <see cref="StampedTime"/>.</summary>
    internal string? StampedBy { get; set; }

    /// <summary>The service behind <see cref="StampedTime"/> is trusted, so its date is more than a claim.</summary>
    internal bool IsStampTrusted { get; set; }

    /// <summary>
    /// The signature's own date, when nothing in the file speaks against it and the issuer's list of cancelled
    /// certificates inside the signature is from the same days. It is still only the signer's word.
    /// </summary>
    internal DateTimeOffset? BackedTime { get; set; }

    /// <summary>
    /// When the certificate of a service's seal expired, if the service's own date was accepted as proof that the
    /// seal is older. A service runs its own clock; for a person's signature this is never enough.
    /// </summary>
    internal DateTimeOffset? ExpiredAfterSealing { get; set; }

    /// <summary>What the certificate's issuer said about cancelling it, in evidence the file carries.</summary>
    internal CancellationAnswer? Cancellation { get; set; }

    /// <summary>The certificate was cancelled, and nothing proves that the signature is older than that.</summary>
    internal bool IsCertificateCancelled { get; set; }

    /// <summary>All that follows this signature is evidence for checking it later: nothing a reader sees.</summary>
    internal bool IsFollowedOnlyByEvidence { get; set; }

    /// <summary>The issuer is trusted, but issued the certificate for something else, such as a website (#2713).</summary>
    internal bool IsForAnotherPurpose { get; set; }

    public string StatusMessage { get; internal set; } = string.Empty;
    public bool CoversWholeDocument { get; internal set; }
    public bool ByteRangeStructureChecked { get; internal set; }
    public bool ByteRangeStructureValid { get; internal set; }
    public string ByteRangeStructureMessage { get; internal set; } = string.Empty;
    public bool ByteRangeIntegrityChecked { get; internal set; }
    public bool ByteRangeIntegrityValid { get; internal set; }

    /// <summary>
    /// Bytes inside the signature's <c>/Contents</c> value that follow the CMS object and are not
    /// zero padding. ISO 32000-2 12.8.3.3.1 requires zero padding, and these bytes are authenticated
    /// by neither <c>/ByteRange</c> nor the CMS object, so they are reported rather than ignored.
    /// Zero for a conforming signature (#1494).
    /// </summary>
    public int UnsignedTrailingContentBytes { get; internal set; }

    /// <summary>Signer certificate chain trust. Independent of, and additional to, cryptographic validity (#466).</summary>
    public SignatureTrustStatus TrustStatus { get; internal set; } = SignatureTrustStatus.NotEvaluated;
    public string TrustDetails { get; internal set; } = string.Empty;

    /// <summary>
    /// Consolidated verdict. Computed from the check fields (never stored) so a
    /// "trusted" state is impossible unless the signature is also
    /// cryptographically valid over the correct byte range.
    /// </summary>
    public SignatureVerificationState State
    {
        get
        {
            if (IsValid)
            {
                return TrustStatus switch
                {
                    SignatureTrustStatus.Trusted => SignatureVerificationState.ValidTrusted,
                    SignatureTrustStatus.Untrusted => SignatureVerificationState.ValidUntrusted,
                    _ => SignatureVerificationState.ValidTrustUnknown
                };
            }

            // Not valid: distinguish "verification ran and failed" (tampering /
            // broken signature) from "could not verify at all".
            if (ByteRangeIntegrityChecked && !ByteRangeIntegrityValid)
            {
                return SignatureVerificationState.Invalid;
            }

            if (ByteRangeStructureChecked && !ByteRangeStructureValid)
            {
                return SignatureVerificationState.Invalid;
            }

            return SignatureVerificationState.Indeterminate;
        }
    }
}

/// <summary>
/// Service for verifying digital signatures in PDF documents
/// Uses Excise.Core for parsing and BouncyCastle for cryptographic validation
/// </summary>
public class SignatureVerificationService
{
    private readonly Action<string>? _diagnostics;
    private readonly SignatureTrustEvaluator _trustEvaluator;

    /// <param name="diagnostics">Optional sink for progress and warning messages.</param>
    /// <param name="trustEvaluator">Trust evaluator; defaults to the OS trust store.</param>
    public SignatureVerificationService(
        Action<string>? diagnostics = null,
        SignatureTrustEvaluator? trustEvaluator = null)
    {
        _diagnostics = diagnostics;
        _trustEvaluator = trustEvaluator ?? new SignatureTrustEvaluator();
    }

    public IReadOnlyList<SignatureVerificationResult> VerifySignatures(string pdfPath) =>
        VerifySignatures(pdfPath, userPassword: null, CancellationToken.None);

    /// <summary>The file is read as a stream, a part at a time, so a large one costs no memory (#2558).</summary>
    /// <exception cref="OperationCanceledException">Cancelled; there is no partial result.</exception>
    internal IReadOnlyList<SignatureVerificationResult> VerifySignatures(
        string pdfPath, string? userPassword, CancellationToken cancellationToken)
    {
        var results = new List<SignatureVerificationResult>();
        _diagnostics?.Invoke($"Verifying signatures for {Path.GetFileName(pdfPath)}");

        try
        {
            // We use Excise.Core to open the document and find signature dictionaries
            using var document = PdfDocument.Open(pdfPath, new PdfOpenOptions { UserPassword = userPassword });
            // The file can be saved over or renamed while it is read.
            using var file = new FileStream(pdfPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

            // #2590: the whole field tree, with /FT inherited, so this checks every field
            // SignedFieldDetector.HasSignedField counts.
            var evidence = SignatureEvidence.Of(document);
            foreach (var (field, fullName, _) in FieldTree.Walk(document))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (SignedFieldDetector.IsSignatureField(document, field))
                    CheckSignatureField(document, field, fullName, file, evidence, results, cancellationToken);
            }
            CompareSignedVersions(pdfPath, userPassword, results, cancellationToken);
            ApplyEvidence(results);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            _diagnostics?.Invoke($"Error verifying signatures: {ex}");
            results.Add(new SignatureVerificationResult
            {
                StatusMessage = $"Error: {ex.Message}",
                IsValid = false
            });
        }

        return results;
    }

    /// <summary>More signers than any honest file has, so that one made to waste time does not.</summary>
    private const int MostEnvelopeSigners = 50;

    /// <summary>
    /// The signatures of a PDF opened out of a <c>.p7m</c> file: those in the PDF, which are the oldest, and
    /// then those of each envelope from the innermost out.
    /// </summary>
    /// <param name="envelopePath">The signed file.</param>
    /// <param name="pdfPath">The PDF that was taken out of it.</param>
    /// <param name="userPassword">The PDF's password.</param>
    /// <param name="cancellationToken">Stops the check.</param>
    /// <exception cref="SignedEnvelopeException">The signed file can no longer be read.</exception>
    /// <exception cref="OperationCanceledException">Cancelled; there is no partial result.</exception>
    internal IReadOnlyList<SignatureVerificationResult> VerifyEnvelope(
        string envelopePath, string pdfPath, string? userPassword, CancellationToken cancellationToken)
    {
        var around = VerifyEnvelope(envelopePath, File.ReadAllBytes(pdfPath), cancellationToken);
        var inPdf = VerifySignatures(pdfPath, userPassword, cancellationToken);
        // Whoever signed the envelope signed what was added after the PDF's own last signature too.
        foreach (var result in inPdf.Where(r => r is { IsValid: true, CoversWholeDocument: false, IsFollowedOnlyByEvidence: false }
            && !inPdf.Any(later => later.IsValid && later.SignedLength > r.SignedLength)))
            result.BeforeNext = result.AfterLast;
        return [.. inPdf, .. around];
    }

    /// <summary>The signatures around <paramref name="content"/>, from the innermost envelope out.</summary>
    /// <exception cref="SignedEnvelopeException">The file can no longer be read, or no longer holds that content.</exception>
    /// <exception cref="OperationCanceledException">Cancelled; there is no partial result.</exception>
    internal IReadOnlyList<SignatureVerificationResult> VerifyEnvelope(
        string envelopePath, byte[] content, CancellationToken cancellationToken)
    {
        var layers = new List<List<SignatureVerificationResult>>();
        byte[]? inside = null;
        var signers = 0;
        foreach (var layer in SignedEnvelope.Layers(SignedEnvelope.ReadFile(envelopePath), cancellationToken))
        {
            layers.Add(VerifyLayer(layer.Cms, layer.Content, ref signers, cancellationToken));
            inside = layer.Content;
        }
        // What is checked must be what was opened.
        if (!inside.AsSpan().SequenceEqual(content))
            throw new SignedEnvelopeException("The signed file is no longer the one that was opened. Open it again.");

        layers.Reverse();
        var around = new List<SignatureVerificationResult>();
        for (var i = 0; i < layers.Count; i++)
        {
            foreach (var result in layers[i])
                result.SignedLength = content.LongLength + 1 + i; // Only their order: the reports go by it.
            around.AddRange(layers[i]);
        }
        ApplyEvidence(around);
        return around;
    }

    /// <summary>Every signer of one envelope, each followed by those who countersigned (RFC 5652 §11.4).</summary>
    private List<SignatureVerificationResult> VerifyLayer(
        byte[] cmsBytes, byte[] content, ref int signers, CancellationToken cancellationToken)
    {
        var results = new List<SignatureVerificationResult>();
        try
        {
            var cms = new CmsSignedData(WithoutNamedCurves(cmsBytes));
            foreach (var signer in cms.GetSignerInfos().GetSigners())
            {
                Check(signer, new CmsProcessableByteArray(content), ref signers);
                foreach (var countersigner in signer.GetCounterSignatures().GetSigners())
                    Check(countersigner, new CmsProcessableByteArray(signer.GetSignature()), ref signers);
            }
            if (results.Count == 0)
                results.Add(new SignatureVerificationResult { IsAroundFile = true, StatusMessage = Messages.ItHasNoSignatureInIt });

            void Check(SignerInformation signer, CmsProcessable signed, ref int count)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++count > MostEnvelopeSigners)
                    throw new SignedEnvelopeException($"It has more than {MostEnvelopeSigners} signatures.");
                results.Add(VerifyEnvelopeSigner(cms, signer, signed));
            }
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex) && ex is not (OperationCanceledException or SignedEnvelopeException))
        {
            _diagnostics?.Invoke($"Failed to read the signatures around the file: {ex}");
            results.Add(new SignatureVerificationResult { IsAroundFile = true, StatusMessage = Messages.TheSignatureDataIsDamaged });
        }
        return results;
    }

    private SignatureVerificationResult VerifyEnvelopeSigner(CmsSignedData cms, SignerInformation signer, CmsProcessable content)
    {
        // Each one signed all there is in the envelope, so none leaves a part of it out.
        var result = new SignatureVerificationResult { IsAroundFile = true, CoversWholeDocument = true };
        try
        {
            if (cms.GetCertificates().EnumerateMatches(signer.SignerID).FirstOrDefault() is not { } certificate)
            {
                result.StatusMessage = Messages.TheSignersCertificateIsNotIn;
                return result;
            }
            result.SignerName = Excise.Core.Document.Signing.SignerName.Of(certificate);
            VerifySigner(cms, signer, certificate, content, new SignatureEvidence(), result);
            if (result.ByteRangeIntegrityChecked)
                result.StatusMessage = result.IsValid
                    ? Messages.TheSignatureMatchesTheFileInside : Messages.TheSignatureDoesNotMatchThe;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex) && ex is not OperationCanceledException)
        {
            _diagnostics?.Invoke($"Failed to verify a signature around the file: {ex}");
            result.IsValid = false;
            result.StatusMessage = MessageText.Format(Messages.VerificationFailed, ex.Message);
        }
        return result;
    }

    /// <summary>Look for additions between each intact signature and the next, and after the last (#2712, #2714).</summary>
    private void CompareSignedVersions(
        string pdfPath, string? userPassword, List<SignatureVerificationResult> results, CancellationToken cancellationToken)
    {
        var intact = results.Where(r => r.IsValid).OrderBy(r => r.SignedLength).ToList();
        if (intact.Count == 0 || (intact.Count == 1 && intact[0].CoversWholeDocument))
            return;

        PdfDocument? earlier = null;
        try
        {
            foreach (var (signature, next) in intact.Zip(intact.Skip(1)))
            {
                PdfDocument? later = null;
                try
                {
                    earlier ??= OpenVersion(signature.SignedLength);
                    later = OpenVersion(next.SignedLength);
                    signature.BeforeNext = SignedVersionComparer.Compare(earlier, later, cancellationToken);
                }
                catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex) && ex is not OperationCanceledException)
                {
                    // Unknown is not unchanged.
                    _diagnostics?.Invoke($"Could not compare what {signature.SignatureName} and {next.SignatureName} cover: {ex}");
                    signature.BeforeNext = ChangesBeforeNextSignature.Other;
                }
                earlier?.Dispose();
                earlier = later;
            }

            if (intact[^1] is { CoversWholeDocument: false } last)
            {
                try
                {
                    earlier ??= OpenVersion(last.SignedLength);
                    using var whole = OpenVersion(new FileInfo(pdfPath).Length);
                    last.AfterLast = SignedVersionComparer.Compare(earlier, whole, cancellationToken);
                }
                catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex) && ex is not OperationCanceledException)
                {
                    _diagnostics?.Invoke($"Could not compare what {last.SignatureName} covers with the whole file: {ex}");
                    last.AfterLast = ChangesBeforeNextSignature.Other;
                }
            }
        }
        finally
        {
            earlier?.Dispose();
        }

        // From the end: a signature is followed by evidence only if all after it is.
        for (var i = intact.Count - 1; i >= 0; i--)
        {
            var (signature, next) = (intact[i], i + 1 < intact.Count ? intact[i + 1] : null);
            signature.IsFollowedOnlyByEvidence = signature.CoversWholeDocument
                || (next != null
                    ? next.IsTimestamp && next.IsFollowedOnlyByEvidence && signature.BeforeNext.IsInvisible
                    : signature.AfterLast.IsInvisible && SignatureEvidence.EndsWithOwnUpdate(pdfPath, signature.SignedLength));
        }

        PdfDocument OpenVersion(long length) => PdfDocument.Open(
            new SignedVersionStream(pdfPath, length),
            new PdfOpenOptions { UserPassword = userPassword, OwnsStream = true });
    }

    private void CheckSignatureField(
        PdfDocument document, PdfDictionary fieldDict, string fullName, Stream file, SignatureEvidence evidence,
        List<SignatureVerificationResult> results, CancellationToken cancellationToken)
    {
        var name = fullName.Length == 0 ? "Unknown" : fullName;
        _diagnostics?.Invoke($"Found signature field: {name}");

        // Get the signature value dictionary (V)
        var valueObj = fieldDict.GetOptional("V");
        if (valueObj == null)
        {
            _diagnostics?.Invoke($"Signature field {name} has no value dictionary (unsigned)");
            return;
        }

        var valueDict = document.Resolve(valueObj) as PdfDictionary;
        if (valueDict == null)
        {
            // #2702: a null written out is no value (ISO 32000-2 §7.3.7). Anything else was a signature once.
            if (valueObj is not PdfNull)
                results.Add(new SignatureVerificationResult { SignatureName = name, StatusMessage = Messages.TheSignatureDataIsDamaged });
            _diagnostics?.Invoke($"Signature field {name} value is not a dictionary");
            return;
        }

        var subFilter = valueDict.ResolveName(document, "SubFilter");
        var result = new SignatureVerificationResult
        {
            SignatureName = name,
            SignerName = Excise.Core.Document.Signing.SignerName.Of(document, valueDict),
            Reason = Text(document, valueDict, "Reason"),
            ClaimedTime = PdfDate.Parse(Text(document, valueDict, "M")),
            StatedTime = PdfDate.Parse(Text(document, valueDict, "M")),
            IsTimestamp = subFilter == "ETSI.RFC3161",
        };

        try
        {
            // 1. Get ByteRange
            var byteRangeObj = valueDict.GetOptional("ByteRange");
            var byteRangeArray = byteRangeObj != null ? document.Resolve(byteRangeObj) as PdfArray : null;
            if (byteRangeArray == null)
            {
                result.IsValid = false;
                result.ByteRangeStructureChecked = true;
                result.ByteRangeStructureValid = false;
                result.ByteRangeStructureMessage = "missing or invalid ByteRange array";
                result.StatusMessage = Messages.InvalidOrMissingByteRange;
                results.Add(result);
                return;
            }

            // 2. Get Contents (the PKCS#7 signature). Signature contents are
            // binary data; using the decoded string value corrupts arbitrary
            // CMS bytes before BouncyCastle sees them.
            var contentsObj = valueDict.GetOptional("Contents");
            var contents = contentsObj != null ? document.Resolve(contentsObj) as PdfString : null;
            if (contents == null || contents.Bytes.Length == 0)
            {
                result.IsValid = false;
                result.StatusMessage = Messages.EmptySignatureContent;
                results.Add(result);
                return;
            }

            var byteRangeValidation = SignatureByteRangeValidator.Validate(byteRangeArray, file);
            result.ByteRangeStructureChecked = true;
            result.ByteRangeStructureValid = byteRangeValidation.IsValid;
            result.ByteRangeStructureMessage = byteRangeValidation.IsValid
                ? "ByteRange is well-formed and excludes exactly the signature /Contents value"
                : byteRangeValidation.Error;

            if (!byteRangeValidation.IsValid)
            {
                result.IsValid = false;
                result.StatusMessage = MessageText.Format(Messages.InvalidByteRange, byteRangeValidation.Error);
                results.Add(result);
                return;
            }

            result.CoversWholeDocument = byteRangeValidation.CoversWholeDocument;
            var range = byteRangeValidation.ByteRange;
            result.SignedLength = range[2] + range[3];

            // 3. Size the CMS object exactly. ISO 32000-2 12.8.3.3.1 makes /Contents a
            // fixed-width placeholder that "shall be padded with zeros at the end of the
            // string", so the value is longer than the CMS object inside it, and an ASN.1
            // reader — not hand-decoded tag/length bytes — owns finding where it ends
            // (#1494). This runs after the ByteRange checks so a document with a broken
            // signature blob still reports what its ByteRange structure looked like.
            var contentsRead = SignatureContentsReader.Read(contents.Bytes);
            if (!contentsRead.IsValid)
            {
                result.IsValid = false;
                result.StatusMessage = MessageText.Format(Messages.InvalidSignatureContent, contentsRead.Error);
                results.Add(result);
                return;
            }

            if (!contentsRead.PaddingIsAllZero)
            {
                // Those bytes are covered by neither /ByteRange nor the CMS object, so
                // nothing has authenticated them. Report rather than reject: the signature
                // itself may still be perfectly valid (#1494).
                _diagnostics?.Invoke($"Signature {name}: {contentsRead.PaddingLength} bytes of non-zero data follow the CMS object inside /Contents");
                result.UnsignedTrailingContentBytes = contentsRead.PaddingLength;
            }

            // 4. Verify the detached CMS signature over the exact document
            // bytes specified by /ByteRange. This checks both the signer
            // signature and the message digest for those byte ranges.
            var signedContent = new SignedByteRanges(file, cancellationToken, (range[0], range[1]), (range[2], range[3]));
            VerifySignatureBytes(contentsRead.CmsBytes, signedContent, subFilter, evidence, result);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            _diagnostics?.Invoke($"Failed to verify signature {name}: {ex}");
            result.IsValid = false;
            result.StatusMessage = MessageText.Format(Messages.VerificationFailed, ex.Message);
        }

        results.Add(result);
    }

    private static string? Text(PdfDocument document, PdfDictionary signature, string key) =>
        document.Resolve(signature.GetOptional(key) ?? PdfNull.Instance) is PdfString { Value: { Length: > 0 } text } ? text : null;

    /// <summary>
    /// Whether the file's own digest is the one inside the CMS object, for the two kinds of signature that
    /// sign a digest they carry instead of the file's bytes (ISO 32000-2 §12.8.3.3, §12.8.5). True for the others.
    /// </summary>
    private static bool CarriedDigestMatches(CmsSignedData cms, SignedByteRanges signedContent, string? subFilter)
    {
        string algorithm;
        byte[] carried;
        switch (subFilter)
        {
            case "adbe.pkcs7.sha1":
                using (var content = new MemoryStream())
                {
                    (cms.SignedContent ?? throw new InvalidOperationException("the signature holds no digest")).Write(content);
                    (algorithm, carried) = ("SHA-1", content.ToArray());
                }
                break;
            case "ETSI.RFC3161":
                var imprint = new Org.BouncyCastle.Tsp.TimeStampToken(cms).TimeStampInfo;
                (algorithm, carried) = (imprint.MessageImprintAlgOid, imprint.GetMessageImprintDigest());
                break;
            default:
                return true;
        }

        var digest = Org.BouncyCastle.Security.DigestUtilities.GetDigest(algorithm);
        using (var sink = new Org.BouncyCastle.Crypto.IO.DigestSink(digest))
            signedContent.Write(sink);
        return Org.BouncyCastle.Security.DigestUtilities.DoFinal(digest).AsSpan().SequenceEqual(carried);
    }

    /// <summary>
    /// The CMS object without the curve name that Acrobat writes as the parameters of an ECDSA signature
    /// algorithm. RFC 5754 §3.2 leaves them out and BouncyCastle refuses them, but they add nothing: the
    /// curve is the one of the certificate's key (#2644). The signature does not cover them.
    /// </summary>
    private static byte[] WithoutNamedCurves(byte[] cms)
    {
        static bool NamesCurve(SignerInfo signer) =>
            signer.SignatureAlgorithm.Algorithm.On(X9ObjectIdentifiers.id_ecSigType)
            && signer.SignatureAlgorithm.Parameters is DerObjectIdentifier;

        var content = ContentInfo.GetInstance(Asn1Object.FromByteArray(cms));
        var signedData = SignedData.GetInstance(content.Content);
        var signers = signedData.SignerInfos.Select(SignerInfo.GetInstance).ToList();
        if (!signers.Exists(NamesCurve))
            return cms;

        var cleaned = signers.Select(signer => !NamesCurve(signer) ? signer : new SignerInfo(
            signer.SignerID, signer.DigestAlgorithm, signer.SignedAttrs,
            new AlgorithmIdentifier(signer.SignatureAlgorithm.Algorithm), signer.Signature, signer.UnsignedAttrs));
        return new ContentInfo(content.ContentType, new SignedData(
            signedData.DigestAlgorithms, signedData.EncapContentInfo, signedData.Certificates, signedData.CRLs,
            new DerSet(cleaned.ToArray<Asn1Encodable>()))).GetEncoded();
    }

    /// <summary>Whether the digest the signer signed is known to be another one than the content's.</summary>
    private static bool SignedDigestDiffers(SignerInformation signer, CmsProcessable content)
    {
        try
        {
            if (signer.SignedAttributes?[CmsAttributes.MessageDigest] is not { AttrValues.Count: 1 } attribute)
                return false;
            var digest = Org.BouncyCastle.Security.DigestUtilities.GetDigest(signer.DigestAlgorithmID.Algorithm);
            using (var sink = new Org.BouncyCastle.Crypto.IO.DigestSink(digest))
                content.Write(sink);
            return !Org.BouncyCastle.Security.DigestUtilities.DoFinal(digest).AsSpan()
                .SequenceEqual(Asn1OctetString.GetInstance(attribute.AttrValues[0]).GetOctets());
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex) && ex is not OperationCanceledException)
        {
            return false;
        }
    }

    private void VerifySignatureBytes(
        byte[] signatureBytes, SignedByteRanges signedContent, string? subFilter, SignatureEvidence evidence,
        SignatureVerificationResult result)
    {
        try
        {
            signatureBytes = WithoutNamedCurves(signatureBytes);
            var carriesDigest = subFilter is "adbe.pkcs7.sha1" or "ETSI.RFC3161";
            var cms = carriesDigest ? new CmsSignedData(signatureBytes) : new CmsSignedData(signedContent, signatureBytes);
            if (!CarriedDigestMatches(cms, signedContent, subFilter))
            {
                result.IsValid = false;
                result.ByteRangeIntegrityChecked = true;
                result.ByteRangeIntegrityValid = false;
                result.StatusMessage = Messages.SignatureVerificationFailedOrByteRangeDigest;
                return;
            }
            // BouncyCastle.Cryptography 2.x dropped the legacy
            // `GetCertificates("Collection")` overload and the
            // IStore.GetMatches(selector) API. The new shape is
            // CmsSignedData.GetCertificates() returning IStore<X509Certificate>,
            // queried via EnumerateMatches(selector). selector=null returns
            // every certificate in the bundle.
            var store = cms.GetCertificates();
            var signers = cms.GetSignerInfos();
            var signerFound = false;
            var certificateFound = false;

            foreach (SignerInformation signer in signers.GetSigners())
            {
                signerFound = true;
                foreach (X509Certificate cert in store.EnumerateMatches(signer.SignerID))
                {
                    certificateFound = true;
                    if (!VerifySigner(cms, signer, cert, carriesDigest ? cms.SignedContent : signedContent, evidence, result))
                        return;
                }
            }

            if (!signerFound)
            {
                result.IsValid = false;
                result.StatusMessage = Messages.NoSignerInformationFoundInCMS;
            }
            else if (!certificateFound)
            {
                result.IsValid = false;
                result.StatusMessage = Messages.NoMatchingSigningCertificateFoundIn;
            }
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex) && ex is not OperationCanceledException)
        {
            // Keep the underlying reason in the message. It used to be dropped, so a
            // caller saw only "BouncyCastle verification failed" — which is what made
            // #1494 ("extra data found after object") look like a mystery rather than a
            // parse error with a precise cause.
            throw new InvalidOperationException($"CMS verification failed: {ex.Message}", ex);
        }
    }

    /// <summary>Check one signer's signature over <paramref name="content"/>, and then the certificate.</summary>
    /// <returns>False when the check stopped with an error, so no other certificate is worth trying.</returns>
    private bool VerifySigner(
        CmsSignedData cms, SignerInformation signer, X509Certificate cert, CmsProcessable content,
        SignatureEvidence evidence, SignatureVerificationResult result)
    {
        result.SignedBy = cert.SubjectDN.ToString();
        bool signatureValid;
        try
        {
            signatureValid = signer.Verify(cert);
        }
        catch (CmsVerifierCertificateNotValidException ex)
        {
            // The signer certificate was outside its validity window at the
            // signingTime attribute, so BouncyCastle never computed the digest.
            // Reporting this as a digest mismatch would claim tampering that was
            // never tested for, so integrity stays UNCHECKED (#1494).
            result.IsValid = false;
            result.StatusMessage =
                MessageText.Format(Messages.SigningCertificateWasNotValidAt, ex.Message);
            return false;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex) && ex is not OperationCanceledException)
        {
            // BouncyCastle throws both for a changed file and for a signature it cannot
            // check, so the digest decides which one this is (#2644).
            result.IsValid = false;
            if (SignedDigestDiffers(signer, content))
            {
                result.ByteRangeIntegrityChecked = true;
                result.ByteRangeIntegrityValid = false;
                result.StatusMessage = MessageText.Format(Messages.SignatureVerificationFailedOrByteRangeDigestMismatch, ex.Message);
            }
            else
            {
                result.StatusMessage = MessageText.Format(Messages.SignatureCouldNotBeVerified, ex.Message);
            }
            return false;
        }

        result.IsValid = signatureValid;
        result.ByteRangeIntegrityChecked = true;
        result.ByteRangeIntegrityValid = signatureValid;
        if (!signatureValid)
        {
            result.StatusMessage = Messages.SignatureVerificationFailedOrByteRangeDigest;
            return true;
        }

        result.StatusMessage = Messages.SignatureIsCryptographicallyValidAndByteRange;
        ExtractSigningTime(signer, result);

        // Trust is ADDITIONAL to validity, never a replacement:
        // only a cryptographically valid signature earns a trust
        // evaluation, and the consolidated State can only reach
        // ValidTrusted through both checks (#466).
        EvaluateTrust(cert, cms.GetCertificates(), evidence, result);
        ReadEvidence(cms, signer, cert, evidence, result);
        return true;
    }

    private void EvaluateTrust(
        X509Certificate signerCertificate,
        Org.BouncyCastle.Utilities.Collections.IStore<X509Certificate> certificateStore,
        SignatureEvidence evidence,
        SignatureVerificationResult result)
    {
        try
        {
            // Hand the evaluator every certificate embedded in the CMS bundle
            // so intermediates resolve without any network access.
            var candidates = certificateStore.EnumerateMatches(null).Concat(evidence.Certificates)
                .Select(c => c.GetEncoded())
                .ToList();
            var trust = _trustEvaluator.Evaluate(signerCertificate.GetEncoded(), candidates);
            result.SignerCertificate = signerCertificate.GetEncoded();
            result.TrustStatus = trust.Status;
            result.TrustDetails = trust.Details;
            result.ExpiredOn = trust.ExpiredOn;
            result.IsIssuerExpired = trust.IsIssuerExpired;
            result.IsIssuerRecognised = trust.IsIssuerRecognised;
            result.SealedBy = trust.SealedBy;
            result.CertificateValid = trust.Valid;
            if (trust.Status != SignatureTrustStatus.Trusted && !trust.IsIssuerRecognised)
                return;
            using var certificate = System.Security.Cryptography.X509Certificates.X509CertificateLoader
                .LoadCertificate(signerCertificate.GetEncoded());
            if (!SigningPurpose.Allows(certificate, result.IsTimestamp))
            {
                result.IsForAnotherPurpose = true;
                result.TrustStatus = SignatureTrustStatus.Untrusted;
                result.TrustDetails = result.IsTimestamp ? Messages.NotIssuedForTimestamps : Messages.NotIssuedForSigning;
            }
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            _diagnostics?.Invoke($"Trust-chain evaluation failed for signer {result.SignedBy}: {ex}");
            result.TrustStatus = SignatureTrustStatus.Indeterminate;
            result.TrustDetails = MessageText.Format(Messages.TrustEvaluationFailed, ex.Message);
        }
    }

    /// <summary>The timestamp in the signature, and what the file says about its certificate being cancelled.</summary>
    private void ReadEvidence(
        CmsSignedData cms, SignerInformation signer, X509Certificate certificate, SignatureEvidence evidence, SignatureVerificationResult result)
    {
        evidence = evidence.With(cms, signer);
        result.Cancellation = evidence.AnswerFor(certificate);
        if (result.IsTimestamp)
        {
            // The service's own clock, not what the PDF says about it.
            result.ClaimedTime = new DateTimeOffset(DateTime.SpecifyKind(
                new Org.BouncyCastle.Tsp.TimeStampToken(cms).TimeStampInfo.GenTime, DateTimeKind.Utc));
            return;
        }
        if (evidence.TimestampOf(signer) is not { } stamp)
        {
            // A signature with a timestamp stands or falls with that.
            if (result.SigningTime == default)
                return;
            var own = new DateTimeOffset(DateTime.SpecifyKind(result.SigningTime, DateTimeKind.Utc));
            if ((result.StatedTime is not { } stated || (own - stated).Duration() <= TimeSpan.FromDays(1))
                && evidence.HasListInSignature(signer, certificate, own))
                result.BackedTime = own;
            return;
        }
        result.StampedTime = stamp.Time;
        result.StampedBy = Excise.Core.Document.Signing.SignerName.Of(stamp.Service);
        var service = stamp.Service.GetEncoded();
        using var platformCertificate = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificate(service);
        result.IsStampTrusted = SigningPurpose.Allows(platformCertificate, isTimestamp: true)
            && _trustEvaluator.Evaluate(service, [.. stamp.Certificates, .. evidence.Certificates.Select(c => c.GetEncoded())]).Status
                == SignatureTrustStatus.Trusted;
    }

    /// <summary>
    /// Let trusted timestamps speak for the signatures they cover: one made before its certificate expired
    /// or was cancelled stays good.
    /// </summary>
    private static void ApplyEvidence(List<SignatureVerificationResult> results)
    {
        foreach (var result in results.Where(r => r.IsValid && r.IsIssuerRecognised))
        {
            var proven = results
                .Where(r => r.IsTimestamp && r.State == SignatureVerificationState.ValidTrusted && r.SignedLength > result.SignedLength)
                .Select(r => r.ClaimedTime)
                .Append(result.IsStampTrusted ? result.StampedTime : null)
                .Min();
            if (!result.IsForAnotherPurpose && result.ExpiredOn != null
                && proven is { } time && result.CertificateValid is var (from, to) && time >= from && time <= to)
            {
                result.TrustStatus = SignatureTrustStatus.Trusted;
                result.TrustDetails = Messages.ACertificateHasExpiredButA;
                result.ExpiredOn = null;
            }
            else if (result is { SealedBy: not null, IsForAnotherPurpose: false, ExpiredOn: not null, Cancellation.CancelledOn: null }
                && result.BackedTime is { } own && !(proven < own)
                && result.CertificateValid is var (start, end) && own >= start && own <= end)
            {
                result.TrustStatus = SignatureTrustStatus.Trusted;
                result.TrustDetails = Messages.ACertificateHasExpiredSinceThe;
                result.ExpiredAfterSealing = result.ExpiredOn;
                result.ExpiredOn = null;
            }
            if (result.Cancellation?.CancelledOn is { } cancelled && !(proven < cancelled))
            {
                result.IsCertificateCancelled = true;
                result.TrustStatus = SignatureTrustStatus.Untrusted;
                result.TrustDetails = Messages.TheIssuerCancelledTheCertificateAccording;
            }
        }
    }

    private void ExtractSigningTime(SignerInformation signer, SignatureVerificationResult result)
    {
        try
        {
            var attribute = signer.SignedAttributes?[Org.BouncyCastle.Asn1.Cms.CmsAttributes.SigningTime];
            if (attribute is { AttrValues.Count: > 0 })
            {
                result.SigningTime = Org.BouncyCastle.Asn1.Cms.Time
                    .GetInstance(attribute.AttrValues[0])
                    .ToDateTime();
                result.ClaimedTime = new DateTimeOffset(DateTime.SpecifyKind(result.SigningTime, DateTimeKind.Utc));
            }
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            _diagnostics?.Invoke($"Could not extract signing time for {result.SignedBy}: {ex}");
        }
    }
}
