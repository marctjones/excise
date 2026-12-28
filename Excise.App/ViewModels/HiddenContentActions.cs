using System;
using System.Linq;
using System.Threading.Tasks;
using Excise.App.Models;
using Excise.App.Services;
using Excise.Core;
using Excise.Core.Document;
using Excise.Core.Invoices;
using Microsoft.Extensions.Logging;

namespace Excise.App.ViewModels;

/// <summary>Tools ▸ Invoice Data and Tools ▸ Audit ▸ Review Hidden Content.</summary>
internal sealed class HiddenContentActions
{
    private readonly MainWindowViewModel _vm;

    internal HiddenContentActions(MainWindowViewModel vm) => _vm = vm;

    /// <summary>Tools ▸ Invoice Data: show the attached invoice, or close it so the page is in front again (#2762).</summary>
    internal async Task ShowInvoiceDataAsync()
    {
        if (_vm._dialogs.TryCloseInvoiceData())
            return;

        if (_vm._documentService.GetCurrentDocument() is not { } document || FindInvoice() is not { } invoice)
            return;

        InvoiceReport report;
        // Reading the text of a long document takes a while.
        using (_vm.DocumentWork.BeginWork(document))
            report = await Task.Run(() => new InvoiceReport(invoice, InvoicePageComparison.Compare(invoice,
                [.. Enumerable.Range(1, document.PageCount).Select(number => PageWordStore.Get(document.GetPage(number)).Text)])));
        if (ReferenceEquals(_vm._documentService.GetCurrentDocument(), document))
            _vm._dialogs.ShowInvoiceData(report);
    }

    /// <summary>The invoice data attached to the open file. Looking for it must never stop a document opening.</summary>
    internal InvoiceData? FindInvoice()
    {
        try
        {
            return _vm._documentService.GetCurrentDocument() is { } document ? InvoiceReader.Find(document) : null;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            _vm._logger.LogWarning(ex, "Reading the invoice data failed");
            return null;
        }
    }

    /// <summary>Tools ▸ Audit ▸ Review Hidden Content: open the pane, and check the document unless its list still holds.</summary>
    internal void ReviewHiddenContent()
    {
        if (!_vm.IsDocumentLoaded)
            return;
        _vm.SetSidebarPaneShown(SidebarPane.HiddenContent, true);
        if (!_vm.HiddenContent.HasResult || _vm.HiddenContent.IsOutOfDate)
            _ = _vm.HiddenContent.CheckAsync();
    }
}
