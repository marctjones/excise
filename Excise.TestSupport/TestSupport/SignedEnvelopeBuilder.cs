using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using Org.BouncyCastle.Cms;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Utilities.Collections;
using BcCertificate = Org.BouncyCastle.X509.X509Certificate;

namespace Excise.TestSupport;

/// <summary>Makes <c>.p7m</c> files: a CMS signature with the document inside.</summary>
internal static class SignedEnvelopeBuilder
{
    /// <summary>One envelope around <paramref name="content"/>, signed by everyone in <paramref name="signers"/>.</summary>
    internal static byte[] Sign(byte[] content, params X509Certificate2[] signers) => Sign(content, isDetached: false, signers);

    internal static byte[] Sign(byte[] content, bool isDetached, params X509Certificate2[] signers)
    {
        var generator = new CmsSignedDataGenerator();
        foreach (var signer in signers)
            generator.AddSigner(KeyOf(signer), Bouncy(signer), CmsSignedGenerator.DigestSha256);
        generator.AddCertificates(CollectionUtilities.CreateStore(signers.Select(Bouncy)));
        return generator.Generate(new CmsProcessableByteArray(content), encapsulate: !isDetached).GetEncoded("DER");
    }

    /// <summary>The same envelope, with <paramref name="countersigner"/>'s signature on its first signer's.</summary>
    internal static byte[] Countersign(byte[] envelope, X509Certificate2 countersigner)
    {
        var cms = new CmsSignedData(envelope);
        var generator = new CmsSignedDataGenerator();
        generator.AddSigner(KeyOf(countersigner), Bouncy(countersigner), CmsSignedGenerator.DigestSha256);
        var signers = cms.GetSignerInfos().GetSigners().ToList();
        signers[0] = SignerInformation.AddCounterSigners(signers[0], generator.GenerateCounterSigners(signers[0]));
        var certificates = cms.GetCertificates().EnumerateMatches(null).Append(Bouncy(countersigner));
        cms = CmsSignedData.ReplaceSigners(cms, new SignerInformationStore(signers));
        return CmsSignedData.ReplaceCertificatesAndCrls(cms, CollectionUtilities.CreateStore(certificates), cms.GetCrls(), null)
            .GetEncoded();
    }

    /// <summary>An S/MIME message that only <paramref name="reader"/> can open.</summary>
    internal static byte[] Encrypt(byte[] content, X509Certificate2 reader)
    {
        var generator = new CmsEnvelopedDataGenerator();
        generator.AddKeyTransRecipient(Bouncy(reader));
        return generator.Generate(new CmsProcessableByteArray(content), new Org.BouncyCastle.Asn1.DerObjectIdentifier(CmsEnvelopedGenerator.Aes256Cbc)).GetEncoded();
    }

    private static BcCertificate Bouncy(X509Certificate2 certificate) => DotNetUtilities.FromX509Certificate(certificate);

    private static Org.BouncyCastle.Crypto.AsymmetricKeyParameter KeyOf(X509Certificate2 certificate)
    {
        using var key = certificate.GetRSAPrivateKey()!;
        return DotNetUtilities.GetRsaKeyPair(key).Private;
    }
}
