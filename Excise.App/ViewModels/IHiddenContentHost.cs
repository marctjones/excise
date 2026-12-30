using System.Collections.Generic;
using System.Threading.Tasks;
using Excise.Core.Document;
using Excise.Objects.Encryption;

namespace Excise.App.ViewModels;

/// <summary>What <see cref="HiddenContentPaneViewModel"/> needs from the window's view-model.</summary>
internal interface IHiddenContentHost
{
    /// <summary>Go to a 0-based page as a jump, so Go Back returns (#2314).</summary>
    void JumpToPage(int pageIndex);

    /// <summary>The /P gate (#642). Returns false, and tells the user, when the action is refused.</summary>
    bool EnsureDocumentPermission(DocumentAction action, string actionDescription);

    /// <summary>
    /// Mark places for redaction, each with the text there. Returns how many are new, or null when marks are
    /// refused because redactions are being applied; the user has then been told.
    /// </summary>
    int? MarkForRedaction(IReadOnlyList<(PdfPageRect Area, string Text)> places);

    /// <summary>Moves with every edit, undo, redo and save, and not with marks for redaction.</summary>
    (int, int) ContentRevision { get; }

    /// <summary>Open a file that was saved, from the message about it.</summary>
    Task OpenSavedFileAsync(string path);
}
