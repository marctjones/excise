namespace Excise.App.ViewModels;

/// <summary>What <see cref="RedactionAuditPaneViewModel"/> needs from the window's view-model.</summary>
internal interface IRedactionAuditHost
{
    /// <summary>Go to a 0-based page as a jump, so Go Back returns (#2314).</summary>
    void JumpToPage(int pageIndex);

    /// <summary>Moves with every edit, undo, redo and save, and not with marks for redaction.</summary>
    (int, int) ContentRevision { get; }

    /// <summary>The document has edits that its file does not. Marks for redaction are none.</summary>
    bool HasUnsavedEdits { get; }
}
