using ReactiveUI;
using System;
using System.Reactive;
namespace Excise.App.ViewModels;

/// <summary>Tools ▸ Audit ▸ Review Hidden Content and Review Redactions.</summary>
internal sealed class HiddenContentActions
{
    private readonly OpenDocument _document;
    private readonly SidebarActions _sidebar;
    private readonly HiddenContentPaneViewModel _pane;
    private readonly RedactionAuditPaneViewModel _redactions;

    internal HiddenContentActions(
        OpenDocument document,
        SidebarActions sidebar,
        HiddenContentPaneViewModel pane,
        RedactionAuditPaneViewModel redactions)
    {
        _document = document;
        _sidebar = sidebar;
        _pane = pane;
        _redactions = redactions;
        ReviewHiddenContentCommand = ReactiveCommand.Create(ReviewHiddenContent);
        ReviewRedactionsCommand = ReactiveCommand.Create(ReviewRedactions);
    }

    /// <summary>#2687 — Tools ▸ Audit ▸ Review Hidden Content.</summary>
    public ReactiveCommand<Unit, Unit> ReviewHiddenContentCommand { get; }

    /// <summary>#2962 — Tools ▸ Audit ▸ Review Redactions.</summary>
    public ReactiveCommand<Unit, Unit> ReviewRedactionsCommand { get; }

    /// <summary>Tools ▸ Audit ▸ Review Hidden Content: open the pane, and check the document unless its list still holds.</summary>
    internal void ReviewHiddenContent()
    {
        if (!_document.IsLoaded)
            return;
        _sidebar.SetSidebarPaneShown(SidebarPane.HiddenContent, true);
        if (!_pane.HasResult || _pane.IsOutOfDate)
            _ = _pane.CheckAsync();
    }

    /// <summary>Tools ▸ Audit ▸ Review Redactions: open the pane, and check the document unless its list still holds.</summary>
    private void ReviewRedactions()
    {
        if (!_document.IsLoaded)
            return;
        _sidebar.SetSidebarPaneShown(SidebarPane.RedactionAudit, true);
        if (!_redactions.HasResult || _redactions.IsOutOfDate)
            _ = _redactions.CheckAsync();
    }
}
