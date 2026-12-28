namespace Excise.App.ViewModels;

/// <summary>Tools ▸ Audit ▸ Review Hidden Content.</summary>
internal sealed class HiddenContentActions
{
    private readonly MainWindowViewModel _vm;

    internal HiddenContentActions(MainWindowViewModel vm) => _vm = vm;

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
