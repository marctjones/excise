using Excise.Attachments;
using Excise.Content.Text;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Redaction.AttachedFiles;
using System.Text;
using AwesomeAssertions;
using Xunit;
using static Excise.Attachments.PdfAttachmentGraph;

namespace Excise.Redaction.Tests;

/// <summary>#2864: what a redaction decides for one kept attachment, by the kind of file, before anything is written.</summary>
public class KeptAttachmentRedactorTests
{
    private const string Term = "Secretman";

    [Theory]
    [InlineData("a.txt", "Paid by Secretman today", AttachmentDisposition.KeptTermRemoved, true)]
    [InlineData("a.json", "{\"n\":\"Secret\\u006dan\"}", AttachmentDisposition.KeptTermRemoved, true)]
    [InlineData("a.txt", "Nothing here", AttachmentDisposition.KeptTermNotFound, false)]
    [InlineData("a.docx", "PK Secretman", AttachmentDisposition.KeptNotChecked, false)]
    public void EachKindOfFile_GetsItsOwnAnswer(
        string name, string content, AttachmentDisposition expected, bool rewritten)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        var file = FileOf(name, bytes);

        var kept = Redactor([Term]).Redact(file);

        kept.Result.Disposition.Should().Be(expected);
        kept.Unlist.Should().BeFalse();
        (kept.NewContent != null).Should().Be(rewritten);
        if (kept.NewContent != null)
        {
            Encoding.UTF8.GetString(kept.NewContent).Should().NotContain("Secret");
            kept.Result.SizeBytes.Should().Be(kept.NewContent.Length, "the report gives the size that is saved");
        }
        file.Payload!.DecodedData.Should().Equal(bytes, "deciding changes nothing in the document");
    }

    [Fact]
    public void Utf16WithoutItsMarker_IsWrittenBackInTheSameEncoding()
    {
        var kept = Redactor([Term]).Redact(FileOf("a.txt", Encoding.Unicode.GetBytes("Paid by Secretman today")));

        kept.Result.Disposition.Should().Be(AttachmentDisposition.KeptTermRemoved);
        Encoding.Unicode.GetString(kept.NewContent!).Should().StartWith("Paid by ").And.EndWith(" today").And.NotContain(Term);
    }

    [Fact]
    public void AFileListedUnderTheTerm_GoesWithoutBeingRead()
    {
        var file = new Found("bad.pdf", "document", new PdfDictionary(), new PdfStream("%PDF-1.4 junk"u8.ToArray())) { NameTreeKey = "Secretman.pdf" };

        var kept = Redactor([Term]).Redact(file);

        kept.Unlist.Should().BeTrue();
        kept.Result.Disposition.Should().Be(AttachmentDisposition.Removed);
    }

    [Fact]
    public void ANestedPdf_ThatIsDamagedOrTooDeep_IsRefused()
    {
        var damaged = () => Redactor([Term]).Redact(FileOf("bad.pdf", "%PDF-1.4 junk"u8.ToArray()));
        var deep = () => Redactor([Term], KeptAttachmentRedactor.MaxNestedPdfDepth).Redact(FileOf("in.pdf", "%PDF-1.4"u8.ToArray()));

        damaged.Should().Throw<AttachmentRedactionRefusedException>().WithMessage("*could not open*");
        deep.Should().Throw<AttachmentRedactionRefusedException>().WithMessage("*levels deep*");
    }

    [Fact]
    public void WithoutATermLongEnough_NothingIsSearched_AndTheReasonIsGiven()
    {
        var file = FileOf("a.txt", "ab ab"u8.ToArray());

        Redactor([]).Redact(file).Result.Detail.Should().Contain("no term to look for");
        Redactor(["ab"]).Redact(file).Result.Detail.Should().Contain("shorter than 3");
    }

    private static KeptAttachmentRedactor Redactor(string[] terms, int depth = 0) => new(
        PdfDocument.CreateNew(), terms, MatchRules.Literal.InAnyCase(), depth,
        (_, _) => throw new InvalidOperationException("no nested PDF is opened here"));

    private static Found FileOf(string name, byte[] content) =>
        new(name, "document", null, new PdfStream(content));
}
