using System.Collections.Generic;
using System.Threading.Tasks;
using Excise.Core.Encryption;

namespace Excise.App.ViewModels;

/// <summary>
/// What <see cref="PageOrganizationViewModel"/> needs from the window's view-model: the page
/// shown and the page a command acts on, the page selection, the /P gate, the file pickers, and
/// the bookkeeping every page change shares (the change counters, pending redaction marks, the
/// reading position and the rebuilt view) (#2381).
/// </summary>
internal interface IPageOrganizationHost
{
    /// <summary>The 0-based page shown.</summary>
    int CurrentPageIndex { get; set; }

    int TotalPages { get; }

    /// <summary>Whether the open document has an Outline, so Split can offer to split at its entries.</summary>
    bool HasOutline { get; }

    /// <summary>The page a page command acts on: the one filling the viewport (#1650).</summary>
    int CommandTargetPageIndex { get; }

    /// <summary>The 1-based page number shown to the user.</summary>
    int DisplayPageNumber { get; }

    /// <summary>The open document's file name; empty when it has none.</summary>
    string DocumentName { get; }

    bool IgnoreDocumentPermissions { get; }

    /// <summary>The /P gate (#642). Returns false, and tells the user, when the action is refused.</summary>
    bool EnsureDocumentPermission(DocumentAction action, string actionDescription);

    /// <summary>
    /// Renumber Go Back / Go Forward with <paramref name="map"/> and keep the history through the
    /// reload that follows a page move, until the returned scope ends (#2388). Without it the
    /// reload clears the history.
    /// </summary>
    IDisposable KeepNavigationHistory(Func<int, int> map);

    /// <summary>Snapshot the reading position before the page count or order changes (#846).</summary>
    void RequestPreserveReadingPosition();

    /// <summary>Rebuild the viewer document and thumbnails after the document changed.</summary>
    Task RefreshAfterDocumentMutationAsync();

    /// <summary>
    /// Count a page change: the edit counters, the Save button and the status bar.
    /// <paramref name="direction"/> is -1 when an undo takes the change back, so undoing every
    /// edit leaves nothing unsaved (#2437).
    /// </summary>
    void MarkPageOrganizationChanged(bool removedPage = false, int removedPageCount = 1, int direction = 1);

    /// <summary>Fix pending redaction marks on a page to its current geometry before it rotates or is cropped.</summary>
    void FreezePendingMarksOnPage(int pageIndex);

    void RefreshAnnotationInventory();

    void RaiseTotalPagesChanged();

    /// <summary>Pick files whose pages can be used: PDFs and images (#2375).</summary>
    Task<IReadOnlyList<string>> PickPageFilesAsync(string title, bool allowMultiple);

    /// <remarks>Never the open document's own file, nor one of <paramref name="sources"/> (#2617).</remarks>
    Task<string?> PickSavePdfPathAsync(string title, string suggestedName, IReadOnlyList<string>? sources = null);

    Task<string?> PickFolderAsync(string title);

    /// <summary>
    /// Show a dialog view-model (Insert Pages, Combine Files) modally and wait for it to close.
    /// False when there is no window to show it over, so the dialog was not shown.
    /// </summary>
    Task<bool> ShowDialogAsync(object dialogViewModel);

    /// <summary>The open document's file path; empty when it has none.</summary>
    string CurrentFilePath { get; }

    /// <summary>The open document has edits its file does not hold yet.</summary>
    bool HasUnsavedChanges { get; }

    /// <summary>The 0-based indices of the pages selected in the thumbnails, ascending.</summary>
    IReadOnlyList<int> GetSelectedPageIndices();

    void RestoreSelectedPages(IEnumerable<int> pageIndices);

    /// <summary>
    /// Open a file a command just wrote (#2603), where Preferences says documents open, asking first
    /// when that would replace unsaved changes.
    /// </summary>
    Task OpenSavedFileAsync(string path);
}
