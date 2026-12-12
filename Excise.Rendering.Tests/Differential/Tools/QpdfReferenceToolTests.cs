using System.IO;
using AwesomeAssertions;
using Excise.Rendering.Differential;
using Excise.TestSupport;
using Xunit;

namespace Excise.Rendering.Tests.Differential.Tools;

[Trait("Kind", "Oracle")]
public class QpdfReferenceToolTests
{
    private static string? EncryptedFixture =>
        TestRepoLayout.FindFile("test-pdfs", "poppler", "unittestcases", "encrypted-256.pdf");

    // encrypted-256.pdf (above) is owner-password-only — its /U string does
    // NOT validate against an empty password (confirmed against both excise's
    // own decrypt handler and qpdf: both reject it, tracked as excise#324 for
    // the "owner password only" case). "Gday garçon - owner.pdf" genuinely
    // opens with an empty user password (confirmed via `qpdf --check`),
    // so it's the correct fixture for a decrypt-succeeds test.
    private static string? EmptyPasswordEncryptedFixture =>
        TestRepoLayout.FindFile("test-pdfs", "poppler", "unittestcases", "Gday garçon - owner.pdf");

    [Fact]
    public void IsEncrypted_OnAnEncryptedFixture_ReturnsTrue()
    {
        Excise.TestSupport.OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not on PATH");
        Assert.SkipUnless(EncryptedFixture != null, TestRepoLayout.AbsenceReason(
            "test-pdfs/poppler corpus", "test-pdfs/poppler/unittestcases/encrypted-256.pdf"));

        QpdfReferenceTool.IsEncrypted(EncryptedFixture!).Should().BeTrue(
            "qpdf's own independent parser must agree this file is encrypted");
    }

    [Fact]
    public void ShowEncryption_OnAnEncryptedFixture_ReportsAesV3AndRSix()
    {
        Excise.TestSupport.OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not on PATH");
        Assert.SkipUnless(EncryptedFixture != null, TestRepoLayout.AbsenceReason(
            "test-pdfs/poppler corpus", "test-pdfs/poppler/unittestcases/encrypted-256.pdf"));

        var output = QpdfReferenceTool.ShowEncryption(EncryptedFixture!);

        output.Should().NotBeNull();
        output.Should().Contain("R = 6", "the fixture is AES-256 (R6) encrypted");
        output.Should().Contain("AESv3", "qpdf's independent parser must identify the AES-256 stream cipher");
    }

    [Fact]
    public void Decrypt_WithEmptyUserPassword_ProducesAReadablePlaintextFile()
    {
        Excise.TestSupport.OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not on PATH");
        Assert.SkipUnless(EmptyPasswordEncryptedFixture != null, TestRepoLayout.AbsenceReason(
            "test-pdfs/poppler corpus", "test-pdfs/poppler/unittestcases/Gday garçon - owner.pdf"));

        var outputPath = Path.Combine(Path.GetTempPath(), $"excise-qpdf-decrypt-test-{System.Guid.NewGuid():N}.pdf");
        try
        {
            // This is qpdf independently deriving the file key from an
            // empty password and stripping /Encrypt — not excise reading its
            // own output.
            var succeeded = QpdfReferenceTool.Decrypt(EmptyPasswordEncryptedFixture!, outputPath);

            succeeded.Should().BeTrue();
            File.Exists(outputPath).Should().BeTrue();
            QpdfReferenceTool.IsEncrypted(outputPath).Should().BeFalse(
                "the decrypted output must no longer carry an /Encrypt dictionary");
        }
        finally
        {
            if (File.Exists(outputPath)) File.Delete(outputPath);
        }
    }

    [Fact]
    public void IsAvailable_IsStableAcrossRepeatedReads()
    {
        // Not gated on Assert.SkipUnless — this test's whole point is to
        // exercise the Lazy<bool> caching regardless of whether qpdf
        // happens to be installed in a given environment.
        var first = QpdfReferenceTool.IsAvailable;
        QpdfReferenceTool.IsAvailable.Should().Be(first);
    }

}
