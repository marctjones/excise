using System;
using System.IO;
using AwesomeAssertions;
using Excise.App.Models;
using Excise.App.Services;
using Excise.Core.Signatures;
using Excise.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>
/// The notice for real files that DocuSign and Acrobat Sign sealed, checked as the app does it: with this
/// computer's own list of issuers and the Adobe root that Excise carries. <see cref="PlatformSealTests"/> has
/// the same cases with certificates made here. scripts/download-sealed-contracts.sh fetches the files. They
/// name real people, so a failure must show nothing but the notice.
/// </summary>
public sealed class SealedContractTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("excise-sealed-").FullName;

    public SealedContractTests() => File.Delete(AppPaths.CertificatesPath);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Theory]
    [InlineData("docusign", "DocuSign")]
    [InlineData("acrobat-sign", "Acrobat Sign")]
    [InlineData("acrobat-sign-older-name", "Acrobat Sign")]
    public void ARealSeal_NamesTheService_AndSaysTheFileIsUnchanged(string name, string service)
    {
        var report = Check(Contract(name));

        report.Signatures.Should().HaveCount(1);
        // Acrobat Sign's certificates have expired, but its own date and the issuer's list in the seal agree.
        // DocuSign puts no list in the seal, so its file gets a warning once the certificate runs out in May 2028.
        var isExpired = service == "DocuSign" && report.Signatures[0].Result.ExpiredOn != null;
        report.Title.Should().Be(isExpired ? $"Sealed by {service}, certificate expired" : $"Sealed by {service}");
        report.Severity.Should().Be(isExpired ? NoticeSeverity.Warning : NoticeSeverity.Success);
        report.Message.Should().StartWith($"The file has not changed since {service} sealed it")
            .And.EndWith("The seal does not show who signed.");
    }

    [Theory]
    [InlineData("docusign")]
    [InlineData("acrobat-sign")]
    public void ARealSeal_OnAChangedFile_DoesNotMatch(string name)
    {
        var bytes = File.ReadAllBytes(Contract(name));
        // The version in the first line, "%PDF-1.x". The seal covers it, and the file still opens.
        bytes[7] = bytes[7] == (byte)'5' ? (byte)'6' : (byte)'5';

        var report = Check(Save(bytes));

        report.Severity.Should().Be(NoticeSeverity.Error);
        report.Title.Should().Be("Signature does not match");
    }

    [Theory]
    [InlineData("docusign")]
    [InlineData("acrobat-sign")]
    public void ARealSeal_OnAFileThatWasAddedTo_SaysSo(string name)
    {
        var report = Check(Save([.. File.ReadAllBytes(Contract(name)), .. "\n% more\n"u8]));

        report.Severity.Should().Be(NoticeSeverity.Warning);
        report.Title.Should().EndWith("then added to");
        report.Message.Should().StartWith("Something was added to the file after ");
    }

    private static string Contract(string name)
    {
        var relativePath = $"test-pdfs/sealed-contracts/{name}.pdf";
        var path = TestRepoLayout.FindFile(relativePath);
        Assert.SkipWhen(path == null, TestRepoLayout.AbsenceReason($"the sealed contract \"{name}\"", relativePath));
        return path!;
    }

    private string Save(byte[] bytes)
    {
        var path = Path.Combine(_dir, "contract.pdf");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static SignatureReport Check(string path) => new(new SignatureVerificationService(
        trustEvaluator: new UserTrustEvaluator(new KnownCertificates(NullLogger<KnownCertificates>.Instance))).VerifySignatures(path));
}
