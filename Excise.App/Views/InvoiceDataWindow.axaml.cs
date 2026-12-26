using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Excise.App.Models;

namespace Excise.App.Views;

/// <summary>Tools ▸ Invoice Data (#2762): the XML of a Factur-X, ZUGFeRD or XRechnung invoice, and how the page compares.</summary>
internal partial class InvoiceDataWindow : Window
{
    public InvoiceDataWindow()
    {
        InitializeComponent();
    }

    internal void Show(InvoiceReport report)
    {
        var (sheet, comparison) = report;
        FileName.Text = Join([sheet.Title, sheet.Source]);
        Fields.Text = Join(
        [
            .. sheet.Parties.Select(p => $"{p.Role}: {Join([p.Name, p.Details])}"),
            .. sheet.Sections.SelectMany(s => s.Rows).Select(Row),
            .. sheet.Lines.Select(l => string.Join(" · ", new[] { l.Id, l.Name, l.Quantity, l.Total }.Where(t => t.Length > 0))),
            sheet.MoreLines,
            .. sheet.Totals.Select(Row),
            sheet.Notes,
        ]);
        Missing.Text = sheet.Missing;
        Checks.Text = Join([.. comparison.Rows.Select(r => $"{r.Label}: {r.InData}. {r.Result}.")]);
        Notice.Text = comparison.Limit + " This does not say the invoice is genuine or valid.";
    }

    private static string Row(InvoiceRow row) => $"{row.Label}: {row.Value}";

    private static string Join(IEnumerable<string?> lines) =>
        string.Join(Environment.NewLine, lines.Where(l => !string.IsNullOrEmpty(l)));
}
