using System.Globalization;

namespace Excise.Interchange.Invoices;

/// <summary>An amount as the data writes it, and as a number when it is one.</summary>
internal sealed record InvoiceAmount(string Written, decimal? Value, string? Currency)
{
    public static InvoiceAmount? From(string? written, string? currency) => string.IsNullOrWhiteSpace(written) ? null
        : new(written.Trim(), Parse(written), string.IsNullOrWhiteSpace(currency) ? null : currency.Trim());

    internal static decimal? Parse(string written) => decimal.TryParse(written.Trim(),
        NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) ? value : null;
}

/// <summary>A date as the data writes it, and as a date when it is one.</summary>
internal sealed record InvoiceDate(string Written, DateOnly? Value);

/// <summary>The seller, the buyer or the payee.</summary>
/// <param name="Address">Its lines, the country code last.</param>
/// <param name="TaxNumbers">VAT and tax numbers.</param>
/// <param name="Contact">Name, telephone and e-mail address of the person to ask.</param>
internal sealed record InvoiceParty(
    string? Name, IReadOnlyList<string> Address, IReadOnlyList<string> TaxNumbers, IReadOnlyList<string> Contact);

/// <summary>One thing sold.</summary>
/// <param name="Unit">The unit's code (UN/ECE Recommendation 20), such as <c>HUR</c> for hours.</param>
internal sealed record InvoiceLine(
    string? Id, string? Name, string? Description, string? Quantity, string? Unit,
    InvoiceAmount? UnitPrice, string? TaxPercent, InvoiceAmount? Total);

/// <summary>What is owed in tax at one rate.</summary>
/// <param name="Category">The code of the kind of tax: <c>S</c> standard, <c>AE</c> reverse charge and so on.</param>
internal sealed record InvoiceTax(
    string? Category, string? Percent, InvoiceAmount? Basis, InvoiceAmount? Amount, string? ExemptionReason);

/// <summary>Taken off or added to the whole invoice.</summary>
internal sealed record InvoiceAllowance(bool IsCharge, string? Reason, InvoiceAmount? Amount);

/// <summary>Where to pay.</summary>
/// <param name="Account">An IBAN, or a national account number.</param>
internal sealed record InvoiceAccount(string Account, bool IsIban, string? Holder, string? Bic);

/// <summary>What an attached Factur-X, ZUGFeRD or XRechnung file says (#2762). Nothing in it has been checked.</summary>
internal sealed record InvoiceData
{
    /// <summary>The attached file it was read from.</summary>
    public required string FileName { get; init; }

    /// <summary>The identifier of the rules the data follows, as written.</summary>
    public string? Guideline { get; init; }

    public string? Number { get; init; }

    /// <summary>The code of the kind of document (UNTDID 1001): <c>380</c> is an invoice, <c>381</c> a credit note.</summary>
    public string? TypeCode { get; init; }

    public InvoiceDate? Issued { get; init; }

    public InvoiceDate? Delivered { get; init; }

    public InvoiceDate? PeriodStart { get; init; }

    public InvoiceDate? PeriodEnd { get; init; }

    public InvoiceDate? Due { get; init; }

    public string? BuyerReference { get; init; }

    public string? OrderNumber { get; init; }

    public InvoiceParty? Seller { get; init; }

    public InvoiceParty? Buyer { get; init; }

    /// <summary>Who gets the money, when that is not the seller.</summary>
    public InvoiceParty? Payee { get; init; }

    public string? Currency { get; init; }

    public IReadOnlyList<InvoiceLine> Lines { get; init; } = [];

    /// <summary>There were more lines than Excise reads.</summary>
    public bool HasMoreLines { get; init; }

    public IReadOnlyList<InvoiceAllowance> Allowances { get; init; } = [];

    public IReadOnlyList<InvoiceTax> Taxes { get; init; } = [];

    public InvoiceAmount? LinesTotal { get; init; }

    public InvoiceAmount? AllowancesTotal { get; init; }

    public InvoiceAmount? ChargesTotal { get; init; }

    /// <summary>Without tax.</summary>
    public InvoiceAmount? NetTotal { get; init; }

    public InvoiceAmount? TaxTotal { get; init; }

    /// <summary>With tax.</summary>
    public InvoiceAmount? GrandTotal { get; init; }

    public InvoiceAmount? Prepaid { get; init; }

    public InvoiceAmount? DueTotal { get; init; }

    public IReadOnlyList<InvoiceAccount> Accounts { get; init; } = [];

    public string? PaymentReference { get; init; }

    public string? PaymentTerms { get; init; }

    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>The level's name as its publishers write it, or null when it is not one Excise knows.</summary>
    public string? Profile
    {
        get
        {
            var id = Guideline?.ToLowerInvariant();
            return id switch
            {
                null => null,
                _ when id.Contains("xrechnung") => "XRechnung",
                _ when id.Contains("extended") => "Extended",
                _ when id.Contains("basicwl") => "Basic WL",
                _ when id.Contains("minimum") => "Minimum",
                _ when id.EndsWith("basic", StringComparison.Ordinal) => "Basic",
                _ when id.EndsWith("comfort", StringComparison.Ordinal) || id.EndsWith("komfort", StringComparison.Ordinal) => "Comfort",
                "urn:cen.eu:en16931:2017" => "EN 16931",
                _ => null,
            };
        }
    }
}
