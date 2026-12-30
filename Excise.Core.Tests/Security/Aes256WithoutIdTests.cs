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
/// /ID must open. R2-R4 mix /ID into the key; without one it counts as empty.
/// </summary>
public sealed class Aes256WithoutIdTests
{
    private static string Bug644()
    {
        var path = TestRepoLayout.FindFile("test-pdfs", "pdfium", "bug_644.pdf");
        Assert.SkipWhen(path is null,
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

    /// <summary>Such files exist, made with an empty /ID. MuPDF, PDFium, Poppler, pdf.js and pypdf open them.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("user")]
    public void AnAes128FileWithoutId_Opens_AndSoDoesItsSavedCopy(string password)
    {
        var options = new PdfEncryptionOptions { UserPassword = password, Algorithm = PdfEncryptionAlgorithm.Aes128 };
        using var source = PdfDocument.Open(new RawPdf("Ordinary page text") { Trailer = "/ID [<> <>]", Version = "1.4" }.Build());
        var text = Encoding.Latin1.GetString(source.SaveToBytes(options));
        var at = text.LastIndexOf("/ID", StringComparison.Ordinal);
        var end = text.IndexOf(']', at) + 1;
        var withoutId = Encoding.Latin1.GetBytes(text[..at] + new string(' ', end - at) + text[end..]);

        using var document = PdfDocument.Open(withoutId, new PdfOpenOptions { UserPassword = password });
        document.GetPage(1).Text.Should().Contain("Ordinary page text");
        var saved = document.SaveToBytes(document.GetReEncryptionOptions(password)!);

        using var reopened = PdfDocument.Open(saved, new PdfOpenOptions { UserPassword = password });
        reopened.GetPage(1).Text.Should().Contain("Ordinary page text");
    }

    /// <summary>An AES-128 file that doesn't say how long its key is; it can only be 128 bits.</summary>
    [Fact]
    public void AnAes128FileWithoutAKeyLength_Opens()
    {
        using var source = PdfDocument.Open(new RawPdf("Ordinary page text") { Version = "1.4" }.Build());
        var text = Encoding.Latin1.GetString(source.SaveToBytes(new PdfEncryptionOptions { Algorithm = PdfEncryptionAlgorithm.Aes128 }));
        text.Should().Contain("/Length 128");

        using var document = PdfDocument.Open(Encoding.Latin1.GetBytes(text.Replace("/Length 128", "           ")));

        document.GetPage(1).Text.Should().Contain("Ordinary page text");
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
