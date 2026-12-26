using Excise.Core.Document;

namespace Excise.App.ViewModels;

/// <summary>Tools ▸ Invoice Data and Tools ▸ Audit ▸ Review Hidden Content.</summary>
internal sealed class HiddenContentActions
{
    private readonly MainWindowViewModel _vm;

    internal HiddenContentActions(MainWindowViewModel vm) => _vm = vm;

    /// <summary>Tools ▸ Invoice Data: show the attached invoice, or close it so the page is in front again (#2762).</summary>
    internal void ShowInvoiceData()
    {
        if (_vm._dialogs.TryCloseInvoiceData())
            return;

        if (_vm._documentService.GetCurrentDocument() is not { } document
            || FacturXInvoice.TryRead(document) is not { } report)
            return;

        _vm._dialogs.ShowInvoiceData(report);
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
