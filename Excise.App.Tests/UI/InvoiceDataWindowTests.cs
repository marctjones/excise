using System.Reactive.Linq;
using Avalonia.Controls;
using Avalonia.Threading;
using AwesomeAssertions;
using Excise.App.Models;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.App.Workspace;
using Excise.TestSupport;
using Xunit;
using Harness = Excise.App.Tests.UI.MultiDocumentSessionTests.Harness;

namespace Excise.App.Tests.UI;

/// <summary>The invoice window (#2762) belongs to one document, and never stays open over another one.</summary>
[Collection("AvaloniaTests")]
public sealed class InvoiceDataWindowTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("excise-invoice-window-");

    public void Dispose() => _directory.Delete(recursive: true);

    private string NewInvoice()
    {
        var path = Path.Combine(_directory.FullName, "invoice.pdf");
        File.WriteAllBytes(path, InvoiceFixtures.Pdf());
        return path;
    }

    private string NewLetter()
    {
        var path = Path.Combine(_directory.FullName, "letter.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(path, "A letter");
        return path;
    }

    private static async Task UntilAsync(Func<bool> condition, string what)
    {
        for (var i = 0; i < 500 && !condition(); i++)
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
            await Task.Delay(10);
        }
        condition().Should().BeTrue(what);
    }

    private static InvoiceDataWindow[] InvoiceWindows(Window owner) => [.. owner.OwnedWindows.OfType<InvoiceDataWindow>()];

    /// <summary>A window with the invoice open and its data shown.</summary>
    private async Task<(DocumentSession Session, Window Window)> ShowInvoiceAsync(Harness harness, DocumentOpenMode mode)
    {
        var session = harness.OpenWindow(mode);
        await harness.Workspace.OpenDocumentsAsync([NewInvoice()], session);
        session.ViewModel.Session.DocumentOpenMode = mode;
        await UntilAsync(() => session.ViewModel.AttachedInvoice.CanShow, "the file holds an invoice");
        await session.ViewModel.AttachedInvoice.ShowInvoiceDataCommand.Execute();
        InvoiceWindows(session.Window!).Length.Should().Be(1);
        return (session, session.Window!);
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ClosingTheDocument_ClosesItsInvoiceWindow()
    {
        using var harness = new Harness();
        var (session, window) = await ShowInvoiceAsync(harness, DocumentOpenMode.ReplaceCurrent);

        await session.ViewModel.CloseDocumentCommand.Execute();

        session.ViewModel.IsDocumentLoaded.Should().BeFalse();
        session.ViewModel.AttachedInvoice.CanShow.Should().BeFalse();
        InvoiceWindows(window).Length.Should().Be(0);
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task OpeningAnotherFileInItsPlace_ClosesTheInvoiceWindow()
    {
        using var harness = new Harness();
        var (session, window) = await ShowInvoiceAsync(harness, DocumentOpenMode.ReplaceCurrent);

        await session.ViewModel.LoadDocumentAsync(NewLetter());

        InvoiceWindows(window).Length.Should().Be(0);
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task OpeningAnotherFileInANewTab_ClosesTheInvoiceWindow_AndItCanBeShownAgain()
    {
        using var harness = new Harness();
        var (session, window) = await ShowInvoiceAsync(harness, DocumentOpenMode.NewTab);

        await harness.Workspace.OpenDocumentsAsync([NewLetter()], session);
        await UntilAsync(() => ((MainWindow)window).DataContext != session.ViewModel, "the letter is the shown tab");
        InvoiceWindows(window).Length.Should().Be(0);

        harness.Workspace.Activate(session);
        await session.ViewModel.AttachedInvoice.ShowInvoiceDataCommand.Execute();
        InvoiceWindows(window).Length.Should().Be(1);
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ClosingTheTab_ClosesItsInvoiceWindow()
    {
        using var harness = new Harness();
        var (session, window) = await ShowInvoiceAsync(harness, DocumentOpenMode.NewTab);
        await harness.Workspace.OpenDocumentsAsync([NewLetter()], session);
        harness.Workspace.Activate(session);
        if (InvoiceWindows(window).Length == 0)
            await session.ViewModel.AttachedInvoice.ShowInvoiceDataCommand.Execute();

        await session.ViewModel.CloseDocumentCommand.Execute();

        session.IsDisposed.Should().BeTrue();
        InvoiceWindows(window).Length.Should().Be(0);
    }
}
