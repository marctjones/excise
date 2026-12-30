using AwesomeAssertions;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.App.ViewModels;
using Excise.Core.Document;
using Excise.Interchange.Invoices;
using Excise.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>#2762: the search for an invoice runs in the background, and its result belongs to one document.</summary>
public sealed class AttachedInvoiceActionsTests : IDisposable
{
    private readonly string _path = Path.GetTempFileName();
    private readonly PdfDocumentService _documents = new(NullLogger<PdfDocumentService>.Instance);
    private readonly DocumentLifecycle _lifecycle = new();
    private readonly Presenter _dialogs = new();
    private readonly ManualResetEventSlim _mayFinish = new();

    public AttachedInvoiceActionsTests()
    {
        File.WriteAllBytes(_path, InvoiceFixtures.Pdf());
        _documents.LoadDocument(_path);
    }

    public void Dispose()
    {
        _mayFinish.Set();
        _documents.CloseDocument();
        File.Delete(_path);
        _mayFinish.Dispose();
    }

    private AttachedInvoiceActions Create(Func<PdfDocument, InvoiceData?>? find = null) => new(
        NullLogger.Instance, _documents, _dialogs, new ReleasedMemoryReclaimer(collect: static _ => { }), _lifecycle, find);

    private InvoiceData? FindWhenAllowed(PdfDocument document)
    {
        _mayFinish.Wait(TimeSpan.FromSeconds(30)).Should().BeTrue("the caller must not wait for the search");
        return InvoiceReader.Find(document);
    }

    [Fact]
    public async Task TheSearch_DoesNotHoldUpItsCaller()
    {
        var invoice = Create(FindWhenAllowed);

        var search = invoice.SearchAsync();

        search.IsCompleted.Should().BeFalse();
        invoice.CanShow.Should().BeFalse("nothing is found yet");
        _mayFinish.Set();
        await search;
        invoice.CanShow.Should().BeTrue();
    }

    [Fact]
    public async Task AnInvoiceFoundAfterItsDocumentClosed_IsNotOffered()
    {
        var invoice = Create(FindWhenAllowed);
        var search = invoice.SearchAsync();

        _lifecycle.RaiseClosing();
        _mayFinish.Set();
        await search;

        invoice.CanShow.Should().BeFalse();
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public async Task AWindowStillBeingPrepared_IsNotShownOnceItsDocumentIsOutOfSight(bool leaves, int shown)
    {
        _mayFinish.Set();
        var invoice = Create(FindWhenAllowed);
        await invoice.SearchAsync();
        _mayFinish.Reset();

        var show = invoice.ShowAsync();
        if (leaves)
            invoice.CloseWindow();
        _mayFinish.Set();
        await show;

        _dialogs.Shown.Should().Be(shown);
    }

    [Fact]
    public async Task ASearchThatFails_FindsNothing()
    {
        var invoice = Create(_ => throw new InvalidOperationException("broken attachment"));

        await invoice.SearchAsync();

        invoice.CanShow.Should().BeFalse();
    }

    private sealed class Presenter : IDialogPresenter
    {
        public int Shown { get; private set; }

        public bool HasOwner => true;

        public Task ShowDialogAsync(object dialogViewModel) => Task.CompletedTask;

        public void ShowAbout() { }

        public void ShowKeyboardShortcuts(KeyboardShortcutSheet sheet) { }

        public void ShowUserGuide(UserGuide guide) { }

        public bool TryCloseInvoiceData() => false;

        public void ShowInvoiceData(InvoiceReport report) => Shown++;
    }
}
