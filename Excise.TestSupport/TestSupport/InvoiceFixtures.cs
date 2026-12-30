using System.Collections.Generic;
using System.Linq;
using System.Text;
using Excise.Attachments;
using Excise.Core.Document;

namespace Excise.TestSupport;

/// <summary>An invoice with its data attached (#2762), whose page and data a test can make differ.</summary>
internal static class InvoiceFixtures
{
    internal const string Iban = "DE89370400440532013000";
    internal const string OtherIban = "FR1420041010050500013M02606";

    /// <summary>What the page says, in the German way of writing amounts and dates.</summary>
    internal static readonly string[] Page =
    [
        "Muster Tischlerei GmbH, Hauptstr. 1, 10115 Berlin",
        "Rechnung RE-2026-0042",
        "Rechnungsdatum: 05.03.2026",
        "1  Werkbank Eiche   2 Stück   500,00   1.000,00",
        "2  Montage   3 Stunden   78,19   234,56",
        "Nettobetrag 1.234,56 EUR",
        "Umsatzsteuer 19 % 234,57 EUR",
        "Rechnungsbetrag 1.469,13 EUR",
        "IBAN DE89 3704 0044 0532 0130 00",
    ];

    /// <summary>Factur-X 1.0 (ZUGFeRD 2). Smaller levels leave out the lines.</summary>
    internal static string Xml(string guideline = "urn:cen.eu:en16931:2017", bool lines = true, string total = "1469.13",
        string date = "20260305", string iban = Iban, string typeCode = "380") => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <rsm:CrossIndustryInvoice xmlns:rsm="urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100"
            xmlns:ram="urn:un:unece:uncefact:data:standard:ReusableAggregateBusinessInformationEntity:100"
            xmlns:udt="urn:un:unece:uncefact:data:standard:UnqualifiedDataType:100">
          <rsm:ExchangedDocumentContext><ram:GuidelineSpecifiedDocumentContextParameter><ram:ID>{guideline}</ram:ID></ram:GuidelineSpecifiedDocumentContextParameter></rsm:ExchangedDocumentContext>
          <rsm:ExchangedDocument>
            <ram:ID>RE-2026-0042</ram:ID><ram:TypeCode>{typeCode}</ram:TypeCode>
            <ram:IssueDateTime><udt:DateTimeString format="102">{date}</udt:DateTimeString></ram:IssueDateTime>
            <ram:IncludedNote><ram:Content>Thank you for your order.</ram:Content></ram:IncludedNote>
          </rsm:ExchangedDocument>
          <rsm:SupplyChainTradeTransaction>
            {(lines ? Line(1, "Werkbank Eiche", "500.00", "2.0000", "C62", "1000.00") + Line(2, "Montage", "78.19", "3.0000", "HUR", "234.56") : "")}
            <ram:ApplicableHeaderTradeAgreement>
              <ram:SellerTradeParty><ram:Name>Muster Tischlerei GmbH</ram:Name>
                <ram:DefinedTradeContact><ram:PersonName>Erika Muster</ram:PersonName><ram:EmailURIUniversalCommunication><ram:URIID>info@example.com</ram:URIID></ram:EmailURIUniversalCommunication></ram:DefinedTradeContact>
                <ram:PostalTradeAddress><ram:PostcodeCode>10115</ram:PostcodeCode><ram:LineOne>Hauptstr. 1</ram:LineOne><ram:CityName>Berlin</ram:CityName><ram:CountryID>DE</ram:CountryID></ram:PostalTradeAddress>
                <ram:SpecifiedTaxRegistration><ram:ID schemeID="VA">DE123456789</ram:ID></ram:SpecifiedTaxRegistration>
              </ram:SellerTradeParty>
              <ram:BuyerTradeParty><ram:Name>Beispiel AG</ram:Name></ram:BuyerTradeParty>
            </ram:ApplicableHeaderTradeAgreement>
            <ram:ApplicableHeaderTradeDelivery/>
            <ram:ApplicableHeaderTradeSettlement>
              <ram:InvoiceCurrencyCode>EUR</ram:InvoiceCurrencyCode>
              <ram:SpecifiedTradeSettlementPaymentMeans><ram:TypeCode>58</ram:TypeCode><ram:PayeePartyCreditorFinancialAccount><ram:IBANID>{iban}</ram:IBANID></ram:PayeePartyCreditorFinancialAccount></ram:SpecifiedTradeSettlementPaymentMeans>
              <ram:ApplicableTradeTax><ram:CalculatedAmount>234.57</ram:CalculatedAmount><ram:BasisAmount>1234.56</ram:BasisAmount><ram:CategoryCode>S</ram:CategoryCode><ram:RateApplicablePercent>19.00</ram:RateApplicablePercent></ram:ApplicableTradeTax>
              <ram:SpecifiedTradePaymentTerms><ram:DueDateDateTime><udt:DateTimeString format="102">20260404</udt:DateTimeString></ram:DueDateDateTime></ram:SpecifiedTradePaymentTerms>
              <ram:SpecifiedTradeSettlementHeaderMonetarySummation>
                <ram:LineTotalAmount>1234.56</ram:LineTotalAmount><ram:TaxBasisTotalAmount>1234.56</ram:TaxBasisTotalAmount>
                <ram:TaxTotalAmount currencyID="EUR">234.57</ram:TaxTotalAmount><ram:GrandTotalAmount>{total}</ram:GrandTotalAmount><ram:DuePayableAmount>{total}</ram:DuePayableAmount>
              </ram:SpecifiedTradeSettlementHeaderMonetarySummation>
            </ram:ApplicableHeaderTradeSettlement>
          </rsm:SupplyChainTradeTransaction>
        </rsm:CrossIndustryInvoice>
        """;

    private static string Line(int id, string name, string price, string quantity, string unit, string total) => $"""
        <ram:IncludedSupplyChainTradeLineItem>
          <ram:AssociatedDocumentLineDocument><ram:LineID>{id}</ram:LineID></ram:AssociatedDocumentLineDocument>
          <ram:SpecifiedTradeProduct><ram:Name>{name}</ram:Name></ram:SpecifiedTradeProduct>
          <ram:SpecifiedLineTradeAgreement><ram:NetPriceProductTradePrice><ram:ChargeAmount>{price}</ram:ChargeAmount></ram:NetPriceProductTradePrice></ram:SpecifiedLineTradeAgreement>
          <ram:SpecifiedLineTradeDelivery><ram:BilledQuantity unitCode="{unit}">{quantity}</ram:BilledQuantity></ram:SpecifiedLineTradeDelivery>
          <ram:SpecifiedLineTradeSettlement><ram:ApplicableTradeTax><ram:RateApplicablePercent>19</ram:RateApplicablePercent></ram:ApplicableTradeTax><ram:SpecifiedTradeSettlementLineMonetarySummation><ram:LineTotalAmount>{total}</ram:LineTotalAmount></ram:SpecifiedTradeSettlementLineMonetarySummation></ram:SpecifiedLineTradeSettlement>
        </ram:IncludedSupplyChainTradeLineItem>
        """;

    /// <summary>One page with these lines (none: a page that is only a picture has no text either), and the data.</summary>
    internal static byte[] Pdf(string? xml = null, IReadOnlyList<string>? page = null, string fileName = "factur-x.xml")
    {
        var raw = new RawPdf();
        raw.SetStream(5, "", string.Join("\n", (page ?? Page).Select((line, i) => RawPdf.ShowText(line, 720 - 24 * i))));
        using var document = PdfDocument.Open(raw.Build());
        document.AddEmbeddedFile(fileName, Encoding.UTF8.GetBytes(xml ?? Xml()), "text/xml");
        return document.SaveToBytes();
    }
}
