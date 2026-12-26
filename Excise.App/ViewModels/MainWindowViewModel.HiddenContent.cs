using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Excise.App.Models;
using Excise.App.Services;
using Excise.Core;
using Excise.Core.Document;
using Excise.Core.Encryption;
using Excise.Core.Invoices;
using Microsoft.Extensions.Logging;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The Hidden Content pane (#2687) on the main view-model: it lives in <see cref="HiddenContentPaneViewModel"/>.
/// </summary>
internal partial class MainWindowViewModel : IHiddenContentHost
{
    /// <summary>The Hidden Content pane; XAML binds to it directly.</summary>
    public HiddenContentPaneViewModel HiddenContent { get; private set; }

    /// <summary>The chosen place in the pane for the viewer to mark, while the pane is open.</summary>
    internal PdfPageRect? MarkedHiddenContentArea => IsHiddenContentSidebarVisible ? HiddenContent.SelectedArea : null;

    /// <summary>Tools ▸ Invoice Data: show the attached invoice, or close it so the page is in front again (#2762).</summary>
    private async Task ShowInvoiceDataAsync()
    {
        if (_dialogs.TryCloseInvoiceData())
            return;

        if (_documentService.GetCurrentDocument() is not { } document || FindInvoice() is not { } invoice)
            return;

        InvoiceReport report;
        // Reading the text of a long document takes a while.
        using (DocumentWork.BeginWork(document))
            report = await Task.Run(() => new InvoiceReport(invoice, InvoicePageComparison.Compare(invoice,
                [.. Enumerable.Range(1, document.PageCount).Select(number => PageWordStore.Get(document.GetPage(number)).Text)])));
        if (ReferenceEquals(_documentService.GetCurrentDocument(), document))
            _dialogs.ShowInvoiceData(report);
    }

    /// <summary>The invoice data attached to the open file. Looking for it must never stop a document opening.</summary>
    private InvoiceData? FindInvoice()
    {
        try
        {
            return _documentService.GetCurrentDocument() is { } document ? InvoiceReader.Find(document) : null;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            _logger.LogWarning(ex, "Reading the invoice data failed");
            return null;
        }
    }

    /// <summary>Tools ▸ Audit ▸ Review Hidden Content: open the pane, and check the document unless its list still holds.</summary>
    private void ReviewHiddenContent()
    {
        if (!IsDocumentLoaded)
            return;
        SetSidebarPaneShown(SidebarPane.HiddenContent, true);
        if (!HiddenContent.HasResult || HiddenContent.IsOutOfDate)
            _ = HiddenContent.CheckAsync();
    }

    private void OnHiddenContentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(HiddenContentPaneViewModel.SelectedArea))
            this.RaisePropertyChanged(nameof(MarkedHiddenContentArea));
    }

    void IHiddenContentHost.JumpToPage(int pageIndex) => Navigation.JumpTo(pageIndex);

    bool IHiddenContentHost.EnsureDocumentPermission(DocumentAction action, string actionDescription) =>
        EnsureDocumentPermission(action, actionDescription);

    (int, int) IHiddenContentHost.ContentRevision => (FileState.UnsavedEditCount, _history.Revision);

    int? IHiddenContentHost.MarkForRedaction(IReadOnlyList<(PdfPageRect Area, string Text)> places)
    {
        if (RejectEditWhileApplyingRedactions())
            return null;
        return RedactionWorkflow.MarkAreas(places);
    }
}
