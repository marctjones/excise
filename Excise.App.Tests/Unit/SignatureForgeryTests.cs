using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using AwesomeAssertions;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.Core.Signatures;
using Excise.TestSupport;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>
/// Known ways to forge a signed PDF never get a green notice (#2703). Every signer counts as recognised here,
/// which is the worst case, and keeps the samples' expired certificates from deciding the result.
/// </summary>
public sealed class SignatureForgeryTests : IDisposable
{
    private const string Samples = "test-pdfs/signature-forgeries";

    private readonly string _dir = Directory.CreateTempSubdirectory("excise-forged-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    /// <summary>
    /// The published samples: https://www.pdf-insecurity.org. scripts/download-signature-forgeries.sh fetches them.
    /// </summary>
    [Fact]
    public void PublishedSamples_AreNeverGreenOnceAltered_AndTheOriginalsAreNotCalledChanged()
    {
        var root = TestRepoLayout.FindDirectory(Samples);
        Assert.SkipWhen(root == null, TestRepoLayout.AbsenceReason("the published signature forgeries", Samples));

        var files = Directory.EnumerateFiles(root!, "*.pdf", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal)
            .DistinctBy(f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))))
            .ToList();
        files.Should().HaveCount(96, "all five archives should be there; fetch them with scripts/download-signature-forgeries.sh");

        var wrong = new List<string>();
        int altered = 0, originals = 0;
        foreach (var file in files)
        {
            var name = Path.GetRelativePath(root!, file).Replace('\\', '/');
            if (IsUnsigned(name))
                continue;

            var report = Check(file);
            var says = $"{name}: {report.Severity}, {report.Title}. {report.Message}";
            var findings = report.Signatures.Select(s => s.Finding).ToList();
            if (IsOriginal(name))
            {
                originals++;
                if (findings.Count == 0 || findings.Any(f => f is not (SignatureFinding.Confirmed or SignatureFinding.CouldNotCheck)))
                    wrong.Add(says);
            }
            else
            {
                altered++;
                if (report.Severity is not (NoticeSeverity.Warning or NoticeSeverity.Error) || findings.Count == 0
                    || findings.All(f => f == SignatureFinding.Confirmed))
                    wrong.Add(says);
            }
        }

        wrong.Should().BeEmpty();
        altered.Should().BeGreaterThan(60);
        originals.Should().BeGreaterThan(8);
    }

    // The researchers' own steps: the plain file, the prepared one, the signed one, the altered one.
    private static bool IsUnsigned(string name) =>
        name.EndsWith("/00_Contract.pdf", StringComparison.Ordinal)
        || name.EndsWith("_original-document.pdf", StringComparison.Ordinal)
        || name.EndsWith("-document-shadowed.pdf", StringComparison.Ordinal)
        || name.EndsWith("/0_base.pdf", StringComparison.Ordinal)
        || name.EndsWith("/1_base-shadow.pdf", StringComparison.Ordinal);

    private static bool IsOriginal(string name) =>
        name.Contains("Original/", StringComparison.Ordinal)
        || name.EndsWith("-document-shadowed-signed.pdf", StringComparison.Ordinal)
        || name.EndsWith("/2_base-shadow_signed.pdf", StringComparison.Ordinal);

    /// <summary>
    /// The 2019 methods on a file made here: take away what the check needs, or move the signed part aside.
    /// Text added later is in <see cref="AdditionsBetweenSignaturesTests"/>.
    /// </summary>
    [Theory]
    [InlineData("signed text changed")]
    [InlineData("range missing")]
    [InlineData("range of zeros")]
    [InlineData("range null")]
    [InlineData("range negative")]
    [InlineData("signature of zeros")]
    [InlineData("signature empty")]
    [InlineData("signature null")]
    [InlineData("signature missing")]
    [InlineData("signed part moved")]
    public void AForgedFile_IsNeverGreen(string method)
    {
        var signed = Sign();
        Check(signed).Severity.Should().Be(NoticeSeverity.Success, "the forgery starts from a good file");

        var forged = Path.Combine(_dir, "forged.pdf");
        File.WriteAllBytes(forged, Encoding.Latin1.GetBytes(Forge(Encoding.Latin1.GetString(File.ReadAllBytes(signed)), method)));

        var report = Check(forged);
        report.Severity.Should().BeOneOf(NoticeSeverity.Warning, NoticeSeverity.Error);
        report.Signatures.Should().ContainSingle().Which.Finding.Should().BeOneOf(SignatureFinding.CouldNotCheck, SignatureFinding.DoesNotMatch);
    }

    private static string Forge(string file, string method)
    {
        var range = file.IndexOf("/ByteRange", StringComparison.Ordinal);
        var rangeEnd = file.IndexOf(']', range) + 1;
        var key = file.IndexOf("/Contents <", StringComparison.Ordinal);
        var value = key + "/Contents ".Length;
        var valueEnd = file.IndexOf('>', value) + 1;

        // The same length as before, so that every object stays where the file says it is.
        string Put(int from, int to, string text) => file[..from] + text.PadRight(to - from) + file[to..];

        return method switch
        {
            "signed text changed" => file.Replace("Price 1000", "Price 9000"),
            "range missing" => Put(range, rangeEnd, ""),
            "range of zeros" => Put(range, rangeEnd, "/ByteRange [0 0 0 0]"),
            "range null" => Put(range, rangeEnd, "/ByteRange null"),
            "range negative" => Put(range, rangeEnd, "/ByteRange [0 -1 -1 -1]"),
            "signature of zeros" => Put(value, valueEnd, "<" + new string('0', valueEnd - value - 2) + ">"),
            "signature empty" => Put(value, valueEnd, "<>"),
            "signature null" => Put(value, valueEnd, "null"),
            "signature missing" => Put(key, valueEnd, ""),
            "signed part moved" => MoveSignedPart(file, value, valueEnd),
            _ => throw new ArgumentOutOfRangeException(nameof(method)),
        };
    }

    // The signature still names the bytes it signed, now further down, and other text stands where they were.
    private static string MoveSignedPart(string file, int value, int valueEnd)
    {
        var tail = file[valueEnd..];
        const string Placeholder = "@@@@@@@@@@";
        var wedge = $"/ByteRange [0 {value} {Placeholder} {tail.Length}] >>\nendobj\n4 0 obj\n<< /Length 4 >>\nstream\nq Q \nendstream\nendobj\n";
        return file[..valueEnd] + wedge.Replace(Placeholder, $"{valueEnd + wedge.Length:D10}", StringComparison.Ordinal) + tail;
    }

    private string Sign()
    {
        var plain = Path.Combine(_dir, "plain.pdf");
        var signed = Path.Combine(_dir, "signed.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(plain, "Price 1000");
        using var ann = TestSigningCertificates.CreateSelfSigned("Ann Lee");
        new SignatureApplicationService().SignFile(plain, signed, ann);
        return signed;
    }

    private static SignatureReport Check(string path) =>
        new(new SignatureVerificationService(trustEvaluator: new RecognisesEveryone()).VerifySignatures(path));

    private sealed class RecognisesEveryone : SignatureTrustEvaluator
    {
        public override SignatureTrustResult Evaluate(byte[] signerCertificate, IReadOnlyList<byte[]> candidateChainCertificates) =>
            new() { Status = SignatureTrustStatus.Trusted, IsIssuerRecognised = true };
    }
}
