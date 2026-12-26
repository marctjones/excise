using System.Net;
using System.Net.Sockets;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Operations;
using Excise.Core.Parsing;
using Excise.Core.Primitives;

namespace Excise.Core.Tests.Security;

/// <summary>
/// #2706: opening an encrypted PDF that somebody changed, with the right password, sends its text
/// nowhere. AES in a PDF has no check against changes, so Excise cannot tell that they were made. The
/// app's half is in <c>UI/UnsafeFeatureTests</c> in Excise.App.Tests.
/// </summary>
public class AlteredEncryptedFileTests
{
    [Fact]
    public void WithoutThePassword_ProtectedAttachmentsAreClosed_AndSavingDoesNotDestroyThem()
    {
        using var document = PdfDocument.Open(AlteredEncryptedFixtures.MixedMethods("attachments-only"));

        document.GetPage(1).Text.Should().Contain(AlteredEncryptedFixtures.PageText);
        document.HasLockedAttachments.Should().BeTrue();
        document.GetEmbeddedFiles().Should().ContainSingle().Which.Bytes.Should().BeNull();
        document.Invoking(d => d.SaveToBytes()).Should().Throw<PdfEncryptionNotSupportedException>()
            .WithMessage("*password*");

        document.RemoveAllAttachments();
        using var saved = PdfDocument.Open(document.SaveToBytes());
        saved.GetPage(1).Text.Should().Contain(AlteredEncryptedFixtures.PageText);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnAttachmentIsDecryptedAsItsOwnFilterSays_AlsoWhenThatIsAnObjectOfItsOwn(bool filterByReference)
    {
        var bytes = AlteredEncryptedFixtures.MixedMethods("attachments-only", filterByReference);

        using var opened = PdfDocument.Open(bytes, new PdfOpenOptions { UserPassword = AlteredEncryptedFixtures.Password });
        System.Text.Encoding.Latin1.GetString(opened.GetEmbeddedFiles().Single().Bytes!)
            .Should().Be(AlteredEncryptedFixtures.AttachedText);

        using var locked = PdfDocument.Open(bytes);
        locked.HasLockedAttachments.Should().BeTrue();
    }

    [Theory]
    [InlineData("extract")]
    [InlineData("split")]
    [InlineData("combine")]
    [InlineData("insert")]
    public void WithoutThePassword_CopyingAPageWithAProtectedAttachment_IsRefused(string how)
    {
        using var locked = PdfDocument.Open(AlteredEncryptedFixtures.ProtectedAttachmentOnThePage());
        using var other = PdfDocument.Open(new RawPdf("Other").Build());
        var copy = () => Copy(how, locked, other);

        copy.Should().Throw<PdfEncryptionNotSupportedException>().WithMessage("*password*");

        other.PageCount.Should().Be(1);
        using var saved = PdfDocument.Open(other.SaveToBytes());
        saved.GetPage(1).Text.Should().Contain("Other", "the document that was to get the page is unharmed");
    }

    [Theory]
    [InlineData("extract")]
    [InlineData("split")]
    [InlineData("combine")]
    [InlineData("insert")]
    public void WithThePassword_CopyingAPageKeepsItsAttachment(string how)
    {
        using var open = PdfDocument.Open(AlteredEncryptedFixtures.ProtectedAttachmentOnThePage(),
            new PdfOpenOptions { UserPassword = AlteredEncryptedFixtures.Password });
        using var other = PdfDocument.Open(new RawPdf("Other").Build());

        using var copy = PdfDocument.Open(Copy(how, open, other));

        copy.GetAllObjects().Select(o => o.Object).OfType<PdfStream>()
            .Where(s => s.GetNameOrNull("Type") == "EmbeddedFile").Should().ContainSingle()
            .Which.DecodedDataOrEmpty.Should().Equal(RawPdf.Latin1(AlteredEncryptedFixtures.AttachedText));
    }

    [Fact]
    public void WithoutThePassword_TheCopyForPrintingHasAnEmptyAttachment()
    {
        using var locked = PdfDocument.Open(AlteredEncryptedFixtures.ProtectedAttachmentOnThePage());

        using var copy = PdfDocument.Open(locked.SaveToBytesWithoutLockedAttachments());

        copy.GetPage(1).Text.Should().Contain(AlteredEncryptedFixtures.PageText);
        copy.GetAllObjects().Select(o => o.Object).OfType<PdfStream>()
            .Single(s => s.GetNameOrNull("Type") == "EmbeddedFile").EncodedData.Should().BeEmpty();
    }

    private static byte[] Copy(string how, PdfDocument source, PdfDocument other)
    {
        switch (how)
        {
            case "insert":
                other.Pages.Insert(1, source.GetPage(1));
                return other.SaveToBytes();
            case "combine":
                using (var merged = PdfDocumentMerger.Merge([(other, [0]), (source, [0])]))
                    return merged.SaveToBytes();
            case "split":
                using (var part = PdfDocumentSplitter.SplitToSinglePages(source).Single())
                    return part.SaveToBytes();
            default:
                using (var extracted = PdfDocumentSplitter.ExtractPages(source, [0]))
                    return extracted.SaveToBytes();
        }
    }

    public static TheoryData<string> Names => new(AlteredEncryptedFixtures.All("").Select(f => f.Name));

    [Theory]
    [MemberData(nameof(Names))]
    public void OpeningReadingAndSaving_SendsNothing(string name)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var web = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
        var bytes = AlteredEncryptedFixtures.All(web).Single(f => f.Name == name).Bytes;

        using var document = PdfDocument.Open(bytes, new PdfOpenOptions { UserPassword = AlteredEncryptedFixtures.Password });
        document.GetPage(1).Text.Should().Contain(AlteredEncryptedFixtures.PageText, "the password opens it");
        _ = document.OpenAction;
        try
        {
            _ = document.GetPage(1).GetLinks();
            _ = document.GetPage(1).GetAnnotations();
            _ = document.GetAcroForm()?.Fields;
            _ = document.SaveToBytes();
        }
        catch (PdfParseException) when (name == "gadget-in-a-half-open-object-stream")
        {
            // A string that never ends is an error in Excise, not an address.
        }

        listener.Pending().Should().BeFalse("nothing in a PDF makes Excise contact an address");
    }

    [Fact]
    public void AStringThatNeverEnds_IsNoAddress()
    {
        var bytes = AlteredEncryptedFixtures.All("").Single(f => f.Name == "gadget-in-a-half-open-object-stream").Bytes;
        using var document = PdfDocument.Open(bytes, new PdfOpenOptions { UserPassword = AlteredEncryptedFixtures.Password });

        document.GetPage(1).GetLinks().Should().BeEmpty();
        document.DescribeUnreadableObjects().Should().NotBeNull("a save has to say that it leaves the link out");
    }
}
