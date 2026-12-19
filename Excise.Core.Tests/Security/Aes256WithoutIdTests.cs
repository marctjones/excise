using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Parsing;
using Excise.Core.Encryption;
using Excise.Core.Tests.TestSupport;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Security;

/// <summary>
/// #2248: R5/R6 (AES-256, /V 5) derive the file key from the password and /U /UE
/// only (ISO 32000-2 §7.6.4.3.3, Algorithm 2.A), so a document with no trailer
/// /ID must open. R2-R4 mix /ID into the key and keep refusing such a file.
/// </summary>
public sealed class Aes256WithoutIdTests
{
    private static string Bug644()
    {
        var path = TestRepoLayout.FindFile("test-pdfs", "pdfium", "bug_644.pdf");
        OracleTools.Require(path is not null,
            TestRepoLayout.AbsenceReason("pdfium bug_644.pdf", "test-pdfs/pdfium/bug_644.pdf"));
        return path!;
    }

    [Fact]
    public void Bug644_AesV3WithoutId_OpensAndAgreesWithQpdfAndMutool()
    {
        var path = Bug644();
        var password = CorpusPasswords.For(path)!;
        var qpdf = Qpdf.Find();
        OracleTools.Require(qpdf is not null, "qpdf not on PATH");
        OracleTools.Require(MutoolTextOracle.IsAvailable, "mutool is not on PATH");

        using var doc = CorpusPasswords.Open(path);
        doc.PageCount.Should().Be(1);

        var decrypted = Qpdf.Decrypt(qpdf!, File.ReadAllBytes(path), password);
        MutoolTextOracle.ExtractPage(decrypted, 1).Trim()
            .Should().Be(doc.GetPage(1).Text.Trim(),
                "the independent tool reads the same page text from qpdf's decrypted copy");
    }

    [Fact]
    public void Bug644_SaveRoundTrip_StaysEncryptedAndReadable()
    {
        var path = Bug644();
        var password = CorpusPasswords.For(path)!;
        var qpdf = Qpdf.Find();
        OracleTools.Require(qpdf is not null, "qpdf not on PATH");

        using var doc = CorpusPasswords.Open(path);
        var saved = doc.SaveToBytes(doc.GetReEncryptionOptions(password)!);

        using var reopened = PdfDocument.Open(saved, new PdfOpenOptions { UserPassword = password });
        reopened.GetReEncryptionOptions(password)!.Algorithm.Should().Be(PdfEncryptionAlgorithm.Aes256);
        reopened.PageCount.Should().Be(1);

        // qpdf, with its own crypto, must accept the saved file under the same password.
        Qpdf.Decrypt(qpdf!, saved, password).Length.Should().BeGreaterThan(0);
        Encoding.Latin1.GetString(saved).Should().Contain("/ID",
            "the writer gives a document that had none a fresh /ID, as it does for plain files");
    }

    [Theory]
    [InlineData("/V 1 /R 2")]
    [InlineData("/V 4 /R 4")]
    public void LegacyRevisionWithoutId_StillRefused(string revision)
    {
        // Same-length edits keep the xref offsets valid.
        var text = Encoding.Latin1.GetString(MissingIdDocument());
        text = text.Replace("/V 1 /R 2", revision).Replace("/ID []", "      ");
        var act = () => PdfDocument.Open(new MemoryStream(Encoding.Latin1.GetBytes(text)));
        act.Should().Throw<PdfParseException>().WithMessage("*ID array*");
    }

    private static byte[] MissingIdDocument()
    {
        var ms = new MemoryStream();
        var offsets = new long[5];
        void W(string s) => ms.Write(Encoding.Latin1.GetBytes(s + "\n"));
        W("%PDF-1.4");
        offsets[1] = ms.Position; W("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj");
        offsets[2] = ms.Position; W("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj");
        offsets[3] = ms.Position; W("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>\nendobj");
        offsets[4] = ms.Position; W("4 0 obj\n<< /Filter /Standard /V 1 /R 2 >>\nendobj");
        var xref = ms.Position;
        W("xref\n0 5\n0000000000 65535 f ");
        for (var i = 1; i <= 4; i++) W($"{offsets[i]:D10} 00000 n ");
        W("trailer\n<< /Root 1 0 R /Size 5 /Encrypt 4 0 R /ID [] >>");
        W($"startxref\n{xref}\n%%EOF");
        return ms.ToArray();
    }

    private static class Qpdf
    {
        public static string? Find()
        {
            foreach (var d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(d)) continue;
                var c = Path.Combine(d, "qpdf");
                if (File.Exists(c)) return c;
            }
            return null;
        }

        public static byte[] Decrypt(string qpdf, byte[] encrypted, string password)
        {
            var dir = Path.Combine(Path.GetTempPath(), $"excise-qdec-{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            try
            {
                var input = Path.Combine(dir, "in.pdf");
                var output = Path.Combine(dir, "out.pdf");
                File.WriteAllBytes(input, encrypted);
                var start = new ProcessStartInfo(qpdf)
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                };
                foreach (var a in new[] { "--decrypt", "--password=" + password, input, output })
                    start.ArgumentList.Add(a);
                using var process = Process.Start(start)!;
                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(30_000))
                {
                    process.Kill(entireProcessTree: true);
                    throw new TimeoutException("qpdf --decrypt exceeded 30 seconds");
                }
                // Exit 3 = succeeded with warnings (bug_644 has a damaged xref).
                if (process.ExitCode is not (0 or 3))
                    throw new InvalidOperationException($"qpdf exited {process.ExitCode}: {stderr.Result}");
                return File.ReadAllBytes(output);
            }
            finally
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }
}
