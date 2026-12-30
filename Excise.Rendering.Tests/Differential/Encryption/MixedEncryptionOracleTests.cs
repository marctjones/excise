using System.Text;
using AwesomeAssertions;
using AwesomeAssertions.Execution;
using Excise.Attachments;
using Excise.Core.Document;
using Excise.TestSupport;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;

namespace Excise.Rendering.Tests.Differential.Encryption;

/// <summary>
/// #2706: a PDF may encrypt its strings, streams and attachments in different ways, or leave some of them
/// as they are (StrF, StmF and EFF, 7.6.6). qpdf is the judge that the files are right.
/// </summary>
[Trait("Kind", "Oracle")]
public sealed class MixedEncryptionOracleTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("excise-mixed-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    public static TheoryData<string> Names => new(AlteredEncryptedFixtures.MixedNames);

    [Theory]
    [MemberData(nameof(Names))]
    public void TheFile_IsReadByQpdf(string name)
    {
        OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed [requires: tool:qpdf]");
        var path = Path.Combine(_folder, "mixed.pdf");
        File.WriteAllBytes(path, AlteredEncryptedFixtures.MixedMethods(name));
        var plain = Path.Combine(_folder, "plain.pdf");

        QpdfReferenceTool.Decrypt(path, plain, AlteredEncryptedFixtures.Password, uncompressStreams: true).Should().BeTrue();

        ShouldHoldEverything(PdfDocument.Open(plain));
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void Excise_ReadsAndKeepsEveryPart(string name)
    {
        using var document = PdfDocument.Open(AlteredEncryptedFixtures.MixedMethods(name),
            new PdfOpenOptions { UserPassword = AlteredEncryptedFixtures.Password });

        ShouldHoldEverything(document);
        ShouldHoldEverything(PdfDocument.Open(document.SaveToBytes()));
    }

    private static void ShouldHoldEverything(PdfDocument document)
    {
        using var scope = new AssertionScope();
        using (document)
        {
            document.Title.Should().Be(AlteredEncryptedFixtures.TitleText);
            document.GetPage(1).Text.Should().Contain(AlteredEncryptedFixtures.PageText);
            document.GetPage(1).GetAnnotations().Should().ContainSingle()
                .Which.Contents.Should().Be(AlteredEncryptedFixtures.TitleText);
            var attached = document.GetEmbeddedFiles().Should().ContainSingle().Which;
            Encoding.Latin1.GetString(attached.Bytes ?? []).Should().Be(AlteredEncryptedFixtures.AttachedText);
        }
    }
}
