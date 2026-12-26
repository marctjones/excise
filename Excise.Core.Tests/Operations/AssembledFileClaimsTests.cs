using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Operations;
using Excise.Core.Primitives;
using Xunit;

namespace Excise.Core.Tests.Operations;

/// <summary>#2756: a file made of pages of others must not say of itself what only the first of them was.</summary>
public class AssembledFileClaimsTests
{
    private const string Ua = "<rdf:Description rdf:about='' xmlns:pdfuaid='http://www.aiim.org/pdfua/ns/id/'><pdfuaid:part>1</pdfuaid:part></rdf:Description>";

    private const string Invoice = """
        <rdf:Description rdf:about='' xmlns:fx='urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#' fx:DocumentFileName='factur-x.xml' fx:DocumentType='INVOICE'/>
        <rdf:Description rdf:about='' xmlns:pdfaExtension='http://www.aiim.org/pdfa/ns/extension/' xmlns:pdfaSchema='http://www.aiim.org/pdfa/ns/schema#'>
        <pdfaExtension:schemas><rdf:Bag><rdf:li rdf:parseType='Resource'><pdfaSchema:namespaceURI>urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#</pdfaSchema:namespaceURI></rdf:li></rdf:Bag></pdfaExtension:schemas>
        </rdf:Description>
        """;

    [Theory]
    [InlineData("3", "A", "3", "U")]
    [InlineData("2", "B", "2", "B")]
    [InlineData("1", "A", "1", "B")]
    [InlineData("4", "F", "4", null)]
    [InlineData("4", "E", "4", "E")]
    [InlineData("4", null, "4", null)]
    public void Extract_LowersTheLevelThatNeedsTagsOrAttachments(string part, string? level, string? newPart, string? newLevel)
    {
        using var source = Document(PdfA(part, level) + Ua + "<rdf:Description rdf:about='' xmlns:dc='http://purl.org/dc/elements/1.1/'><dc:format>application/pdf</dc:format></rdf:Description>");

        using var extracted = PdfDocumentSplitter.ExtractPages(source, [0]);

        Claim(extracted).Should().Be((newPart, newLevel));
        Packet(extracted).Should().Contain("application/pdf").And.NotContain("pdfuaid");
        Packet(source).Should().Contain("pdfuaid", "the open document is not what changes");
    }

    [Theory]
    [InlineData("3", "A", "3", "B", "3", "B")]
    [InlineData("2", "A", "2", "U", "2", "U")]
    [InlineData("3", "B", "2", "B", null, null)]
    [InlineData("3", "B", null, null, null, null)]
    [InlineData("4", null, "4", "E", null, null)]
    public void Combine_ClaimsOnlyWhatEverySourceClaims(
        string part, string? level, string? otherPart, string? otherLevel, string? newPart, string? newLevel)
    {
        using var first = Document(PdfA(part, level));
        using var second = Document(otherPart == null ? null : PdfA(otherPart, otherLevel));

        using var combined = PdfDocumentMerger.Merge([(first, [0]), (second, [0])]);

        Claim(combined).Should().Be((newPart, newLevel));
    }

    [Fact]
    public void Combine_DropsTheClaim_WhenColorsLoseTheProfileThatDefinedThem()
    {
        using var rgb = Document(PdfA("2", "B"), colors: 3);
        using var cmyk = Document(PdfA("2", "B"), colors: 4);
        using var none = Document(PdfA("2", "B"));

        using var mixed = PdfDocumentMerger.Merge([(rgb, [0]), (cmyk, [0])]);
        using var fine = PdfDocumentMerger.Merge([(rgb, [0]), (none, [0])]);
        using var taken = PdfDocumentMerger.Merge([(none, [0]), (rgb, [0])]);

        Claim(mixed).Should().Be((null, null));
        Claim(fine).Should().Be(("2", "B"));
        Claim(taken).Should().Be(("2", "B"), "the one output intent there is comes along");
    }

    [Fact]
    public void AnInvoiceStaysOne_OnlyWhileItsDataIsAttached()
    {
        using var invoice = CombinedFileAttachmentTests.WithFile("factur-x.xml", "<data/>", associated: true);
        SetPacket(invoice, PdfA("3", "B") + Invoice);
        using var other = Document(PdfA("3", "B"));

        using var combined = PdfDocumentMerger.Merge([(invoice, [0]), (other, [0])]);
        using var extracted = PdfDocumentSplitter.ExtractPages(invoice, [0]);

        Packet(combined).Should().Be(Packet(invoice));
        Packet(extracted).Should().NotContain("CrossIndustryDocument").And.NotContain("pdfaExtension");
        Claim(extracted).Should().Be(("3", "B"));
    }

    [Fact]
    public void APacketThatIsNotXml_IsNotCopied_WhenItMakesAClaim()
    {
        using var claims = Document("<rdf:Description><pdfuaid:part>1</pdfuaid:part>");
        using var harmless = Document("<rdf:Description>");

        using var first = PdfDocumentSplitter.ExtractPages(claims, [0]);
        using var second = PdfDocumentSplitter.ExtractPages(harmless, [0]);

        first.GetXmpMetadata().Should().BeNull();
        second.GetXmpMetadata().Should().NotBeNull();
    }

    private static string PdfA(string part, string? level) =>
        $"<rdf:Description rdf:about='' xmlns:pdfaid='http://www.aiim.org/pdfa/ns/id/'><pdfaid:part>{part}</pdfaid:part>"
        + (level == null ? "" : $"<pdfaid:conformance>{level}</pdfaid:conformance>") + "</rdf:Description>";

    private static PdfDocument Document(string? descriptions, int? colors = null)
    {
        var document = PdfDocument.CreateNew();
        document.Pages.AddBlank(200, 200);
        if (descriptions != null)
            SetPacket(document, descriptions);
        if (colors is { } n)
        {
            var profile = new PdfDictionary();
            profile.SetInt("N", n);
            var intent = new PdfDictionary { ["DestOutputProfile"] = document.AddIndirectObject(new PdfStream(profile, [0])) };
            intent.SetName("S", "GTS_PDFA1");
            document.Catalog["OutputIntents"] = new PdfArray { (PdfObject)intent };
        }
        return document;
    }

    private static void SetPacket(PdfDocument document, string descriptions)
    {
        var packet = "<x:xmpmeta xmlns:x='adobe:ns:meta/'><rdf:RDF xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'>"
            + descriptions + "</rdf:RDF></x:xmpmeta>";
        document.Catalog["Metadata"] = document.AddIndirectObject(new PdfStream(new PdfDictionary(), Encoding.UTF8.GetBytes(packet)));
    }

    private static string Packet(PdfDocument document) => Encoding.UTF8.GetString(document.GetXmpMetadata() ?? []);

    private static (string?, string?) Claim(PdfDocument document) =>
        PdfAIdentityXmp.TryRead(document) is { } claim ? (claim.Part, claim.Conformance) : (null, null);
}
