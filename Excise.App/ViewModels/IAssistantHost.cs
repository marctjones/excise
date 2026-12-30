using Excise.Objects.Encryption;

namespace Excise.App.ViewModels;

/// <summary>What <see cref="AssistantPaneViewModel"/> needs from the window's view-model.</summary>
internal interface IAssistantHost
{
    /// <summary>The /P gate (#642). Returns false, and tells the user, when the action is refused.</summary>
    bool EnsureDocumentPermission(DocumentAction action, string actionDescription);

    /// <summary>Moves with every edit, undo, redo and save.</summary>
    (int, int) ContentRevision { get; }

    /// <summary>Something is marked for redaction and still in the document.</summary>
    bool HasPendingRedactions { get; }

    /// <summary>Open Preferences at the assistant's settings.</summary>
    void ShowAssistantPreferences();
}
