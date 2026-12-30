using System.Threading.Tasks;
using Excise.Objects.Encryption;

namespace Excise.App.ViewModels;

/// <summary>
/// What <see cref="DocumentAttachmentsViewModel"/> needs from the window's view-model: page
/// navigation for a row that belongs to a page, the /P gate, the shared folder picker, and
/// telling the Save button and status bar that the document became dirty.
/// </summary>
internal interface IDocumentAttachmentsHost
{
    /// <summary>The 0-based page shown; selecting a page attachment sets it.</summary>
    int CurrentPageIndex { get; set; }

    /// <summary>The /P gate (#642). Returns false, and tells the user, when the action is refused.</summary>
    bool EnsureDocumentPermission(DocumentAction action, string actionDescription);

    /// <summary>The folder picker; null when the user cancels.</summary>
    Task<string?> PickFolderAsync(string title);

    /// <summary>The sidebar is showing the Attachments pane (#2452).</summary>
    bool IsAttachmentsPaneShown { get; }

    /// <summary>Open the sidebar on the Attachments pane.</summary>
    void ShowAttachmentsPane();

    /// <summary>Attachments left the document or came back, the ones on pages among them: report it (<see cref="OpenDocument.ReportChange"/>).</summary>
    void ReportAttachmentsChanged();

    /// <summary>Raise SaveButtonText and StatusBarText after the edit count changed.</summary>
    void RaiseDirtyStateChanged();
}
