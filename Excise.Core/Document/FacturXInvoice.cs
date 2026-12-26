using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Excise.Core.Primitives;

namespace Excise.Core.Document;

/// <summary>One readable line of invoice data (#2762).</summary>
internal sealed record FacturXField(string Label, string Value);

/// <summary>A value from the invoice XML, and how the page text compares with it.</summary>
internal sealed record FacturXCheck(string Label, string XmlValue, string Result);

/// <summary>What Excise read from a Factur-X or ZUGFeRD attachment, and what it compared.</summary>
internal sealed record FacturXReport(
    string FileName,
    IReadOnlyList<FacturXField> Fields,
    IReadOnlyList<string> MissingFromData,
    IReadOnlyList<FacturXCheck> Checks,
    string Notice);

/// <summary>
/// Reads a Factur-X or ZUGFeRD invoice from its XML attachment and compares the main values with the page text.
/// Nothing is looked up online. The notice never says the invoice is genuine or valid.
/// </summary>
internal static class FacturXInvoice
{
    private const int MaxBytes = 5 * 1024 * 1024;

    private static readonly string[] KnownNames =
        ["factur-x.xml", "zugferd-invoice.xml", "xrechnung.xml", "ZUGFeRD-invoice.xml"];

    internal static bool LooksLikeInvoice(PdfEmbeddedFile file)
    {
        var name = file.FileName ?? file.Name;
        if (KnownNames.Any(known => name.Equals(known, StringComparison.OrdinalIgnoreCase)))
            return file.Bytes is { Length: > 0 };
        return file.Bytes is { Length: > 0 } bytes && LooksLikeInvoiceXml(bytes);
    }

    internal static FacturXReport? TryRead(PdfDocument document)
    {
        var file = document.GetEmbeddedFiles().FirstOrDefault(LooksLikeInvoice);
        if (file?.Bytes is not { Length: > 0 } bytes)
            return null;
        if (bytes.Length > MaxBytes)
            return new FacturXReport(file.FileName ?? file.Name, [], ["The invoice data is too large to read."], [],
                "The invoice data is too large to read.");

        XDocument xml;
        try { xml = Load(bytes); }
        catch (Exception ex) when (ex is XmlException or InvalidOperationException)
        {
            return new FacturXReport(file.FileName ?? file.Name, [], ["The invoice data could not be read."], [],
                "The invoice data could not be read.");
        }

        var fields = new List<FacturXField>();
        var missing = new List<string>();
        Add(fields, missing, "Invoice number", Child(First(xml, "ExchangedDocument"), "ID") ?? FirstText(xml, "ID"));
        Add(fields, missing, "Invoice date", DateIn(xml, "IssueDateTime"));
        Add(fields, missing, "Seller", Child(First(xml, "SellerTradeParty"), "Name"));
        Add(fields, missing, "Buyer", Child(First(xml, "BuyerTradeParty"), "Name"));
        Add(fields, missing, "Due date", DateIn(xml, "DueDateDateTime"));
        Add(fields, missing, "Amount due", FirstText(xml, "DuePayableAmount") ?? FirstText(xml, "GrandTotalAmount"));
        Add(fields, missing, "Tax", FirstText(xml, "TaxTotalAmount"));
        Add(fields, missing, "IBAN", FirstText(xml, "IBANID"));
        Add(fields, missing, "Account name", FirstText(xml, "AccountName"));

        var lines = All(xml, "IncludedSupplyChainTradeLineItem");
        if (lines.Count == 0)
            missing.Add("This profile has no invoice lines.");
        else
        {
            for (var i = 0; i < lines.Count && i < 50; i++)
            {
                var line = lines[i];
                var name = Child(line, "Name") ?? Child(line, "SellerAssignedID") ?? $"Line {i + 1}";
                var qty = Child(line, "BilledQuantity");
                var total = Child(line, "LineTotalAmount");
                fields.Add(new FacturXField($"Line {i + 1}", string.Join(" · ", new[] { name, qty, total }.Where(s => !string.IsNullOrWhiteSpace(s)))));
            }
        }

        var page = PageText(document);
        var checks = Compare(fields, page);
        return new FacturXReport(file.FileName ?? file.Name, fields, missing, checks, NoticeOf(page, checks, fields));
    }

    private static XDocument Load(byte[] bytes)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxBytes,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
        };
        using var input = new MemoryStream(bytes, writable: false);
        using var reader = XmlReader.Create(input, settings);
        return XDocument.Load(reader);
    }

    private static bool LooksLikeInvoiceXml(byte[] bytes)
    {
        var sample = Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 4000));
        return sample.Contains("CrossIndustryInvoice", StringComparison.Ordinal)
            || sample.Contains("CrossIndustryDocument", StringComparison.Ordinal)
            || sample.Contains("Factur-X", StringComparison.OrdinalIgnoreCase)
            || sample.Contains("ZUGFeRD", StringComparison.OrdinalIgnoreCase);
    }

    private static void Add(List<FacturXField> fields, List<string> missing, string label, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            missing.Add(label);
        else
            fields.Add(new FacturXField(label, value.Trim()));
    }

    private static string? DateIn(XDocument xml, string parent)
    {
        foreach (var node in All(xml, parent))
        {
            var raw = Child(node, "DateTimeString") ?? node.Value;
            if (FormatDate(raw) is { } formatted)
                return formatted;
        }
        return null;
    }

    private static List<XElement> All(XContainer root, string localName) =>
        root.Descendants().Where(element => element.Name.LocalName == localName).ToList();

    private static XElement? First(XDocument xml, string localName) => All(xml, localName).FirstOrDefault();

    private static string? FirstText(XDocument xml, string localName) =>
        First(xml, localName) is { } node && !string.IsNullOrWhiteSpace(node.Value) ? node.Value.Trim() : null;

    private static string? Child(XElement? node, string localName)
    {
        if (node == null)
            return null;
        foreach (var child in node.Elements())
        {
            if (child.Name.LocalName == localName && !string.IsNullOrWhiteSpace(child.Value))
                return child.Value.Trim();
            if (Child(child, localName) is { } nested)
                return nested;
        }
        return null;
    }

    private static string PageText(PdfDocument document)
    {
        var text = new StringBuilder();
        for (var page = 1; page <= document.PageCount; page++)
        {
            try { text.AppendLine(document.GetPage(page).Text); }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { }
        }
        return text.ToString();
    }

    private static List<FacturXCheck> Compare(IReadOnlyList<FacturXField> fields, string page)
    {
        var checks = new List<FacturXCheck>();
        if (string.IsNullOrWhiteSpace(page))
            return checks;
        foreach (var field in fields.Where(f => f.Label is "Invoice number" or "Invoice date" or "Seller" or "Buyer"
                     or "Amount due" or "IBAN" or "Due date"))
        {
            checks.Add(new FacturXCheck(field.Label, field.Value, Match(field, page)));
        }
        return checks;
    }

    private static string Match(FacturXField field, string page)
    {
        if (field.Label is "Amount due")
        {
            if (!TryAmount(field.Value, out var amount))
                return "not compared";
            return PageHasAmount(page, amount) ? "found on the page" : OtherAmount(page, amount);
        }

        if (field.Label is "Invoice date" or "Due date")
            return PageHasDate(page, field.Value) ? "found on the page" : "not found on the page";

        var needle = Compact(field.Value);
        return Compact(page).Contains(needle, StringComparison.OrdinalIgnoreCase)
            ? "found on the page"
            : "not found on the page";
    }

    private static string OtherAmount(string page, decimal expected)
    {
        foreach (var token in AmountTokens(page))
            if (TryAmount(token, out var found) && found != expected && Math.Abs(found) >= 1)
                return "the page shows another amount";
        return "not found on the page";
    }

    private static bool PageHasAmount(string page, decimal amount) =>
        AmountTokens(page).Any(token => TryAmount(token, out var found) && found == amount);

    private static bool PageHasDate(string page, string value)
    {
        if (FormatDate(value) is not { } canonical)
            return Compact(page).Contains(Compact(value), StringComparison.OrdinalIgnoreCase);
        if (!DateTime.TryParseExact(canonical, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return false;
        string[] forms =
        [
            date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            date.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
            date.ToString("d.M.yyyy", CultureInfo.InvariantCulture),
            date.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture),
            date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
            date.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
        ];
        var compact = Compact(page);
        return forms.Any(form => compact.Contains(Compact(form), StringComparison.Ordinal));
    }

    private static readonly System.Text.RegularExpressions.Regex AmountPattern = new(
        @"\d{1,3}(?:[ \u00A0]\d{3})+(?:[.,]\d+)?|\d+[.,]\d+|\d+",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(2));

    private static IEnumerable<string> AmountTokens(string page)
    {
        foreach (System.Text.RegularExpressions.Match match in AmountPattern.Matches(page))
            yield return match.Value;
    }

    internal static bool TryAmount(string text, out decimal amount)
    {
        amount = 0;
        var raw = text.Trim().Replace(" ", "", StringComparison.Ordinal);
        if (raw.Length == 0)
            return false;
        var lastComma = raw.LastIndexOf(',');
        var lastDot = raw.LastIndexOf('.');
        if (lastComma >= 0 && lastDot >= 0)
            raw = lastComma > lastDot ? raw.Replace(".", "", StringComparison.Ordinal).Replace(',', '.') : raw.Replace(",", "", StringComparison.Ordinal);
        else if (lastComma >= 0)
        {
            var decimals = raw.Length - lastComma - 1;
            raw = decimals == 3 && raw.Count(c => c == ',') == 1 && lastComma > 0
                ? raw.Replace(",", "", StringComparison.Ordinal)
                : raw.Replace(',', '.');
        }
        return decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out amount);
    }

    private static string? FormatDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        var digits = new string(raw.Where(char.IsDigit).ToArray());
        if (digits.Length >= 8
            && DateTime.TryParseExact(digits[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var compact))
            return compact.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            || DateTime.TryParse(raw, CultureInfo.GetCultureInfo("de-DE"), DateTimeStyles.None, out parsed))
            return parsed.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return raw.Trim();
    }

    private static string Compact(string text) =>
        string.Concat(text.Where(c => !char.IsWhiteSpace(c) && c != '-'));

    private static string NoticeOf(string page, IReadOnlyList<FacturXCheck> checks, IReadOnlyList<FacturXField> fields)
    {
        if (string.IsNullOrWhiteSpace(page))
            return "The pages have no text to compare, so the invoice data was not checked against them. This does not say the invoice is genuine or valid.";
        var compared = string.Join(", ", checks.Select(c => c.Label));
        var skipped = string.Join(", ", fields.Select(f => f.Label).Except(checks.Select(c => c.Label)));
        var found = checks.Where(c => c.Result == "found on the page").Select(c => c.Label).ToList();
        var missing = checks.Where(c => c.Result != "found on the page").ToList();
        var lines = new List<string>
        {
            compared.Length == 0 ? "No values were compared." : $"Compared: {compared}.",
        };
        if (skipped.Length > 0)
            lines.Add($"Not compared: {skipped}.");
        if (missing.Count == 0 && found.Count > 0)
            lines.Add("Found on the page: " + string.Join(", ", found) + ". This does not say the invoice is genuine or valid.");
        foreach (var check in missing)
            lines.Add($"{check.Label}: {check.Result}.");
        return string.Join(" ", lines);
    }
}
