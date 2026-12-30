using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using AwesomeAssertions;
using Excise.Core.Signatures;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Signatures;

/// <summary>A signed <c>.p7m</c> file: taking the document out of it, and checking the signatures around it.</summary>
public sealed class SignedEnvelopeTests : IDisposable
{
    private static readonly byte[] Document = Encoding.Latin1.GetBytes("%PDF-1.7\nnot parsed here \0\u00FF");
    private static readonly Lazy<X509Certificate2> AnnLazy = new(() => SigningCertificateFactory.CreateSelfSigned("Ann Lee"));
    private static readonly Lazy<X509Certificate2> BobLazy = new(() => SigningCertificateFactory.CreateSelfSigned("Bob Day"));

    private readonly string _dir = Directory.CreateTempSubdirectory("excise-envelope-").FullName;

    private static X509Certificate2 Ann => AnnLazy.Value;

    private static X509Certificate2 Bob => BobLazy.Value;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static byte[] Base64(byte[] bytes, string? label = null)
    {
        var text = Convert.ToBase64String(bytes, Base64FormattingOptions.InsertLineBreaks);
        return Encoding.ASCII.GetBytes(label == null ? text : $"-----BEGIN {label}-----\r\n{text}\r\n-----END {label}-----\r\n");
    }

    private IReadOnlyList<SignatureVerificationResult> Check(byte[] envelope, byte[]? content = null)
    {
        var path = Path.Combine(_dir, "contract.pdf.p7m");
        File.WriteAllBytes(path, envelope);
        return new SignatureVerificationService(null, new SignatureTrustEvaluator([Ann]))
            .VerifyEnvelope(path, content ?? Document, CancellationToken.None);
    }

    [Theory]
    [InlineData("der")]
    [InlineData("base64")]
    [InlineData("pem")]
    [InlineData("trailing newline")]
    public void TheDocumentInside_ComesOutByteForByte(string form)
    {
        var der = SignedEnvelopeBuilder.Sign(Document, Ann);
        var file = form switch
        {
            "base64" => Base64(der),
            "pem" => Base64(der, "PKCS7"),
            "trailing newline" => [.. der, (byte)'\n'],
            _ => der,
        };

        SignedEnvelope.ReadContent(file).Should().Equal(Document);
        Check(file).Should().ContainSingle().Which.State.Should().Be(SignatureVerificationState.ValidTrusted);
    }

    /// <summary>
    /// openssl cms -sign -binary -nodetach -cades -md sha256 -indef -outform DER: BER with indefinite lengths,
    /// the content in pieces, and an ECDSA signature.
    /// </summary>
    private const string MadeByOpenSsl = """
        MIAGCSqGSIb3DQEHAqCAMIACAQExDTALBglghkgBZQMEAgEwgAYJKoZIhvcNAQcBoIAkgAQaJVBERi0xLjcKc2lnbmVkIGJ5IG9wZW5zc2wAAA
        AAAACgggGMMIIBiDCCAS+gAwIBAgIUFswD7D1qgGWJ1NrpP4isCAUAIgcwCgYIKoZIzj0EAwIwGTEXMBUGA1UEAwwOT3BlbnNzbCBTaWduZXIw
        IBcNMjYxMjI4MTkyNjU5WhgPMjEyNjEyMDQxOTI2NTlaMBkxFzAVBgNVBAMMDk9wZW5zc2wgU2lnbmVyMFkwEwYHKoZIzj0CAQYIKoZIzj0DAQ
        cDQgAEBXfSFug/vOQVuPz29Cs+7V7853g/ilDKulhurE/TXrOOU5f2saB8RPyrRRxxGg5F4t1IKVCAwe5Xv0h6UzPdGKNTMFEwHQYDVR0OBBYE
        FHO0fs/CC2O1IucOUS+k0+KaUhoUMB8GA1UdIwQYMBaAFHO0fs/CC2O1IucOUS+k0+KaUhoUMA8GA1UdEwEB/wQFMAMBAf8wCgYIKoZIzj0EAw
        IDRwAwRAIgcoboG/Vn/qBaMen8Lnw2ef1VV2oU9UHaBNfdnC2kpTgCIBHR6pW9lDAilX8LF5UDrYkkBh9P1U5xkhdZv2JL/uHRMYIB9TCCAfEC
        AQEwMTAZMRcwFQYDVQQDDA5PcGVuc3NsIFNpZ25lcgIUFswD7D1qgGWJ1NrpP4isCAUAIgcwCwYJYIZIAWUDBAIBoIIBVDAYBgkqhkiG9w0BCQ
        MxCwYJKoZIhvcNAQcBMBwGCSqGSIb3DQEJBTEPFw0yNjEyMjgxOTI2NTlaMC8GCSqGSIb3DQEJBDEiBCAAN3F0C7WuyZsI5jbO616Y69lHZ1tT
        EG/gz038DC8G/zBuBgsqhkiG9w0BCRACLzFfMF0wWzBZBCBDf8rVGsz5kq/Q7PUywkuszAUrQXFr8R/YgtnWmNePWDA1MB2kGzAZMRcwFQYDVQ
        QDDA5PcGVuc3NsIFNpZ25lcgIUFswD7D1qgGWJ1NrpP4isCAUAIgcweQYJKoZIhvcNAQkPMWwwajALBglghkgBZQMEASowCwYJYIZIAWUDBAEW
        MAsGCWCGSAFlAwQBAjAKBggqhkiG9w0DBzAOBggqhkiG9w0DAgICAIAwDQYIKoZIhvcNAwICAUAwBwYFKw4DAgcwDQYIKoZIhvcNAwICASgwCg
        YIKoZIzj0EAwIESDBGAiEA0XRy5wkXMOxvjZuzgXdiTUWrmByoKlkLmPA0m9GVlXkCIQDyD82wWomgWBmaFkOgLCuTPhRnype1NYMfQXXF6e7N
        nAAAAAAAAA==
        """;

    [Fact]
    public void AFileFromAnotherProgram_OpensAndIsValid()
    {
        var file = Convert.FromBase64String(MadeByOpenSsl);
        var content = "%PDF-1.7\nsigned by openssl"u8.ToArray();
        SignedEnvelope.ReadContent(file).Should().Equal(content);
        Check(file, content).Should().ContainSingle(r => r.IsValid && r.SignerName == "Openssl Signer" && r.ClaimedTime != null);
    }

    [Theory]
    [InlineData("contract.pdf.p7m", "contract.pdf")]
    [InlineData("contract.pdf.P7M.p7m", "contract.pdf")]
    [InlineData("contract.p7m", "contract")]
    public void TheNameInside_LosesEveryEnvelope(string name, string expected) =>
        SignedEnvelope.InnerPath(name).Should().Be(expected);

    [Fact]
    public void EveryoneWhoSignedTheSameEnvelope_IsReported()
    {
        var results = Check(SignedEnvelopeBuilder.Sign(Document, Ann, Bob));

        results.Select(r => r.SignerName).Should().BeEquivalentTo("Ann Lee", "Bob Day");
        results.Should().OnlyContain(r => r.IsValid && r.IsAroundFile && r.CoversWholeDocument && r.ClaimedTime != null);
        results.Single(r => r.SignerName == "Ann Lee").State.Should().Be(SignatureVerificationState.ValidTrusted);
        results.Single(r => r.SignerName == "Bob Day").State.Should().Be(SignatureVerificationState.ValidUntrusted);
    }

    [Fact]
    public void AnEnvelopeInAnEnvelope_IsReportedFromTheInsideOut()
    {
        var file = SignedEnvelopeBuilder.Sign(Base64(SignedEnvelopeBuilder.Sign(Document, Ann)), Bob);

        SignedEnvelope.ReadContent(file).Should().Equal(Document);
        var results = Check(file);
        results.Select(r => r.SignerName).Should().Equal("Ann Lee", "Bob Day");
        results.Should().OnlyContain(r => r.IsValid);
        results[0].SignedLength.Should().BeLessThan(results[1].SignedLength);
    }

    [Fact]
    public void ACountersignature_IsCheckedAgainstTheSignatureItIsOn()
    {
        var signed = SignedEnvelopeBuilder.Sign(Document, Ann);
        var results = Check(SignedEnvelopeBuilder.Countersign(signed, Bob));
        results.Select(r => r.SignerName).Should().Equal("Ann Lee", "Bob Day");
        results.Should().OnlyContain(r => r.IsValid);
    }

    [Fact]
    public void AChangedDocument_DoesNotMatch()
    {
        var file = SignedEnvelopeBuilder.Sign(Document, Ann, Bob);
        var at = file.AsSpan().IndexOf("not parsed"u8);
        file[at] = (byte)'N';

        var results = Check(file, SignedEnvelope.ReadContent(file));

        results.Should().HaveCount(2).And.OnlyContain(r => r.State == SignatureVerificationState.Invalid && r.SignerName != null);
    }

    [Fact]
    public void AnotherFileThanTheOneOpened_IsNotVouchedFor() =>
        ((Action)(() => Check(SignedEnvelopeBuilder.Sign("another"u8.ToArray(), Ann))))
            .Should().Throw<SignedEnvelopeException>().WithMessage("*no longer the one*");

    [Fact]
    public void ADocumentWithoutAPdfInside_StillComesOut()
    {
        // The first letter of each is one that also starts an envelope, in binary and in base64.
        SignedEnvelope.ReadContent(SignedEnvelopeBuilder.Sign("0 items"u8.ToArray(), Ann)).Should().Equal("0 items"u8.ToArray());
        SignedEnvelope.ReadContent(SignedEnvelopeBuilder.Sign("MINUTES"u8.ToArray(), Ann)).Should().Equal("MINUTES"u8.ToArray());
    }

    public static TheoryData<string, string> Refused => new()
    {
        { "encrypted", "*encrypted message*" },
        { "encrypted inside", "*encrypted message*" },
        { "detached", "*only a signature*" },
        { "empty", "*damaged*" },
        { "text", "*damaged*" },
        { "cut off", "*damaged*" },
        { "pdf", "*damaged*" },
        { "nested too often", "*more than 10*" },
        { "nested sequences", "*damaged*" },
        { "nested indefinite sequences", "*damaged*" },
        { "length past the end", "*damaged*" },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void AFileWithNoDocumentToShow_IsRefusedInPlainWords(string what, string message)
    {
        byte[] Nested()
        {
            var file = Document;
            for (var i = 0; i <= SignedEnvelope.MostLayers; i++)
                file = SignedEnvelopeBuilder.Sign(file, Ann);
            return file;
        }
        var file = what switch
        {
            "encrypted" => SignedEnvelopeBuilder.Encrypt(Document, Ann),
            "encrypted inside" => SignedEnvelopeBuilder.Sign(SignedEnvelopeBuilder.Encrypt(Document, Ann), Bob),
            "detached" => SignedEnvelopeBuilder.Sign(Document, isDetached: true, Ann),
            "empty" => [],
            "text" => "not a signed file"u8.ToArray(),
            "cut off" => SignedEnvelopeBuilder.Sign(Document, Ann)[..400],
            "pdf" => Document,
            "nested too often" => Nested(),
            // Enough to overflow the stack of a reader that goes in without counting.
            "nested sequences" => [.. Enumerable.Repeat((byte)0x30, 2_000_000)],
            "nested indefinite sequences" => [.. Enumerable.Range(0, 2_000_000).Select(i => i % 2 == 0 ? (byte)0x30 : (byte)0x80)],
            _ => [0x30, 0x84, 0x7F, 0xFF, 0xFF, 0xFF, 0x06],
        };
        ((Action)(() => SignedEnvelope.ReadContent(file))).Should().Throw<SignedEnvelopeException>().WithMessage(message);
    }

    [Fact]
    public void AVeryLargeFile_IsNotRead()
    {
        var path = Path.Combine(_dir, "large.p7m");
        using (var file = File.Create(path))
            file.SetLength(SignedEnvelope.LargestFile + 1); // takes no room on disk
        ((Action)(() => SignedEnvelope.ReadContent(path))).Should().Throw<SignedEnvelopeException>().WithMessage("*256 MB*");
    }

    [Fact]
    public void MoreSignersThanAnyHonestFileHas_StopTheCheck()
    {
        var file = SignedEnvelopeBuilder.Sign(Document, [.. Enumerable.Repeat(Ann, 51)]);
        ((Action)(() => Check(file))).Should().Throw<SignedEnvelopeException>().WithMessage("*more than 50*");
    }
}
