using System.Globalization;
using Excise.Core.Primitives;
using Excise.Core.Signatures;
using System.Collections.Generic;
using System.Text;

namespace Excise.App.Services;

internal sealed class SignatureVerificationSummaryFormatter
{
    public string Format(IReadOnlyList<SignatureVerificationResult> results)
    {
        var summary = new StringBuilder();

        for (var i = 0; i < results.Count; i++)
        {
            var result = results[i];
            if (i > 0)
            {
                summary.AppendLine();
            }

            // #1205: the signature field name and the signer DN are both
            // document-supplied identity claims, and this summary is where a
            // user decides whether to trust the signature. A bidi override in a
            // Subject DN can make an untrusted signer read as a trusted one.
            summary.AppendLine(UiText.Format(Strings.Signature2, result.IsAroundFile ? Strings.AroundTheFileP7m : Safe(ValueOrUnknown(result.SignatureName))));
            summary.AppendLine(UiText.Format(Strings.Overall, result.IsForAnotherPurpose ? AnotherPurpose : FormatOverallState(result.State)));
            summary.AppendLine(result.IsAroundFile ? UiText.Format(Strings.CMSSignatureCheckTheFileInside, result.IsValid ? Strings.Passed : Strings.Failed) : UiText.Format(Strings.CMSSignatureCheckCMSBytesAnd, result.IsValid ? Strings.Passed : Strings.Failed));
            summary.AppendLine(UiText.Format(Strings.Signer, Safe(ValueOrUnknown(result.SignedBy))));
            if (Excise.Core.Primitives.UnicodeTextSafety.ContainsBidiControl(result.SignedBy))
            {
                summary.AppendLine(
                    "  " + Strings.TheSignerNameContainsTextDirection);
            }
            summary.AppendLine(result.SigningTime == default
                ? Strings.SigningTimeNotExtracted
                : UiText.Format(Strings.SigningTime, result.SigningTime));

            if (!string.IsNullOrWhiteSpace(result.StatusMessage))
            {
                summary.AppendLine(UiText.Format(Strings.Details2, Safe(result.StatusMessage)));
            }

            if (result.UnsignedTrailingContentBytes > 0)
            {
                // #1494: ISO 32000-2 12.8.3.3.1 requires /Contents to be zero-padded.
                // Anything else sits inside the signature field, authenticated by neither
                // the ByteRange digest nor the CMS object — a place to carry data that a
                // "valid signature" verdict says nothing about.
                summary.AppendLine(
                    "  " + UiText.Format(Strings.BytesOfNonZeroDataFollow, result.UnsignedTrailingContentBytes));
            }

            if (!result.IsAroundFile)
            {
                summary.AppendLine(UiText.Format(Strings.ByteRangeStructure, FormatByteRangeStructureStatus(result)));
                summary.AppendLine(UiText.Format(Strings.SignedByteRangeDigest, FormatByteRangeDigestStatus(result)));
                summary.AppendLine(UiText.Format(Strings.CoversWholeDocument, result.CoversWholeDocument ? Strings.Yes2 : Strings.No2));
            }
            summary.AppendLine(UiText.Format(Strings.CertificateTrustChain, FormatTrustStatus(result)));
        }

        if (results.Count > 0)
        {
            summary.AppendLine();
        }

        summary.AppendLine(Strings.SignerTrustIsCheckedAgainstThe);
        return summary.ToString().TrimEnd();
    }

    private static string ValueOrUnknown(string value) =>
        string.IsNullOrWhiteSpace(value) ? Strings.Unknown : value;

    private static string AnotherPurpose =>
        Strings.ValidSignatureButTheSignerIs;

    // The strong phrase "trusted signer" is reserved for ValidTrusted: no other
    // state may emit wording that overclaims trust (#466 acceptance criterion).
    private static string FormatOverallState(SignatureVerificationState state) => state switch
    {
        SignatureVerificationState.ValidTrusted =>
            Strings.VALIDSignatureFromATrustedSigner,
        SignatureVerificationState.ValidUntrusted =>
            Strings.ValidSignatureButTheSignerIsUNTRUSTEDCryptographically,
        SignatureVerificationState.ValidTrustUnknown =>
            Strings.ValidSignatureSignerTrustCouldNot,
        SignatureVerificationState.Invalid =>
            Strings.INVALIDTheDocumentDoesNotMatch,
        _ =>
            Strings.CouldNotBeVerifiedMalformedOr
    };

    /// <summary>#1205 — make invisible/bidi controls explicit on a trust display.</summary>
    private static string Safe(string? value) =>
        Excise.Core.Primitives.UnicodeTextSafety.EscapeForDisplay(value);

    private static string FormatTrustStatus(SignatureVerificationResult result)
    {
        // #1205: TrustDetails is built from the certificate chain's Subject
        // DNs — document-embedded identity text on a trust display.
        var details = string.IsNullOrWhiteSpace(result.TrustDetails)
            ? string.Empty
            : $" — {Safe(result.TrustDetails)}";

        return result.TrustStatus switch
        {
            SignatureTrustStatus.Trusted => $"trusted{details}",
            SignatureTrustStatus.Untrusted => UiText.Format(Strings.UNTRUSTED, details),
            SignatureTrustStatus.Indeterminate => UiText.Format(Strings.CouldNotBeEvaluated, details),
            _ => Strings.NotEvaluatedRequiresACryptographicallyValid
        };
    }

    private static string FormatByteRangeStructureStatus(SignatureVerificationResult result)
    {
        if (!result.ByteRangeStructureChecked)
        {
            return Strings.NotChecked;
        }

        return result.ByteRangeStructureValid ? Strings.Passed : Strings.Failed;
    }

    private static string FormatByteRangeDigestStatus(SignatureVerificationResult result)
    {
        if (!result.ByteRangeIntegrityChecked)
        {
            return Strings.NotChecked;
        }

        return result.ByteRangeIntegrityValid ? Strings.Passed : Strings.Failed;
    }
}
