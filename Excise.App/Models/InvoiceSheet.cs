using System;
using System.Collections.Generic;
using System.Linq;
using Excise.App.Services;
using Excise.Core.Invoices;

namespace Excise.App.Models;

internal sealed record InvoiceRow(string Label, string Value);

internal sealed record InvoiceSection(string Title, IReadOnlyList<InvoiceRow> Rows);

/// <param name="Details">The address, tax numbers and contact, a line each.</param>
internal sealed record InvoicePartyText(string Role, string Name, string Details);

internal sealed record InvoiceLineRow(string Id, string Name, string Description, string Quantity, string UnitPrice, string Tax, string Total)
{
    public bool HasDescription => Description.Length > 0;
}

/// <summary>What the invoice view shows (#2762), in the order of a printed invoice.</summary>
internal sealed class InvoiceSheet
{
    public InvoiceSheet(InvoiceData invoice)
    {
        Title = InvoiceText.Kind(invoice.TypeCode) + (invoice.Number is { } number ? " " + InvoiceText.Shown(number) : string.Empty);
        Source = $"From the attached file {InvoiceText.Shown(invoice.FileName)}"
            + (invoice.Profile is { } profile ? $", at the {profile} level." : ".")
            + " Excise shows what it says and does not check whether it is right.";

        Parties = [.. new[] { Party("Seller", invoice.Seller), Party("Buyer", invoice.Buyer), Party("Pay to", invoice.Payee) }.OfType<InvoicePartyText>()];

        Sections = [.. new[]
        {
            Section("Details",
                ("Invoice date", InvoiceText.Date(invoice.Issued)),
                ("Delivered", InvoiceText.Date(invoice.Delivered)),
                ("Period", Period(invoice)),
                ("Order number", invoice.OrderNumber is { } order ? InvoiceText.Shown(order) : null),
                ("Buyer's reference", invoice.BuyerReference is { } reference ? InvoiceText.Shown(reference) : null)),
            Section("Payment",
                [("Pay by", InvoiceText.Date(invoice.Due)),
                .. invoice.Accounts.SelectMany(a => new (string, string?)[]
                {
                    ("Bank account", InvoiceText.Account(a)),
                    ("BIC", a.Bic is { } bic ? InvoiceText.Shown(bic) : null),
                    ("Account holder", a.Holder is { } holder ? InvoiceText.Shown(holder) : null),
                }),
                ("Payment reference", invoice.PaymentReference is { } payment ? InvoiceText.Shown(payment) : null),
                ("Terms", invoice.PaymentTerms is { } terms ? InvoiceText.Shown(terms) : null)]),
        }.Where(s => s.Rows.Count > 0)];

        Lines = [.. invoice.Lines.Select(l => new InvoiceLineRow(
            Text(l.Id), Text(l.Name), Text(l.Description), InvoiceText.Quantity(l.Quantity, l.Unit) ?? string.Empty,
            InvoiceText.Amount(l.UnitPrice, withCurrency: false) ?? string.Empty, InvoiceText.Percent(l.TaxPercent) ?? string.Empty,
            InvoiceText.Amount(l.Total, withCurrency: false) ?? string.Empty))];
        MoreLines = invoice.HasMoreLines ? $"Only the first {Lines.Count:N0} lines are shown." : null;

        Totals = Section("Totals",
            [("Lines", InvoiceText.Amount(invoice.LinesTotal)),
            .. invoice.Allowances.Select(a => (
                (a.IsCharge ? "Charge" : "Discount") + (a.Reason is { } reason ? $": {InvoiceText.Shown(reason)}" : string.Empty),
                InvoiceText.Amount(a.Amount) is { } amount ? (a.IsCharge ? amount : "−" + amount) : null)),
            ("Total without tax", InvoiceText.Amount(invoice.NetTotal)),
            .. invoice.Taxes.Select(t => (
                InvoiceText.Tax(t) + (InvoiceText.Amount(t.Basis) is { } basis ? $" on {basis}" : string.Empty), InvoiceText.Amount(t.Amount))),
            // Each rate is listed above; their sum is news only when there are several, or none.
            ("Total tax", invoice.Taxes.Count == 1 && invoice.Taxes[0].Amount?.Value == invoice.TaxTotal?.Value ? null : InvoiceText.Amount(invoice.TaxTotal)),
            ("Total with tax", InvoiceText.Amount(invoice.GrandTotal)),
            ("Already paid", invoice.Prepaid?.Value == 0 ? null : InvoiceText.Amount(invoice.Prepaid)),
            ("Amount to pay", InvoiceText.Amount(invoice.DueTotal))]).Rows;

        Notes = string.Join("\n\n", invoice.Notes.Concat(invoice.Taxes.Select(t => t.ExemptionReason).OfType<string>()).Distinct().Select(InvoiceText.Shown));

        var missing = new (string Name, bool IsMissing)[]
        {
            ("the lines", invoice.Lines.Count == 0),
            ("the tax rates", invoice.Taxes.Count == 0),
            ("a bank account", invoice.Accounts.Count == 0),
            ("a date to pay by", invoice.Due == null),
        }.Where(m => m.IsMissing).Select(m => m.Name).ToList();
        Missing = missing.Count == 0 ? null : $"The data leaves out {InvoiceText.List(missing)}. Look for them on the page.";
    }

    public string Title { get; }

    public string Source { get; }

    public IReadOnlyList<InvoicePartyText> Parties { get; }

    public IReadOnlyList<InvoiceSection> Sections { get; }

    public IReadOnlyList<InvoiceLineRow> Lines { get; }

    public bool HasLines => Lines.Count > 0;

    public string? MoreLines { get; }

    public IReadOnlyList<InvoiceRow> Totals { get; }

    public string Notes { get; }

    public bool HasNotes => Notes.Length > 0;

    /// <summary>What an invoice usually says and this data does not; the smaller levels leave out a lot.</summary>
    public string? Missing { get; }

    private static string Text(string? text) => text == null ? string.Empty : InvoiceText.Shown(text);

    private static string? Period(InvoiceData invoice) => (InvoiceText.Date(invoice.PeriodStart), InvoiceText.Date(invoice.PeriodEnd)) switch
    {
        (null, null) => null,
        ({ } start, null) => $"from {start}",
        (null, { } end) => $"until {end}",
        var (start, end) => $"{start} to {end}",
    };

    private static InvoiceSection Section(string title, params (string Label, string? Value)[] rows) =>
        new(title, [.. rows.Where(r => !string.IsNullOrEmpty(r.Value)).Select(r => new InvoiceRow(r.Label, r.Value!))]);

    private static InvoicePartyText? Party(string role, InvoiceParty? party) => party == null ? null
        : new(role, Text(party.Name), string.Join('\n', party.Address.Concat(party.TaxNumbers.Select(t => $"Tax number {t}")).Concat(party.Contact).Select(InvoiceText.Shown)));
}

/// <summary>One value of the data beside what the page shows.</summary>
internal sealed record InvoiceComparisonRow(string Label, string InData, string Result, bool IsDifferent);

/// <summary>The comparison of the data with the page (#2762). It says what was looked at, never that the invoice is right.</summary>
internal sealed class InvoiceComparisonText
{
    public InvoiceComparisonText(InvoiceData invoice, InvoicePageComparison comparison)
    {
        Rows = [.. comparison.Values.Select(v => new InvoiceComparisonRow(
            InvoiceText.Label(v.Value),
            InvoiceText.InData(v, invoice),
            v.Result switch
            {
                InvoiceCheck.Found => "Also on the page",
                InvoiceCheck.OtherShown => $"The page shows {InvoiceText.OnPage(v)}",
                _ => "Not found on the page",
            },
            v.Result != InvoiceCheck.Found))];

        var pictures = comparison.PagesWithoutText switch
        {
            0 => string.Empty,
            1 => " One page has no text and was not compared.",
            var count => $" {count} pages have no text and were not compared.",
        };
        Limit = !comparison.CanCompare
            ? "The pages have no text, only pictures, so Excise can't compare them with the data. Compare them yourself."
            : "Excise looked for these values in the text of the pages. Everything else, such as names, addresses and lines, was not compared." + pictures;
    }

    public IReadOnlyList<InvoiceComparisonRow> Rows { get; }

    /// <summary>What was not compared.</summary>
    public string Limit { get; }
}

/// <summary>What Tools ▸ Invoice Data shows.</summary>
internal sealed record InvoiceReport(InvoiceSheet Sheet, InvoiceComparisonText Comparison)
{
    public InvoiceReport(InvoiceData invoice, InvoicePageComparison comparison)
        : this(new InvoiceSheet(invoice), new InvoiceComparisonText(invoice, comparison)) { }
}
