using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Interchange.Invoices;
using Excise.TestSupport;
using Xunit;

namespace Excise.Interchange.Tests.Invoices;

/// <summary>#2762: the attached invoice data, found by what it is and read without following anything in it.</summary>
public class InvoiceReaderTests
{
    private static InvoiceData? Read(string xml) => InvoiceReader.Read(Encoding.UTF8.GetBytes(xml), "x.xml");

    [Fact]
    public void ReadsWhatTheInvoiceSays()
    {
        using var document = PdfDocument.Open(InvoiceFixtures.Pdf(fileName: "whatever.xml"));

        var invoice = InvoiceReader.Find(document)!;

        invoice.FileName.Should().Be("whatever.xml");
        invoice.Profile.Should().Be("EN 16931");
        invoice.Number.Should().Be("RE-2026-0042");
        invoice.Issued!.Value.Should().Be(new DateOnly(2026, 3, 5));
        invoice.Due!.Value.Should().Be(new DateOnly(2026, 4, 4));
        invoice.Seller!.Address.Should().Equal("Hauptstr. 1", "10115 Berlin", "DE");
        invoice.Seller.TaxNumbers.Should().Equal("DE123456789");
        invoice.Seller.Contact.Should().Equal("Erika Muster", "info@example.com");
        invoice.Buyer!.Name.Should().Be("Beispiel AG");
        invoice.Lines.Select(l => (l.Name, l.Quantity, l.Unit, l.UnitPrice!.Value, l.Total!.Value)).Should().Equal(
            ("Werkbank Eiche", "2.0000", "C62", 500.00m, 1000.00m), ("Montage", "3.0000", "HUR", 78.19m, 234.56m));
        invoice.Taxes.Should().ContainSingle().Which.Percent.Should().Be("19.00");
        invoice.GrandTotal.Should().Be(new InvoiceAmount("1469.13", 1469.13m, "EUR"));
        invoice.Accounts.Should().ContainSingle().Which.Account.Should().Be(InvoiceFixtures.Iban);
        invoice.Notes.Should().Equal("Thank you for your order.");
    }

    [Fact]
    public void ReadsZugferd1()
    {
        var invoice = Read("""
            <rsm:CrossIndustryDocument xmlns:rsm="urn:ferd:CrossIndustryDocument:invoice:1p0" xmlns:ram="urn:ram:12" xmlns:udt="urn:udt:15">
              <rsm:SpecifiedExchangedDocumentContext><ram:GuidelineSpecifiedDocumentContextParameter><ram:ID>urn:ferd:CrossIndustryDocument:invoice:1p0:comfort</ram:ID></ram:GuidelineSpecifiedDocumentContextParameter></rsm:SpecifiedExchangedDocumentContext>
              <rsm:HeaderExchangedDocument><ram:ID>471102</ram:ID><ram:IssueDateTime><udt:DateTimeString format="102">20130305</udt:DateTimeString></ram:IssueDateTime></rsm:HeaderExchangedDocument>
              <rsm:SpecifiedSupplyChainTradeTransaction>
                <ram:ApplicableSupplyChainTradeAgreement><ram:SellerTradeParty><ram:Name>Lieferant GmbH</ram:Name></ram:SellerTradeParty></ram:ApplicableSupplyChainTradeAgreement>
                <ram:ApplicableSupplyChainTradeSettlement><ram:InvoiceCurrencyCode>EUR</ram:InvoiceCurrencyCode>
                  <ram:ApplicableTradeTax><ram:ApplicablePercent>7.00</ram:ApplicablePercent></ram:ApplicableTradeTax>
                  <ram:SpecifiedTradeSettlementMonetarySummation><ram:GrandTotalAmount currencyID="EUR">529.87</ram:GrandTotalAmount></ram:SpecifiedTradeSettlementMonetarySummation>
                </ram:ApplicableSupplyChainTradeSettlement>
                <ram:IncludedSupplyChainTradeLineItem><ram:SpecifiedTradeProduct><ram:Name>Joghurt</ram:Name></ram:SpecifiedTradeProduct></ram:IncludedSupplyChainTradeLineItem>
              </rsm:SpecifiedSupplyChainTradeTransaction>
            </rsm:CrossIndustryDocument>
            """)!;

        (invoice.Profile, invoice.Number, invoice.Seller!.Name, invoice.GrandTotal!.Value).Should().Be(("Comfort", "471102", "Lieferant GmbH", 529.87m));
        invoice.Lines.Should().ContainSingle().Which.Name.Should().Be("Joghurt");
        invoice.Taxes.Should().ContainSingle().Which.Percent.Should().Be("7.00");
    }

    [Fact]
    public void OtherAttachments_AreNoInvoice()
    {
        Read("<note>Total 1469.13</note>").Should().BeNull();
        Read("not xml").Should().BeNull();
        Read(InvoiceFixtures.Xml().Replace("</rsm:CrossIndustryInvoice>", "")).Should().BeNull("half a file can say anything");
        Read(InvoiceFixtures.Xml(guideline: "urn:ferd:CrossIndustryDocument:order:1p0:basic")).Should().BeNull("an order is not an invoice");
    }

    [Fact]
    public void FollowsNothingInTheFile_AndGivesUpOnDeepNesting()
    {
        var body = InvoiceFixtures.Xml()[InvoiceFixtures.Xml().IndexOf("<rsm:", StringComparison.Ordinal)..];
        Read("<!DOCTYPE x [<!ENTITY a SYSTEM \"file:///etc/passwd\">]>" + body.Replace("Beispiel AG", "&a;")).Should().BeNull();

        var nested = string.Concat(Enumerable.Repeat("<a>", 100_000)) + string.Concat(Enumerable.Repeat("</a>", 100_000));
        Read(body.Replace("</rsm:CrossIndustryInvoice>", nested + "</rsm:CrossIndustryInvoice>")).Should().BeNull();
    }

    [Theory]
    [InlineData("urn:factur-x.eu:1p0:minimum", "Minimum")]
    [InlineData("urn:factur-x.eu:1p0:basicwl", "Basic WL")]
    [InlineData("urn:cen.eu:en16931:2017#compliant#urn:factur-x.eu:1p0:basic", "Basic")]
    [InlineData("urn:cen.eu:en16931:2017#conformant#urn:factur-x.eu:1p0:extended", "Extended")]
    [InlineData("urn:cen.eu:en16931:2017#compliant#urn:xoev-de:kosit:standard:xrechnung_2.0", "XRechnung")]
    [InlineData("urn:example:own", null)]
    public void NamesTheProfile(string guideline, string? name) =>
        Read(InvoiceFixtures.Xml(guideline, lines: false))!.Profile.Should().Be(name);
}
