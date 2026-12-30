using Excise.Objects.Encryption;

namespace Excise.App.ViewModels;

/// <summary>
/// What <see cref="TypewriterActions"/> needs from the window's view-model: whether a document is
/// on screen, the page shown, the guards an edit passes (the /P gate, no edits while redactions
/// apply), and a callback when the count of pending edits changed (#2381).
/// </summary>
internal interface ITypewriterHost
{
    /// <summary>Whether the viewer holds a document.</summary>
    bool HasViewerDocument { get; }

    /// <summary>The 1-based page shown.</summary>
    int CurrentPage { get; }

    /// <summary>The 0-based page shown.</summary>
    int CurrentPageIndex { get; set; }

    int TotalPages { get; }

    /// <summary>True, and tells the user, while redactions are being applied (#2385).</summary>
    bool RejectEditWhileApplyingRedactions();

    /// <summary>The /P gate (#642). Returns false, and tells the user, when the action is refused.</summary>
    bool EnsureDocumentPermission(DocumentAction action, string actionDescription);

    /// <summary>The pending-edit count changed: refresh the Save button and the status bar.</summary>
    void OnTypewriterEditStateChanged();

    /// <summary>The boxes of typed text changed: refresh what Find shows.</summary>
    void OnTypedTextChanged();
}
