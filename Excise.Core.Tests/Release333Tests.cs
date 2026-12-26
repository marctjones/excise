using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.HiddenContent;
using Excise.Core.Operations;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests;

/// <summary>Release 3.33: hidden content, assembly, PDF/A edits, invoices and the kept-attachment report.</summary>
public class Release333Tests
{
    [Fact]
    public void TrailingObject_IsIgnoredOnOpenAndSave()
    {
        var bytes = AmbiguousFileFixtures.All.Single(f => f.Name == "object-after-the-end").Build();
        using var document = PdfDocument.Open(bytes);
        document.GetPage(1).Text.Should().Contain("Alpha").And.NotContain("Bravo");
        var saved = document.SaveToBytes();
        Encoding.Latin1.GetString(saved).Should().NotContain("Bravo");
        using var reopened = PdfDocument.Open(saved);
        reopened.GetPage(1).Text.Should().Contain("Alpha").And.NotContain("Bravo");
    }

    [Fact]
    public void Type3TextWithEmptyFontBox_IsNotReportedAsCutOff()
    {
        var report = HiddenContentScanner.Scan(PdfDocument.Open(Type3Pdf(clipped: false)));
        report.Findings.Should().NotContain(f => f.Kind == HiddenContentKind.ClippedText);
        report.UncheckedDrawing.Should().Equal(1);
    }

    [Fact]
    public void Type3TextOutsideItsClip_IsStillFound()
    {
        var report = HiddenContentScanner.Scan(PdfDocument.Open(Type3Pdf(clipped: true)));
        report.Findings.Should().Contain(f => f.Kind == HiddenContentKind.ClippedText);
    }

    [Fact]
    public void Combine_KeepsDocumentAttachments_AndExtractLeavesThemOut()
    {
        using var invoice = InvoiceDocument("Seller Ltd", "INV-9", "529.87", "Seller Ltd INV-9 529.87");
        using var other = PlainDocument("Delivery");
        using var merged = PdfDocumentMerger.Merge([(invoice, [0]), (other, [0])]);
        merged.GetEmbeddedFiles().Should().Contain(f => f.FileName == "factur-x.xml" && f.PageNumber == null);

        using var extracted = PdfDocumentSplitter.ExtractPages(invoice, [0]);
        extracted.GetEmbeddedFiles().Should().NotContain(f => f.PageNumber == null);
        Encoding.UTF8.GetString(extracted.GetXmpMetadata() ?? []).Should().NotContain("factur-x");
    }

    [Fact]
    public void Combine_DropsPdfAWhenASourceIsNotPdfA_AndLowersAWithoutTags()
    {
        using var pdfA = PdfADocument(conformance: "A");
        using var plain = PlainDocument("Note");
        using var mixed = PdfDocumentMerger.Merge([(pdfA, [0]), (plain, [0])]);
        Encoding.UTF8.GetString(mixed.GetXmpMetadata() ?? []).Should().NotContain("pdfaid:part");

        using var tagged = PdfADocument(conformance: "A");
        using var subset = PdfDocumentSplitter.ExtractPages(tagged, [0]);
        var xmp = Encoding.UTF8.GetString(subset.GetXmpMetadata() ?? []);
        xmp.Should().Contain("pdfaid:part");
        xmp.Should().Contain(">U<", "level U asks for all that A does except the tags").And.NotContain(">A<");
    }

    [Fact]
    public void PdfATextBox_EmbedsAFont_WhenOneIsInstalled()
    {
        using var doc = PdfADocument("B");
        doc.AddFreeTextAnnotation(1, new PdfRectangle(72, 700, 240, 740), "Hello");
        var saved = Encoding.Latin1.GetString(doc.SaveToBytes());
        if (PdfAEdit.EmbeddedTextFont(12, "Hello") != null)
        {
            saved.Should().Contain("FontFile2");
            doc.TargetsPdfA.Should().BeTrue();
        }
        else
            doc.TargetsPdfA.Should().BeFalse();
    }

    [Fact]
    public void InvoiceData_IsRead_AndAChangedTotalIsPointedOut()
    {
        using var match = InvoiceDocument("Seller Ltd", "INV-9", "529.87",
            "Seller Ltd Buyer GmbH INV-9 15.03.2026 529,87 DE89370400440532013000");
        var report = FacturXInvoice.TryRead(match);
        report.Should().NotBeNull();
        report!.Fields.Should().Contain(f => f.Label == "Invoice number" && f.Value == "INV-9");
        report.Checks.Should().Contain(c => c.Label == "Amount due" && c.Result == "found on the page");
        report.Notice.Should().Contain("does not say the invoice is genuine or valid");
        report.Notice.Should().NotContain("valid invoice");

        using var changed = InvoiceDocument("Seller Ltd", "INV-9", "100.00",
            "Seller Ltd Buyer GmbH INV-9 15.03.2026 529,87 DE89370400440532013000");
        FacturXInvoice.TryRead(changed)!.Checks.Should()
            .Contain(c => c.Label == "Amount due" && c.Result == "the page shows another amount");
    }

    [Fact]
    public void InvoiceXml_WithADoctype_IsNotRead()
    {
        using var doc = PlainDocument("Invoice");
        doc.AddEmbeddedFile("factur-x.xml", Encoding.UTF8.GetBytes(
            "<!DOCTYPE foo [<!ENTITY x SYSTEM 'file:///etc/passwd'>]><CrossIndustryInvoice>&x;</CrossIndustryInvoice>"));
        FacturXInvoice.TryRead(doc)!.Notice.Should().Contain("could not be read");
    }

    [Fact]
    public void KeptAttachmentReport_AfterASecondPass_StillSaysTheTermWasRemoved()
    {
        using var doc = PlainDocument("Public");
        doc.AddEmbeddedFile("factur-x.xml", Encoding.UTF8.GetBytes("<Name>SecretName</Name>"));
        var first = doc.RedactText("SecretName", new RedactionOptions { KeepAttachments = true });
        first.Attachments.Should().Contain(a => a.Disposition == AttachmentDisposition.KeptTermRemoved);

        var safety = RedactedCopySafetyPolicy.Evaluate(
            doc, RedactedCopySafetyRequest.ForTerms(["SecretName"], new RedactionOptions { KeepAttachments = true }));
        safety.Attachments.Should().Contain(a => a.Name == "factur-x.xml" && a.Disposition == AttachmentDisposition.KeptTermRemoved);
        safety.Attachments.Should().NotContain(a => a.Disposition == AttachmentDisposition.KeptTermNotFound);
    }

    private static PdfDocument PlainDocument(string text)
    {
        var doc = PdfDocument.CreateNew();
        var page = doc.Pages.AddBlank();
        using (var g = page.GetGraphics())
        {
            g.DrawString(text, PdfFont.Helvetica(12), PdfBrush.Black, 72, 720);
            g.Flush();
        }
        return doc;
    }

    private static PdfDocument InvoiceDocument(string seller, string number, string total, string pageText)
    {
        var doc = PlainDocument(pageText);
        var xml = $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <rsm:CrossIndustryInvoice xmlns:rsm="urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100"
              xmlns:ram="urn:un:unece:uncefact:data:standard:ReusableAggregateBusinessInformationEntity:100">
              <rsm:ExchangedDocument>
                <ram:ID>{number}</ram:ID>
                <ram:IssueDateTime><ram:DateTimeString format="102">20260315</ram:DateTimeString></ram:IssueDateTime>
              </rsm:ExchangedDocument>
              <ram:SellerTradeParty><ram:Name>{seller}</ram:Name></ram:SellerTradeParty>
              <ram:BuyerTradeParty><ram:Name>Buyer GmbH</ram:Name></ram:BuyerTradeParty>
              <ram:DuePayableAmount>{total}</ram:DuePayableAmount>
              <ram:IBANID>DE89370400440532013000</ram:IBANID>
              <ram:IncludedSupplyChainTradeLineItem>
                <ram:Name>Widget</ram:Name>
                <ram:BilledQuantity>1</ram:BilledQuantity>
                <ram:LineTotalAmount>{total}</ram:LineTotalAmount>
              </ram:IncludedSupplyChainTradeLineItem>
            </rsm:CrossIndustryInvoice>
            """;
        doc.AddEmbeddedFile("factur-x.xml", Encoding.UTF8.GetBytes(xml), "text/xml");
        var xmp = """
            <?xpacket begin="" id="W5M0MpCehiHzreSzNTczkc9d"?>
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
            <rdf:Description rdf:about="" xmlns:fx="urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#">
            <fx:DocumentFileName>factur-x.xml</fx:DocumentFileName>
            </rdf:Description></rdf:RDF></x:xmpmeta><?xpacket end="w"?>
            """;
        SetXmp(doc, xmp);
        return doc;
    }

    private static PdfDocument PdfADocument(string conformance)
    {
        var doc = PlainDocument("Archive");
        SetXmp(doc, $"""
            <?xpacket begin="" id="W5M0MpCehiHzreSzNTczkc9d"?>
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
            <rdf:Description rdf:about="" xmlns:pdfaid="http://www.aiim.org/pdfa/ns/id/">
            <pdfaid:part>3</pdfaid:part><pdfaid:conformance>{conformance}</pdfaid:conformance>
            </rdf:Description></rdf:RDF></x:xmpmeta><?xpacket end="w"?>
            """);
        return doc;
    }

    private static void SetXmp(PdfDocument document, string xmp)
    {
        var stream = new PdfStream(Encoding.UTF8.GetBytes(xmp));
        stream.SetName("Type", "Metadata");
        stream.SetName("Subtype", "XML");
        document.Catalog["Metadata"] = document.AddIndirectObject(stream);
    }

    private static byte[] Type3Pdf(bool clipped)
    {
        var pdf = new RawPdf();
        pdf.Set(6, "<< /Type /Font /Subtype /Type3 /FontBBox [0 0 0 0] /FontMatrix [0.0042 0 0 0.0042 0 0] " +
                   "/CharProcs << /A 7 0 R >> /Encoding << /Type /Encoding /Differences [65 /A] >> " +
                   "/FirstChar 65 /LastChar 65 /Widths [500] /Resources << >> >>");
        pdf.SetStream(7, "", "500 0 0 0 500 700 d1 0 0 500 700 re f");
        var content = clipped
            ? "q 0 0 10 10 re W n BT /F1 24 Tf 100 700 Td (A) Tj ET Q"
            : "BT /F1 24 Tf 100 700 Td (A) Tj ET";
        pdf.SetStream(5, "", content);
        return pdf.Build();
    }
}
