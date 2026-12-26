using Avalonia.Controls;
using Excise.Core.Document;

namespace Excise.App.Views;

/// <summary>Tools ▸ Invoice Data (#2762): the XML of a Factur-X or ZUGFeRD invoice, and how the page compares.</summary>
internal partial class InvoiceDataWindow : Window
{
    public InvoiceDataWindow()
    {
        InitializeComponent();
    }

    internal void Show(FacturXReport report)
    {
        FileName.Text = report.FileName;
        Fields.Text = string.Join(Environment.NewLine, report.Fields.Select(f => $"{f.Label}: {f.Value}"));
        Missing.Text = report.MissingFromData.Count == 0
            ? ""
            : "Not in the invoice data: " + string.Join(", ", report.MissingFromData);
        Checks.Text = report.Checks.Count == 0
            ? ""
            : string.Join(Environment.NewLine, report.Checks.Select(c => $"{c.Label}: {c.Result}"));
        Notice.Text = report.Notice;
    }
}
