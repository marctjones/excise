using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Excise.Core.Document;

namespace Excise.Core.Invoices;

/// <summary>
/// Finds and reads the invoice data in a PDF (#2762): Factur-X, ZUGFeRD 1 and 2, and XRechnung, which are all UN/CEFACT
/// Cross Industry Invoice XML. A file is known by what is in it, not by its name. Elements are matched by their names
/// without the namespace, because the versions differ in little else.
/// </summary>
internal static class InvoiceReader
{
    private const int MaxBytes = 20_000_000;
    private const int MaxDepth = 64;
    private const int MaxLines = 5_000;

    /// <summary>The invoice data in the document, or null. An attachment that cannot be read is no invoice.</summary>
    public static InvoiceData? Find(PdfDocument document)
    {
        foreach (var file in document.GetEmbeddedFiles().OrderByDescending(f => IsUsualName(f.FileName ?? f.Name)))
        {
            var name = file.FileName ?? file.Name;
            if ((name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) || file.MimeType is "text/xml" or "application/xml")
                && file.Bytes is { } bytes && Read(bytes, name) is { } invoice)
                return invoice;
        }
        return null;
    }

    private static bool IsUsualName(string name) =>
        name.ToLowerInvariant() is "factur-x.xml" or "zugferd-invoice.xml" or "xrechnung.xml";

    /// <summary>Reads nothing outside the file, and gives up on one that is too large or nested too deep.</summary>
    public static InvoiceData? Read(byte[] xml, string fileName)
    {
        if (xml.Length > MaxBytes)
            return null;
        XElement root;
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaxBytes,
            };
            // Most attachments are no invoice, so the first element decides before the rest is read.
            using (var probe = XmlReader.Create(new MemoryStream(xml), settings))
            {
                if (probe.MoveToContent() != XmlNodeType.Element || probe.LocalName is not ("CrossIndustryInvoice" or "CrossIndustryDocument"))
                    return null;
                while (probe.Read())
                {
                    if (probe.Depth > MaxDepth)
                        return null;
                }
            }
            using var reader = XmlReader.Create(new MemoryStream(xml), settings);
            root = XDocument.Load(reader).Root!;
        }
        catch (Exception ex) when (ex is XmlException or ArgumentException or NotSupportedException)
        {
            return null;
        }

        var guideline = Text(root, "ExchangedDocumentContext|SpecifiedExchangedDocumentContext", "GuidelineSpecifiedDocumentContextParameter", "ID");
        // ZUGFeRD 1 had orders in the same form.
        if (guideline?.Contains(":order:", StringComparison.OrdinalIgnoreCase) == true)
            return null;

        var header = Child(root, "ExchangedDocument|HeaderExchangedDocument");
        var trade = Child(root, "SupplyChainTradeTransaction|SpecifiedSupplyChainTradeTransaction");
        var agreement = Child(trade, "ApplicableHeaderTradeAgreement|ApplicableSupplyChainTradeAgreement");
        var delivery = Child(trade, "ApplicableHeaderTradeDelivery|ApplicableSupplyChainTradeDelivery");
        var settlement = Child(trade, "ApplicableHeaderTradeSettlement|ApplicableSupplyChainTradeSettlement");
        var sums = Child(settlement, "SpecifiedTradeSettlementHeaderMonetarySummation|SpecifiedTradeSettlementMonetarySummation");
        var currency = Text(settlement, "InvoiceCurrencyCode");
        InvoiceAmount? Sum(string name) => Amount(Children(sums, name).FirstOrDefault(e => (string?)e.Attribute("currencyID") == currency)
            ?? Child(sums, name), currency);

        var terms = Children(settlement, "SpecifiedTradePaymentTerms").ToList();
        var lines = Children(trade, "IncludedSupplyChainTradeLineItem").Take(MaxLines + 1).ToList();
        return new InvoiceData
        {
            FileName = fileName,
            Guideline = guideline,
            Number = Text(header, "ID"),
            TypeCode = Text(header, "TypeCode"),
            Issued = Date(Child(header, "IssueDateTime")),
            Delivered = Date(Child(Child(delivery, "ActualDeliverySupplyChainEvent"), "OccurrenceDateTime")),
            PeriodStart = Date(Child(Child(settlement, "BillingSpecifiedPeriod"), "StartDateTime")),
            PeriodEnd = Date(Child(Child(settlement, "BillingSpecifiedPeriod"), "EndDateTime")),
            Due = terms.Select(t => Date(Child(t, "DueDateDateTime"))).FirstOrDefault(d => d != null),
            BuyerReference = Text(agreement, "BuyerReference"),
            OrderNumber = Text(agreement, "BuyerOrderReferencedDocument", "IssuerAssignedID|ID"),
            Seller = Party(Child(agreement, "SellerTradeParty")),
            Buyer = Party(Child(agreement, "BuyerTradeParty")),
            Payee = Party(Child(settlement, "PayeeTradeParty")),
            Currency = currency,
            Lines = [.. lines.Take(MaxLines).Select(l => Line(l, currency))],
            HasMoreLines = lines.Count > MaxLines,
            Allowances = [.. Children(settlement, "SpecifiedTradeAllowanceCharge").Select(a => new InvoiceAllowance(
                Text(a, "ChargeIndicator") is "true" or "1", Text(a, "Reason"), Amount(Child(a, "ActualAmount"), currency)))],
            Taxes = [.. Children(settlement, "ApplicableTradeTax").Select(t => new InvoiceTax(
                Text(t, "CategoryCode"), Text(t, "RateApplicablePercent|ApplicablePercent"),
                Amount(Child(t, "BasisAmount"), currency), Amount(Child(t, "CalculatedAmount"), currency), Text(t, "ExemptionReason")))],
            LinesTotal = Sum("LineTotalAmount"),
            AllowancesTotal = Sum("AllowanceTotalAmount"),
            ChargesTotal = Sum("ChargeTotalAmount"),
            NetTotal = Sum("TaxBasisTotalAmount"),
            TaxTotal = Sum("TaxTotalAmount"),
            GrandTotal = Sum("GrandTotalAmount"),
            Prepaid = Sum("TotalPrepaidAmount"),
            DueTotal = Sum("DuePayableAmount"),
            Accounts = [.. Children(settlement, "SpecifiedTradeSettlementPaymentMeans").Select(Account).OfType<InvoiceAccount>().Distinct()],
            PaymentReference = Text(settlement, "PaymentReference"),
            PaymentTerms = Join(terms.Select(t => Text(t, "Description"))),
            Notes = [.. Children(header, "IncludedNote").Select(n => Text(n, "Content")).OfType<string>()],
        };
    }

    private static InvoiceParty? Party(XElement? party)
    {
        if (party == null)
            return null;
        var address = Child(party, "PostalTradeAddress");
        var contact = Child(party, "DefinedTradeContact");
        var result = new InvoiceParty(
            Text(party, "Name"),
            [.. new[]
            {
                Text(address, "LineOne"), Text(address, "LineTwo"), Text(address, "LineThree"),
                Join([Text(address, "PostcodeCode"), Text(address, "CityName")], " "), Text(address, "CountryID"),
            }.OfType<string>()],
            [.. Children(party, "SpecifiedTaxRegistration").Select(r => Text(r, "ID")).OfType<string>()],
            [.. new[]
            {
                Text(contact, "PersonName"), Text(contact, "DepartmentName"),
                Text(contact, "TelephoneUniversalCommunication", "CompleteNumber"),
                Text(contact, "EmailURIUniversalCommunication", "URIID"),
            }.OfType<string>()]);
        return result is { Name: null, Address.Count: 0, TaxNumbers.Count: 0, Contact.Count: 0 } ? null : result;
    }

    private static InvoiceLine Line(XElement line, string? currency)
    {
        var product = Child(line, "SpecifiedTradeProduct");
        var settlement = Child(line, "SpecifiedLineTradeSettlement|SpecifiedSupplyChainTradeSettlement");
        var quantity = Child(Child(line, "SpecifiedLineTradeDelivery|SpecifiedSupplyChainTradeDelivery"), "BilledQuantity");
        return new InvoiceLine(
            Text(line, "AssociatedDocumentLineDocument", "LineID"),
            Text(product, "Name"),
            Text(product, "Description") ?? Join(Children(Child(line, "AssociatedDocumentLineDocument"), "IncludedNote").Select(n => Text(n, "Content"))),
            Text(quantity), (string?)quantity?.Attribute("unitCode"),
            Amount(Child(Child(Child(line, "SpecifiedLineTradeAgreement|SpecifiedSupplyChainTradeAgreement"), "NetPriceProductTradePrice"), "ChargeAmount"), currency),
            Text(settlement, "ApplicableTradeTax", "RateApplicablePercent|ApplicablePercent"),
            Amount(Child(Child(settlement, "SpecifiedTradeSettlementLineMonetarySummation|SpecifiedTradeSettlementMonetarySummation"), "LineTotalAmount"), currency));
    }

    private static InvoiceAccount? Account(XElement means)
    {
        var account = Child(means, "PayeePartyCreditorFinancialAccount");
        var iban = Text(account, "IBANID");
        return (iban ?? Text(account, "ProprietaryID")) is { } number
            ? new InvoiceAccount(number, iban != null, Text(account, "AccountName"),
                Text(means, "PayeeSpecifiedCreditorFinancialInstitution", "BICID"))
            : null;
    }

    private static InvoiceAmount? Amount(XElement? amount, string? currency) =>
        InvoiceAmount.From(Text(amount), (string?)amount?.Attribute("currencyID") ?? currency);

    /// <summary>The date is in a <c>DateTimeString</c> as <c>20180305</c>; early files wrote <c>2018-03-05T00:00:00</c>.</summary>
    private static InvoiceDate? Date(XElement? date)
    {
        if (Text(date) is not { } written)
            return null;
        return new InvoiceDate(written,
            written.Length >= 8 && DateOnly.TryParseExact(written[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var compact) ? compact
            : written.Length >= 10 && DateOnly.TryParseExact(written[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dashed) ? dashed
            : null);
    }

    private static string? Join(IEnumerable<string?> parts, string separator = "\n") =>
        string.Join(separator, parts.OfType<string>()) is { Length: > 0 } joined ? joined : null;

    /// <param name="names">Alternatives, separated by <c>|</c>.</param>
    private static IEnumerable<XElement> Children(XElement? parent, string names) =>
        parent?.Elements().Where(e => names.Split('|').Contains(e.Name.LocalName)) ?? [];

    private static XElement? Child(XElement? parent, string names) => Children(parent, names).FirstOrDefault();

    private static string? Text(XElement? parent, params string[] path)
    {
        var element = path.Aggregate(parent, Child);
        return element?.Value.Trim() is { Length: > 0 } text ? text : null;
    }
}
