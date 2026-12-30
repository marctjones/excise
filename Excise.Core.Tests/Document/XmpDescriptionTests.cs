using System.Text;
using System.Xml.Linq;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Xunit;

namespace Excise.Core.Tests.Document;

/// <summary>
/// #2501: editing the description keeps an XMP packet in step with the Info dictionary,
/// in both of the forms XMP writes a property in, and leaves a file with no packet without one.
/// </summary>
public class XmpDescriptionTests
{
    private static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace Pdf = "http://ns.adobe.com/pdf/1.3/";
    private static readonly XNamespace Xmp = "http://ns.adobe.com/xap/1.0/";
    private static readonly DateTimeOffset When = new(2026, 12, 21, 7, 30, 0, TimeSpan.FromHours(-5));

    // Element form for dc:title and dc:creator, attribute form for pdf:Keywords and the dates,
    // as Acrobat and Word write them; no dc:description.
    internal const string Packet = """
        <?xpacket begin="﻿" id="W5M0MpCehiHzreSzNTczkc9d"?>
        <x:xmpmeta xmlns:x="adobe:ns:meta/">
          <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
            <rdf:Description rdf:about=""
                xmlns:dc="http://purl.org/dc/elements/1.1/"
                xmlns:pdf="http://ns.adobe.com/pdf/1.3/"
                xmlns:xmp="http://ns.adobe.com/xap/1.0/"
                pdf:Keywords="old keywords"
                xmp:ModifyDate="2020-01-01T00:00:00Z"
                xmp:MetadataDate="2020-01-01T00:00:00Z">
              <dc:title><rdf:Alt><rdf:li xml:lang="x-default">Old title</rdf:li><rdf:li xml:lang="fr">Ancien</rdf:li></rdf:Alt></dc:title>
              <dc:creator><rdf:Seq><rdf:li>Old author</rdf:li></rdf:Seq></dc:creator>
            </rdf:Description>
          </rdf:RDF>
        </x:xmpmeta>
        <?xpacket end="w"?>
        """;

    [Fact]
    public void Update_SetsEachPropertyInTheFormItWasWrittenIn_AndAddsTheMissingOne()
    {
        var updated = XmpDescription.Update(Encoding.UTF8.GetBytes(Packet), "New title", "New author", "New subject", "new keywords", When)!;

        var description = Description(updated);
        Alt(description, Dc + "title").Should().Equal("New title");
        description.Element(Dc + "creator")!.Descendants(Rdf + "li").Select(li => li.Value).Should().Equal("New author");
        Alt(description, Dc + "description").Should().Equal("New subject");
        description.Attribute(Pdf + "Keywords")!.Value.Should().Be("new keywords");
        description.Attribute(Xmp + "ModifyDate")!.Value.Should().Be("2026-12-21T07:30:00-05:00");
        description.Attribute(Xmp + "MetadataDate")!.Value.Should().Be("2026-12-21T07:30:00-05:00");

        var text = Encoding.UTF8.GetString(updated);
        text.Should().StartWith("<?xpacket begin=").And.Contain("<?xpacket end=\"w\"?>");
        text.Should().Contain("<dc:description>", "the added property uses the declared dc prefix");
    }

    [Fact]
    public void Update_EmptyValues_RemoveTheProperties()
    {
        var updated = XmpDescription.Update(Encoding.UTF8.GetBytes(Packet), "", "", "", "", When)!;

        var description = Description(updated);
        description.Element(Dc + "title").Should().BeNull();
        description.Element(Dc + "creator").Should().BeNull();
        description.Element(Dc + "description").Should().BeNull();
        description.Attribute(Pdf + "Keywords").Should().BeNull();
    }

    [Fact]
    public void Update_ADescriptionWithoutThePrefixes_DeclaresThem()
    {
        const string bare = """<x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#"><rdf:Description rdf:about=""/></rdf:RDF></x:xmpmeta>""";

        var text = Encoding.UTF8.GetString(XmpDescription.Update(Encoding.UTF8.GetBytes(bare), "T", "A", "S", "K", When)!);

        text.Should().Contain("<dc:title>").And.Contain("<pdf:Keywords>K</pdf:Keywords>").And.Contain("<xmp:ModifyDate>");
        text.Should().NotContain("p1:", "no generated prefixes");
    }

    [Theory]
    [InlineData("not xml at all")]
    [InlineData("<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"/>")]
    [InlineData("<!DOCTYPE x [<!ENTITY e SYSTEM \"file:///etc/passwd\">]><x>&e;</x>")]
    public void Update_APacketItCannotRead_IsLeftAlone(string packet)
    {
        XmpDescription.Update(Encoding.UTF8.GetBytes(packet), "T", "A", "S", "K", When).Should().BeNull();
    }

    [Fact]
    public void SyncXmpDescription_WithNoPacket_AddsNone_ButStampsModDate()
    {
        using var document = PdfDocument.CreateNew();
        document.Pages.AddBlank(300, 400);
        document.SetTitle("T");

        document.SyncXmpDescription(When).Should().BeFalse();

        document.Catalog.ContainsKey("Metadata").Should().BeFalse("a file with no XMP gets none");
        document.Info!.GetDirectStringOrNull("ModDate").Should().Be("D:20261221073000-05'00'");
    }

    [Fact]
    public void SyncXmpDescription_WritesTheInfoValuesIntoThePacket_AndSaveKeepsThem()
    {
        using var document = PdfDocument.CreateNew();
        document.Pages.AddBlank(300, 400);
        var metadata = new PdfDictionary();
        metadata.SetName("Type", "Metadata");
        metadata.SetName("Subtype", "XML");
        document.Catalog["Metadata"] = document.AddIndirectObject(new PdfStream(metadata, Encoding.UTF8.GetBytes(Packet)));
        document.SetTitle("Settlement agreement");
        document.SetAuthor("J. Smith");

        document.SyncXmpDescription(When).Should().BeTrue();

        using var reopened = PdfDocument.Open(document.SaveToBytes());
        var description = Description(reopened.GetXmpMetadata()!);
        Alt(description, Dc + "title").Should().Equal("Settlement agreement");
        description.Element(Dc + "creator")!.Value.Should().Be("J. Smith");
        description.Attribute(Pdf + "Keywords").Should().BeNull("Info has no /Keywords, so the packet has none either");
    }

    private static XElement Description(byte[] packet) =>
        XDocument.Parse(Encoding.UTF8.GetString(packet)).Descendants(Rdf + "Description").Single();

    private static IEnumerable<string> Alt(XElement description, XName name) =>
        description.Element(name)!.Descendants(Rdf + "li").Select(li => li.Value);
}
