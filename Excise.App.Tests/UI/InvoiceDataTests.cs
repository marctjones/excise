using System;
using System.IO;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using AwesomeAssertions;
using Excise.App.Models;
using Excise.App.Views;
using Excise.App.ViewModels;
using Excise.Core.Document;
using Excise.Interchange.Invoices;
using Excise.TestSupport;
using Excise.App.Services.Host;
using Excise.App.Tests.Utilities;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>#2762: the window of Tools ▸ Invoice Data says what the data holds and where the page differs.</summary>
[Collection("AvaloniaTests")]
public sealed class InvoiceDataTests
{
    private static (string Fields, string Checks, string Notice) Show(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        var invoice = InvoiceReader.Find(document)!;
        var window = new InvoiceDataWindow();
        window.Show(new InvoiceReport(invoice, InvoicePageComparison.Compare(invoice, [document.GetPage(1).Text])));
        string Text(string name) => window.FindControl<TextBlock>(name)!.Text ?? "";
        return (Text("Fields"), Text("Checks"), Text("Notice"));
    }

    [FixedAvaloniaFact]
    public void AGermanPageWithTheSameValues_ShowsNoDifference()
    {
        var (fields, checks, notice) = Show(InvoiceFixtures.Pdf());

        fields.Should().Contain("Muster Tischlerei GmbH").And.Contain("Werkbank Eiche").And.Contain("Beispiel AG");
        checks.Split(Environment.NewLine).Should().HaveCount(6).And.OnlyContain(line => line.EndsWith("Also on the page."));
        notice.Should().Contain("was not compared").And.EndWith("This does not say the invoice is genuine or valid.");
    }

    [FixedAvaloniaFact]
    public void AnotherTotal_SaysWhatThePageShows() =>
        Show(InvoiceFixtures.Pdf(InvoiceFixtures.Xml(total: "2469.13"))).Checks.Should().Contain("The page shows 1.469,13.");

    [FixedAvaloniaFact]
    public void APageWithoutText_IsSaidNotToBeCompared()
    {
        var (_, checks, notice) = Show(InvoiceFixtures.Pdf(page: []));

        checks.Should().BeEmpty();
        notice.Should().Contain("Excise can't compare them");
    }

    [FixedAvaloniaFact]
    public async Task TheMenuCommand_ShowsTheInvoiceOfTheOpenFile_AndIsOffWithoutOne()
    {
        var directory = Directory.CreateTempSubdirectory("excise-invoice-");
        try
        {
            var invoice = Path.Combine(directory.FullName, "invoice.pdf");
            await File.WriteAllBytesAsync(invoice, InvoiceFixtures.Pdf(), TestContext.Current.CancellationToken);
            var plain = Path.Combine(directory.FullName, "plain.pdf");
            TestPdfGenerator.CreateSimpleTextPdf(plain, "A letter");
            var dialogs = new Presenter();
            var vm = MainWindowViewModelTestFactory.Create(dialogPresenter: dialogs, thumbnailPrewarmEnabled: false);

            await vm.LoadDocumentAsync(invoice);
            for (var i = 0; i < 500 && !vm.AttachedInvoice.CanShow; i++)
                await Task.Delay(10, TestContext.Current.CancellationToken);
            vm.AttachedInvoice.CanShow.Should().BeTrue();
            await vm.AttachedInvoice.ShowInvoiceDataCommand.Execute();
            dialogs.Report!.Comparison.Rows.Should().NotBeEmpty().And.OnlyContain(row => !row.IsDifferent);

            await vm.LoadDocumentAsync(plain);
            await vm.AttachedInvoice.SearchAsync();
            vm.AttachedInvoice.CanShow.Should().BeFalse();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private sealed class Presenter : IDialogPresenter
    {
        public InvoiceReport? Report { get; private set; }

        public bool HasOwner => true;

        public Task ShowDialogAsync(object dialogViewModel) => Task.CompletedTask;

        public void ShowAbout() { }

        public void ShowKeyboardShortcuts(KeyboardShortcutSheet sheet) { }

        public void ShowUserGuide(UserGuide guide) { }

        public bool TryCloseInvoiceData() => false;

        public void ShowInvoiceData(InvoiceReport report) => Report = report;
    }
}
