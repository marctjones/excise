using System;
using System.Collections.Generic;
using System.Linq;
using Excise.App.Services;
using Excise.Interchange.Invoices;

namespace Excise.App.Models;

internal sealed record InvoiceRow(string Label, string Value);

internal sealed record InvoiceSection(string Title, IReadOnlyList<InvoiceRow> Rows);

/// <param name="Details">The address, tax numbers and contact, a line each.</param>
internal sealed record InvoicePartyText(string Role, string Name, string Details);

internal sealed record InvoiceLineRow(string Id, string Name, string Description, string Quantity, string UnitPrice, string Tax, string Total);

/// <summary>What the invoice view shows (#2762), in the order of a printed invoice.</summary>
internal sealed class InvoiceSheet
{
    public InvoiceSheet(InvoiceData invoice)
    {
        Title = InvoiceText.Kind(invoice.TypeCode) + (invoice.Number is { } number ? " " + InvoiceText.Shown(number) : string.Empty);
        Source = invoice.Profile is { } profile
            ? UiText.Format(Strings.FromTheAttachedFileAtThe, InvoiceText.Shown(invoice.FileName), profile)
            : UiText.Format(Strings.FromTheAttachedFileExciseShows, InvoiceText.Shown(invoice.FileName));

        Parties = [.. new[] { Party(Strings.Seller, invoice.Seller), Party(Strings.Buyer, invoice.Buyer), Party(Strings.PayTo, invoice.Payee) }.OfType<InvoicePartyText>()];

        Sections = [.. new[]
        {
            Section(Strings.Details,
                (Strings.InvoiceDate, InvoiceText.Date(invoice.Issued)),
                (Strings.Delivered, InvoiceText.Date(invoice.Delivered)),
                (Strings.Period, Period(invoice)),
                (Strings.OrderNumber, invoice.OrderNumber is { } order ? InvoiceText.Shown(order) : null),
                (Strings.BuyersReference, invoice.BuyerReference is { } reference ? InvoiceText.Shown(reference) : null)),
            Section(Strings.Payment,
                [(Strings.PayBy, InvoiceText.Date(invoice.Due)),
                .. invoice.Accounts.SelectMany(a => new (string, string?)[]
                {
                    (Strings.BankAccount, InvoiceText.Account(a)),
                    ("BIC", a.Bic is { } bic ? InvoiceText.Shown(bic) : null),
                    (Strings.AccountHolder, a.Holder is { } holder ? InvoiceText.Shown(holder) : null),
                }),
                (Strings.PaymentReference, invoice.PaymentReference is { } payment ? InvoiceText.Shown(payment) : null),
                (Strings.Terms, invoice.PaymentTerms is { } terms ? InvoiceText.Shown(terms) : null)]),
        }.Where(s => s.Rows.Count > 0)];

        Lines = [.. invoice.Lines.Select(l => new InvoiceLineRow(
            Text(l.Id), Text(l.Name), Text(l.Description), InvoiceText.Quantity(l.Quantity, l.Unit) ?? string.Empty,
            InvoiceText.Amount(l.UnitPrice, withCurrency: false) ?? string.Empty, InvoiceText.Percent(l.TaxPercent) ?? string.Empty,
            InvoiceText.Amount(l.Total, withCurrency: false) ?? string.Empty))];
        MoreLines = invoice.HasMoreLines ? UiText.Format(Strings.OnlyTheFirstLinesAreShown, Lines.Count) : null;

        Totals = Section(Strings.Totals,
            [(Strings.Lines, InvoiceText.Amount(invoice.LinesTotal)),
            .. invoice.Allowances.Select(a => (
                (a.IsCharge ? Strings.Charge : Strings.Discount) + (a.Reason is { } reason ? $": {InvoiceText.Shown(reason)}" : string.Empty),
                InvoiceText.Amount(a.Amount) is { } amount ? (a.IsCharge ? amount : "−" + amount) : null)),
            (Strings.TotalWithoutTax, InvoiceText.Amount(invoice.NetTotal)),
            .. invoice.Taxes.Select(t => (
                InvoiceText.Amount(t.Basis) is { } basis ? UiText.Format(Strings.On, InvoiceText.Tax(t), basis) : InvoiceText.Tax(t), InvoiceText.Amount(t.Amount))),
            // Each rate is listed above; their sum is news only when there are several, or none.
            (Strings.TotalTax, invoice.Taxes.Count == 1 && invoice.Taxes[0].Amount?.Value == invoice.TaxTotal?.Value ? null : InvoiceText.Amount(invoice.TaxTotal)),
            (Strings.TotalWithTax, InvoiceText.Amount(invoice.GrandTotal)),
            (Strings.AlreadyPaid, invoice.Prepaid?.Value == 0 ? null : InvoiceText.Amount(invoice.Prepaid)),
            (Strings.AmountToPay, InvoiceText.Amount(invoice.DueTotal))]).Rows;

        Notes = string.Join("\n\n", invoice.Notes.Concat(invoice.Taxes.Select(t => t.ExemptionReason).OfType<string>()).Distinct().Select(InvoiceText.Shown));

        var missing = new (string Name, bool IsMissing)[]
        {
            (Strings.TheLines, invoice.Lines.Count == 0),
            (Strings.TheTaxRates, invoice.Taxes.Count == 0),
            (Strings.ABankAccount, invoice.Accounts.Count == 0),
            (Strings.ADateToPayBy, invoice.Due == null),
        }.Where(m => m.IsMissing).Select(m => m.Name).ToList();
        Missing = missing.Count == 0 ? null : UiText.Format(Strings.TheDataLeavesOutLookFor, UiText.List(missing));
    }

    public string Title { get; }

    public string Source { get; }

    public IReadOnlyList<InvoicePartyText> Parties { get; }

    public IReadOnlyList<InvoiceSection> Sections { get; }

    public IReadOnlyList<InvoiceLineRow> Lines { get; }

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
        ({ } start, null) => UiText.Format(Strings.From, start),
        (null, { } end) => UiText.Format(Strings.Until, end),
        var (start, end) => UiText.Format(Strings.To, start, end),
    };

    private static InvoiceSection Section(string title, params (string Label, string? Value)[] rows) =>
        new(title, [.. rows.Where(r => !string.IsNullOrEmpty(r.Value)).Select(r => new InvoiceRow(r.Label, r.Value!))]);

    private static InvoicePartyText? Party(string role, InvoiceParty? party) => party == null ? null
        : new(role, Text(party.Name), string.Join('\n', party.Address.Concat(party.TaxNumbers.Select(t => UiText.Format(Strings.TaxNumber, t))).Concat(party.Contact).Select(InvoiceText.Shown)));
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
                InvoiceCheck.Found => Strings.AlsoOnThePage,
                InvoiceCheck.OtherShown => UiText.Format(Strings.ThePageShows, InvoiceText.OnPage(v)),
                _ => Strings.NotFoundOnThePage,
            },
            v.Result != InvoiceCheck.Found))];

        var pictures = comparison.PagesWithoutText is > 0 and var count
            ? " " + UiText.Plural(nameof(Strings.PagesHaveNoTextAndWere_Other), count)
            : string.Empty;
        Limit = !comparison.CanCompare
            ? Strings.ThePagesHaveNoTextOnly
            : UiText.Format(Strings.ExciseLookedForTheseValuesIn, pictures);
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
