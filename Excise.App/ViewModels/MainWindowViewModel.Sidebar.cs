using System.ComponentModel;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>The panes the one left sidebar can show, one at a time (#2452).</summary>
internal enum SidebarPane
{
    Thumbnails,
    Outline,
    Bookmarks,
    Comments,
    Attachments,
    CopyHistory,
    HiddenContent,
    RedactionAudit,
    Assistant,
}

/// <summary>
/// The left sidebar (#2452). The job lives on <see cref="SidebarActions"/>, which the views bind to directly.
/// </summary>
internal partial class MainWindowViewModel
{
    public SidebarActions Sidebar { get; private set; } = null!;

    private void RaiseSidebarWithDocumentState(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IsDocumentLoaded))
        {
            Sidebar.RaiseSidebarChanged();
            this.RaisePropertyChanged(nameof(IsSelectTextToolSelected));
            this.RaisePropertyChanged(nameof(HasSignatures));
        }
    }

    /// <summary>What depends on the pane shown.</summary>
    private void OnSidebarPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SidebarActions.IsCommentsSidebarVisible))
            this.RaisePropertyChanged(nameof(MarkedCommentArea));
        else if (e.PropertyName == nameof(SidebarActions.IsRedactionAuditSidebarVisible))
            this.RaisePropertyChanged(nameof(MarkedRedactionAuditArea));
        else if (e.PropertyName == nameof(SidebarActions.IsHiddenContentSidebarVisible))
        {
            this.RaisePropertyChanged(nameof(MarkedHiddenContentArea));
            AttachmentsPane.RaiseNoticeMessage();
        }
    }
}
