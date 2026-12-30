using System.ComponentModel;
using System.Threading.Tasks;
using ReactiveUI;
using Excise.Objects.Encryption;

namespace Excise.App.ViewModels;

/// <summary>
/// What the Attachments pane (#1414 / #1563), <see cref="DocumentAttachmentsViewModel"/>, needs from the window.
/// </summary>
internal partial class MainWindowViewModel : IDocumentAttachmentsHost
{
    /// <summary>The Attachments pane; XAML binds to it directly.</summary>
    public DocumentAttachmentsViewModel AttachmentsPane { get; private set; }

    /// <summary>
    /// #2493: the open document has a signed signature field, so Check Certificate Signatures has
    /// something to check; the command is disabled otherwise instead of opening an alert to say
    /// there is nothing. Raised with <see cref="IsDocumentLoaded"/>.
    /// </summary>
    public bool HasSignatures => _documentService.HasSignatures;

    bool IDocumentAttachmentsHost.EnsureDocumentPermission(DocumentAction action, string actionDescription) =>
        EnsureDocumentPermission(action, actionDescription);

    Task<string?> IDocumentAttachmentsHost.PickFolderAsync(string title) => FilePicker.PickFolderAsync(title);

    bool IDocumentAttachmentsHost.IsAttachmentsPaneShown => IsAttachmentsSidebarVisible;

    void IDocumentAttachmentsHost.ShowAttachmentsPane() => IsAttachmentsSidebarVisible = true;

    void IDocumentAttachmentsHost.ReportAttachmentsChanged() => Document.ReportChange(DocumentChangeKinds.Comments);

    void IDocumentAttachmentsHost.RaiseDirtyStateChanged()
    {
        this.RaisePropertyChanged(nameof(SaveButtonText));
        this.RaisePropertyChanged(nameof(StatusBarText));
    }

    /// <summary>The sidebar offers Attachments only while the document has some (#2452).</summary>
    private void OnAttachmentsPanePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DocumentAttachmentsViewModel.HasAttachments))
            Sidebar.RaiseSidebarChanged();
    }
}
