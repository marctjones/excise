using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Org.BouncyCastle.Asn1;
using Org.BouncyCastle.Asn1.Ocsp;
using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Cms;
using Org.BouncyCastle.Ocsp;
using Org.BouncyCastle.Tsp;
using Org.BouncyCastle.X509;

namespace Excise.Core.Signatures;

/// <summary>What the issuer said about a certificate, in an answer the file carries.</summary>
/// <param name="AsOf">When the issuer said it.</param>
/// <param name="CancelledOn">When the certificate was cancelled; null when it had not been.</param>
internal sealed record CancellationAnswer(DateTimeOffset AsOf, DateTimeOffset? CancelledOn);

/// <summary>A timestamp inside a signature, whose own signature is intact.</summary>
internal sealed record SignatureTimestamp(DateTimeOffset Time, X509Certificate Service, IReadOnlyList<byte[]> Certificates);

/// <summary>
/// The evidence a file can carry for checking its signatures later, without the network: the document
/// security store (ISO 32000-2 §12.8.4.3) and what is inside the signatures themselves.
/// </summary>
/// <remarks>
/// It comes from whoever made the file, so an answer counts only when the issuer of the certificate in
/// question signed it, or a responder that issuer named. What cannot be read is passed over: it is then
/// as if the file had none.
/// </remarks>
internal sealed class SignatureEvidence
{
    /// <summary>More than any honest file has, so that one made to waste time does not.</summary>
    private const int MostItems = 200;

    private readonly List<X509Certificate> _certificates = [];
    private readonly List<byte[]> _ocsp = [];
    private readonly List<byte[]> _crls = [];

    /// <summary>The certificates in the file's store, which can fill a gap between a signer and an issuer.</summary>
    internal IReadOnlyList<X509Certificate> Certificates => _certificates;

    /// <summary>The document's store. A signature's own evidence is added by <see cref="With"/>.</summary>
    internal static SignatureEvidence Of(PdfDocument document)
    {
        var evidence = new SignatureEvidence();
        if (document.Resolve(document.Catalog.GetOptional("DSS") ?? PdfNull.Instance) is not PdfDictionary store)
            return evidence;
        foreach (var der in Streams(document, store, "Certs"))
            evidence.AddCertificate(der);
        evidence._ocsp.AddRange(Streams(document, store, "OCSPs"));
        evidence._crls.AddRange(Streams(document, store, "CRLs"));
        return evidence;
    }

    private static IEnumerable<byte[]> Streams(PdfDocument document, PdfDictionary store, string key)
    {
        if (document.Resolve(store.GetOptional(key) ?? PdfNull.Instance) is not PdfArray items)
            yield break;
        foreach (var item in items.Take(MostItems))
        {
            if (Read(() => (document.Resolve(item) as PdfStream)?.DecodedData) is { Length: > 0 } data)
                yield return data;
        }
    }

    /// <summary>This evidence and what one signature holds: Adobe's archived answers, and revocation lists.</summary>
    internal SignatureEvidence With(CmsSignedData cms, SignerInformation signer)
    {
        var both = new SignatureEvidence();
        both._certificates.AddRange(_certificates);
        both._ocsp.AddRange(_ocsp);
        both._crls.AddRange(_crls);
        both._certificates.AddRange(cms.GetCertificates().EnumerateMatches(null).Take(MostItems));
        var (lists, responses) = Archived(signer);
        both._crls.AddRange(lists);
        both._ocsp.AddRange(responses);
        Read<object>(() =>
        {
            both._crls.AddRange(cms.GetCrls().EnumerateMatches(null).Take(MostItems).Select(crl => crl.GetEncoded()));
            return null;
        });
        return both;
    }

    /// <summary>The answers that are part of what was signed: RevocationInfoArchival, ISO 32000-2 §12.8.3.3.2.</summary>
    private static (List<byte[]> Lists, List<byte[]> Responses) Archived(SignerInformation signer)
    {
        var (lists, responses) = (new List<byte[]>(), new List<byte[]>());
        Read<object>(() =>
        {
            if (signer.SignedAttributes?[new DerObjectIdentifier("1.2.840.113583.1.1.8")] is not { AttrValues.Count: 1 } archive)
                return null;
            foreach (var part in Asn1Sequence.GetInstance(archive.AttrValues[0]).Select(e => Asn1TaggedObject.GetInstance(e)))
            {
                var list = part.TagNo switch { 0 => lists, 1 => responses, _ => null };
                if (list != null)
                    list.AddRange(Asn1Sequence.GetInstance(part, declaredExplicit: true).Take(MostItems).Select(e => e.GetEncoded()));
            }
            return null;
        });
        return (lists, responses);
    }

    /// <summary>
    /// Whether the signature has in it a list of cancelled certificates that its issuer signed, that was current
    /// at <paramref name="time"/> and that does not name the certificate. The signature cannot be older than the
    /// list. That it is no younger, the list does not prove.
    /// </summary>
    internal bool HasListInSignature(SignerInformation signer, X509Certificate certificate, DateTimeOffset time)
    {
        if (_certificates.FirstOrDefault(c => IsIssuedBy(certificate, c)) is not { } issuer)
            return false;
        var lists = Archived(signer).Lists
            .Select(der => (Der: der, Answer: Read(() => FromCrl(der, certificate, issuer))))
            .Where(list => list.Answer != null)
            .ToList();
        return lists.All(list => list.Answer!.CancelledOn == null)
            && lists.Any(list => list.Answer!.AsOf <= time
                && Holds(() => new X509Crl(list.Der).NextUpdate is { } next && time <= Utc(next)));
    }

    /// <summary>What <paramref name="certificate"/>'s issuer last said about it; null when the file does not say.</summary>
    internal CancellationAnswer? AnswerFor(X509Certificate certificate)
    {
        if (_ocsp.Count == 0 && _crls.Count == 0)
            return null;
        var issuer = _certificates.FirstOrDefault(c => IsIssuedBy(certificate, c));
        if (issuer == null)
            return null;
        var answers = _ocsp.SelectMany(der => Read(() => FromOcsp(der, certificate, issuer).ToList()) ?? [])
            .Concat(_crls.Select(der => Read(() => FromCrl(der, certificate, issuer))).OfType<CancellationAnswer>());
        // The newest one, since a certificate can be cancelled later, or suspended and restored.
        return answers.OrderByDescending(a => a.AsOf).ThenByDescending(a => a.CancelledOn != null).FirstOrDefault();
    }

    private static IEnumerable<CancellationAnswer> FromOcsp(byte[] der, X509Certificate certificate, X509Certificate issuer)
    {
        if (new OcspResp(der).GetResponseObject() is not BasicOcspResp response || !IsAnsweredBy(response, issuer))
            yield break;
        foreach (var single in response.Responses)
        {
            var id = single.GetCertID();
            if (!id.SerialNumber.Equals(certificate.SerialNumber) || !id.MatchesIssuer(issuer))
                continue;
            var status = single.GetCertStatus();
            if (status is UnknownStatus)
                continue;
            yield return new CancellationAnswer(Utc(single.ThisUpdate),
                status is Org.BouncyCastle.Ocsp.RevokedStatus revoked ? Utc(revoked.RevocationTime) : null);
        }
    }

    /// <summary>The issuer itself, or a responder whose certificate the issuer signed for that purpose (RFC 6960 §4.2.2.2).</summary>
    private static bool IsAnsweredBy(BasicOcspResp response, X509Certificate issuer) =>
        Holds(() => response.Verify(issuer.GetPublicKey()))
        || response.GetCerts().Any(responder => IsIssuedBy(responder, issuer)
            && Holds(() => responder.GetExtendedKeyUsage()?.Contains(KeyPurposeID.id_kp_OCSPSigning) == true)
            && responder.IsValid(response.ProducedAt)
            && Holds(() => response.Verify(responder.GetPublicKey())));

    private static CancellationAnswer? FromCrl(byte[] der, X509Certificate certificate, X509Certificate issuer)
    {
        var crl = new X509Crl(der);
        // A partial list says nothing about the certificates it leaves out.
        if (!crl.IssuerDN.Equivalent(certificate.IssuerDN) || !Holds(() => { crl.Verify(issuer.GetPublicKey()); return true; })
            || crl.GetExtensionValue(X509Extensions.DeltaCrlIndicator) != null)
            return null;
        if (crl.GetRevokedCertificate(certificate.SerialNumber) is { } entry)
            return new CancellationAnswer(Utc(crl.ThisUpdate), Utc(entry.RevocationDate));
        if (crl.GetExtensionValue(X509Extensions.IssuingDistributionPoint) is { } extension
            && IssuingDistributionPoint.GetInstance(Asn1Object.FromByteArray(extension.GetOctets())) is var point
            && (point.OnlyContainsCACerts || point.OnlyContainsAttributeCerts || point.IsIndirectCrl || point.OnlySomeReasons != null))
            return null;
        return new CancellationAnswer(Utc(crl.ThisUpdate), null);
    }

    /// <summary>
    /// The timestamp a service put on a signature's value (RFC 3161, CAdES signature-time-stamp); null when
    /// there is none, or it belongs to another signature.
    /// </summary>
    internal SignatureTimestamp? TimestampOf(SignerInformation signer) => Read(() =>
    {
        if (signer.UnsignedAttributes?[Org.BouncyCastle.Asn1.Pkcs.PkcsObjectIdentifiers.IdAASignatureTimeStampToken]
            is not { AttrValues.Count: > 0 } attribute)
            return null;
        var token = new TimeStampToken(new CmsSignedData(attribute.AttrValues[0].GetEncoded()));
        var info = token.TimeStampInfo;
        var digest = Org.BouncyCastle.Security.DigestUtilities.CalculateDigest(info.MessageImprintAlgOid, signer.GetSignature());
        if (!digest.AsSpan().SequenceEqual(info.GetMessageImprintDigest()))
            return null;
        var certificates = token.GetCertificates();
        var service = certificates.EnumerateMatches(token.SignerID).FirstOrDefault()
            ?? _certificates.Find(token.SignerID.Match); // A service may leave its certificate out.
        if (service == null)
            return null;
        token.Validate(service);
        return new SignatureTimestamp(Utc(info.GenTime), service, certificates.EnumerateMatches(null).Select(c => c.GetEncoded()).ToList());
    });

    private void AddCertificate(byte[] der)
    {
        if (Read(() => new X509CertificateParser().ReadCertificate(der)) is { } certificate)
            _certificates.Add(certificate);
    }

    private static bool IsIssuedBy(X509Certificate certificate, X509Certificate issuer) =>
        certificate.IssuerDN.Equivalent(issuer.SubjectDN)
        && !certificate.Equals(issuer)
        && Holds(() => { certificate.Verify(issuer.GetPublicKey()); return true; });

    private static DateTimeOffset Utc(DateTime time) => new(DateTime.SpecifyKind(time, DateTimeKind.Utc));

    private static bool Holds(Func<bool> check)
    {
        try
        {
            return check();
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            return false;
        }
    }

    private static T? Read<T>(Func<T?> read) where T : class
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            return null;
        }
    }

    /// <summary>
    /// Whether what follows a signature is a proper addition to the file: its own cross-reference section,
    /// which the end of the file points to, and nothing after that. Loose bytes are not evidence.
    /// </summary>
    internal static bool EndsWithOwnUpdate(string path, long signedLength)
    {
        const int mostBytes = 32 * 1024 * 1024;
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (file.Length - signedLength is <= 0 or > mostBytes)
            return false;
        file.Position = Math.Max(signedLength, file.Length - 1024);
        var bytes = new byte[file.Length - file.Position];
        file.ReadExactly(bytes);
        var end = System.Text.RegularExpressions.Regex.Match(
            System.Text.Encoding.Latin1.GetString(bytes), @"startxref\s+(\d{1,18})\s+%%EOF\s*\z",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        return end.Success && long.Parse(end.Groups[1].ValueSpan, System.Globalization.CultureInfo.InvariantCulture) >= signedLength;
    }
}
