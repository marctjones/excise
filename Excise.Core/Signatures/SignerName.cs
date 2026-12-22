using System;
using System.IO;
using System.Linq;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Cms;
using Org.BouncyCastle.X509;

namespace Excise.Core.Signatures;

/// <summary>The name to call a signer by in a sentence. A claim until the signature is checked.</summary>
internal static class SignerName
{
    /// <summary>From the signer's certificate, or else the signature's own <c>/Name</c>; null for neither.</summary>
    internal static string? Of(PdfDocument document, PdfDictionary signature)
    {
        try
        {
            if (document.Resolve(signature.GetOptional("Contents") ?? PdfNull.Instance) is PdfString contents
                && SignatureContentsReader.Read(contents.Bytes) is { IsValid: true } read)
            {
                var cms = new CmsSignedData(read.CmsBytes);
                var signer = cms.GetSignerInfos().GetSigners().FirstOrDefault();
                if (signer != null && cms.GetCertificates().EnumerateMatches(signer.SignerID).FirstOrDefault() is { } certificate
                    && Of(certificate) is { } name)
                    return name;
            }
        }
        catch (Exception ex) when (ex is CmsException or IOException or ArgumentException or InvalidCastException or InvalidOperationException)
        {
            // A signature that cannot be read can still say who made it.
        }
        return document.Resolve(signature.GetOptional("Name") ?? PdfNull.Instance) is PdfString { Value: { Length: > 0 } claimed }
            ? UnicodeTextSafety.EscapeForDisplay(claimed)
            : null;
    }

    /// <summary>The certificate's common name, or else its organisation, made safe to show (#1205).</summary>
    internal static string? Of(X509Certificate certificate)
    {
        var subject = certificate.SubjectDN;
        var name = subject.GetValueList(X509Name.CN).LastOrDefault() ?? subject.GetValueList(X509Name.O).LastOrDefault();
        return string.IsNullOrWhiteSpace(name) ? null : UnicodeTextSafety.EscapeForDisplay(name);
    }
}
