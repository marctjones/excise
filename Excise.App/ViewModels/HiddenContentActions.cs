namespace Excise.App.ViewModels;

/// <summary>Tools ▸ Audit ▸ Review Hidden Content.</summary>
internal sealed class HiddenContentActions
{
    private readonly OpenDocument _document;
    private readonly SidebarActions _sidebar;
    private readonly HiddenContentPaneViewModel _pane;

    internal HiddenContentActions(
        OpenDocument document,
        SidebarActions sidebar,
        HiddenContentPaneViewModel pane)
    {
        _document = document;
        _sidebar = sidebar;
        _pane = pane;
    }

    /// <summary>Tools ▸ Audit ▸ Review Hidden Content: open the pane, and check the document unless its list still holds.</summary>
    internal void ReviewHiddenContent()
    {
        if (!_document.IsLoaded)
            return;
        _sidebar.SetSidebarPaneShown(SidebarPane.HiddenContent, true);
        if (!_pane.HasResult || _pane.IsOutOfDate)
            _ = _pane.CheckAsync();
    }
}
