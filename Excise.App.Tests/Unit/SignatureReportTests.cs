using System;
using System.Globalization;
using System.Linq;
using AwesomeAssertions;
using Excise.App.Models;
using Excise.App.Services;
using Excise.Core.Document.Signing;
using Excise.Signatures;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>What the notice over a signed file says (#2558).</summary>
public class SignatureReportTests
{
    private static SignatureVerificationResult Signature(
        string? signer, long length, bool coversAll,
        SignatureTrustStatus trust = SignatureTrustStatus.Trusted, bool isValid = true, bool isBroken = false) => new()
    {
        SignerName = signer,
        SignedLength = length,
        CoversWholeDocument = coversAll,
        IsValid = isValid,
        TrustStatus = trust,
        ByteRangeStructureChecked = true,
        ByteRangeStructureValid = true,
        ByteRangeIntegrityChecked = isValid || isBroken,
        ByteRangeIntegrityValid = isValid,
        StatusMessage = "the certificate data cannot be read",
    };

    private static (NoticeSeverity, string, string) Notice(params SignatureVerificationResult[] results)
    {
        var report = new SignatureReport(results);
        return (report.Severity, report.Title, report.Message);
    }

    [Fact]
    public void OneSignature_EachResult()
    {
        Notice(Signature("Ann Lee", 10, true)).Should().Be(
            (NoticeSeverity.Success, "Signed by Ann Lee", "Not changed since signing."));
        Notice(Signature("Ann Lee", 10, true, SignatureTrustStatus.Untrusted)).Should().Be(
            (NoticeSeverity.Warning, "Signed, signer not confirmed",
            "The file has not changed since signing, but this computer does not recognise who issued Ann Lee's certificate."));
        Notice(Signature("Ann Lee", 10, false)).Should().Be(
            (NoticeSeverity.Warning, "Signed by Ann Lee, then added to", "Something was added to the file after this signature."));
        Notice(Signature("Ann Lee", 10, true, isValid: false, isBroken: true)).Should().Be(
            (NoticeSeverity.Error, "Signature does not match",
            "The file changed after Ann Lee signed it, or the signature is damaged."));
        Notice(Signature(null, 0, false, isValid: false)).Should().Be(
            (NoticeSeverity.Warning, "Signature could not be checked",
            "Excise could not check it: the certificate data cannot be read."));
    }

    [Fact]
    public void AddedToAndNotRecognised_SaysBoth_AndDoesNotGiveTheNameAsAFact()
    {
        var (severity, title, message) = Notice(Signature("Ann Lee", 10, false, SignatureTrustStatus.Untrusted));

        severity.Should().Be(NoticeSeverity.Warning);
        title.Should().Be("Signed, then added to");
        message.Should().Contain("Something was added").And.Contain("does not recognise");
    }

    [Fact]
    public void Several_TheEarlierOnesAreCoveredByTheLast()
    {
        Notice(Signature("Bo Chen", 20, true), Signature("Ann Lee", 10, false)).Should().Be(
            (NoticeSeverity.Success, "Signed by 2 people", "The last signature covers the whole file."));
        new SignatureReport([Signature("Bo Chen", 20, true), Signature("Ann Lee", 10, false)])
            .Signatures.Select(s => (s.Signer, s.Sentence)).Should().Equal(
                ("Ann Lee", "What was signed has not changed."), ("Bo Chen", "Not changed since signing."));
    }

    [Fact]
    public void Several_NotEveryIssuerRecognised()
    {
        Notice(Signature("Ann Lee", 10, false), Signature("Bo Chen", 20, true, SignatureTrustStatus.Untrusted)).Should().Be(
            (NoticeSeverity.Warning, "Signed, not every signer confirmed",
            "The file has not changed since the last signature, but this computer does not recognise who issued every certificate."));
    }

    [Fact]
    public void Several_TheMostSeriousResultIsTheOneSaid()
    {
        var (severity, title, message) = Notice(
            Signature("Ann Lee", 10, false, isValid: false, isBroken: true),
            Signature("Bo Chen", 20, true, SignatureTrustStatus.Untrusted));

        severity.Should().Be(NoticeSeverity.Error);
        title.Should().Be("A signature does not match");
        message.Should().Contain("Ann Lee");
    }

    [Fact]
    public void ATimestamp_IsNotAPersonWhoSigned()
    {
        var timestamp = Signature("Time Service", 20, true);
        timestamp.IsTimestamp = true;

        // What the timestamp covers was added after Ann Lee signed, and she did not sign it.
        Notice(Signature("Ann Lee", 10, false), timestamp).Item2.Should().Be("Signed by Ann Lee, then added to");
        Notice(timestamp).Item2.Should().Be("Dated by a timestamp service");
    }

    [Theory]
    [InlineData(true, false, "Signed, certificate expired", "but Ann Lee's certificate expired on {0}.")]
    [InlineData(true, true, "Signed, certificate expired", "but the certificate of the issuer of Ann Lee's certificate expired on {0}.")]
    [InlineData(false, false, "Signed, signer not confirmed",
        "but this computer does not recognise who issued Ann Lee's certificate, which expired on {0}.")]
    [InlineData(false, true, "Signed, signer not confirmed", "but this computer does not recognise who issued Ann Lee's certificate.")]
    public void ExpiredCertificate_IsNotCalledUnknown(bool isIssuerRecognised, bool isIssuerExpired, string title, string message)
    {
        // #2701
        var expired = new DateTimeOffset(new DateTime(2025, 5, 3, 12, 0, 0, DateTimeKind.Local));
        var signature = Signature("Ann Lee", 10, true, SignatureTrustStatus.Untrusted);
        (signature.ExpiredOn, signature.IsIssuerRecognised, signature.IsIssuerExpired) = (expired, isIssuerRecognised, isIssuerExpired);

        Notice(signature).Should().Be((NoticeSeverity.Warning, title,
            "The file has not changed since signing, " + string.Format(CultureInfo.CurrentCulture, message, $"{expired:d}")));
    }

    [Fact]
    public void SignedAgain_ThoughTheFirstSignerAllowedNoChanges_IsAWarning()
    {
        // #2714
        var ann = Signature("Ann Lee", 10, false);
        ann.BeforeNext = ChangesBeforeNextSignature.None with { Limit = ChangeLimit.NoChanges, LimitedBy = "Ann Lee" };

        Notice(ann, Signature("Bo Chen", 20, true)).Should().Be(
            (NoticeSeverity.Warning, "Signed by 2 people, after the file was locked",
            "What was signed has not changed. Ann Lee allowed no changes after signing, but someone signed the file again."));

        var timestamp = Signature("Time Service", 20, true);
        timestamp.IsTimestamp = true;
        new SignatureReport([ann, timestamp]).Signatures[0].Sentence.Should().NotContain("allowed no changes");
    }
}
