using System.Reactive;
using System;
using System.Linq;
using System.Threading.Tasks;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Interchange.Invoices;
using Excise.Objects;
using Microsoft.Extensions.Logging;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// Tools ▸ Invoice Data (#2762): looks for an attached invoice in the background when a file opens, shows it, and
/// closes its window when the document closes or is no longer the one shown.
/// </summary>
internal sealed class AttachedInvoiceActions : ViewModelBase
{
    private readonly ILogger _logger;
    private readonly PdfDocumentService _documentService;
    private readonly IDialogPresenter _dialogs;
    private readonly IDocumentWorkTracker _documentWork;
    private readonly Func<PdfDocument, InvoiceData?> _find;

    // Work that ends after its document closed, or after the user moved on, is dropped.
    private int _documentVersion;
    private int _showRequest;
    private bool _canShow;

    /// <param name="find">Looks for the invoice; a test replaces it.</param>
    public AttachedInvoiceActions(
        ILogger logger,
        PdfDocumentService documentService,
        IDialogPresenter dialogs,
        IDocumentWorkTracker documentWork,
        DocumentLifecycle lifecycle,
        Func<PdfDocument, InvoiceData?>? find = null)
    {
        _logger = logger;
        _documentService = documentService;
        _dialogs = dialogs;
        _documentWork = documentWork;
        _find = find ?? InvoiceReader.Find;
        lifecycle.Closing += (_, _) =>
        {
            _documentVersion++;
            CanShow = false;
            CloseWindow();
        };
        ShowInvoiceDataCommand = ReactiveCommand.CreateFromTask(ShowAsync);
    }

    /// <summary>#2762 — Tools ▸ Invoice Data.</summary>
    public ReactiveCommand<Unit, Unit> ShowInvoiceDataCommand { get; }

    /// <summary>The open file holds invoice data. False until the search has found it.</summary>
    public bool CanShow
    {
        get => _canShow;
        private set => this.RaiseAndSetIfChanged(ref _canShow, value);
    }

    /// <summary>Looks for an invoice in the file that was just opened.</summary>
    internal async Task SearchAsync()
    {
        if (_documentService.GetCurrentDocument() is not { } document)
            return;
        var version = _documentVersion;
        var found = await FindAsync(document) != null;
        if (version == _documentVersion)
            CanShow = found;
    }

    /// <summary>Shows the attached invoice, or closes its window so the page is in front again.</summary>
    internal async Task ShowAsync()
    {
        if (_dialogs.TryCloseInvoiceData() || !CanShow || _documentService.GetCurrentDocument() is not { } document)
            return;

        var request = ++_showRequest;
        // Looked for again, because the attachments may have been removed since the file opened.
        if (await FindAsync(document) is not { } invoice)
            return;

        InvoiceReport report;
        // Reading the text of a long document takes a while.
        using (_documentWork.BeginWork(document))
            report = await Task.Run(() => new InvoiceReport(invoice, InvoicePageComparison.Compare(invoice,
                [.. Enumerable.Range(1, document.PageCount).Select(number => PageTextStore.Get(document.GetPage(number)).Text)])));
        if (request == _showRequest && ReferenceEquals(_documentService.GetCurrentDocument(), document))
            _dialogs.ShowInvoiceData(report);
    }

    /// <summary>Closes the invoice window, also one that is still being prepared.</summary>
    internal void CloseWindow()
    {
        _showRequest++;
        _dialogs.TryCloseInvoiceData();
    }

    /// <summary>Off the UI thread. A file that can't be read holds no invoice, and must never stop a document opening.</summary>
    private async Task<InvoiceData?> FindAsync(PdfDocument document)
    {
        using var work = _documentWork.BeginWork(document);
        try
        {
            return await Task.Run(() => _find(document));
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            _logger.LogWarning(ex, "Reading the invoice data failed");
            return null;
        }
    }
}
