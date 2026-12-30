using System.ComponentModel;
using Excise.Core.Document;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>The Redactions pane (#2962) on the main view-model: it lives in <see cref="RedactionAuditPaneViewModel"/>.</summary>
internal partial class MainWindowViewModel : IRedactionAuditHost
{
    /// <summary>The Redactions pane; XAML binds to it directly.</summary>
    public RedactionAuditPaneViewModel RedactionAudit { get; private set; }

    /// <summary>The chosen place in the pane for the viewer to mark, while the pane is open.</summary>
    internal PdfPageRect? MarkedRedactionAuditArea => Sidebar.IsRedactionAuditSidebarVisible ? RedactionAudit.SelectedArea : null;

    private void OnRedactionAuditPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RedactionAuditPaneViewModel.SelectedArea))
            this.RaisePropertyChanged(nameof(MarkedRedactionAuditArea));
    }

    private void TellTheChecks()
    {
        HiddenContent.DocumentMayHaveChanged();
        RedactionAudit.DocumentMayHaveChanged();
    }

    void IRedactionAuditHost.JumpToPage(int pageIndex) => Navigation.JumpTo(pageIndex);

    (int, int) IRedactionAuditHost.ContentRevision => (FileState.UnsavedEditCount, _history.Revision);

    bool IRedactionAuditHost.HasUnsavedEdits => FileState.UnsavedEditCount > 0 || FileState.AppliedRedactionsCount > 0;
}
