using System.Collections.Generic;
using System.Threading.Tasks;
using Excise.Core.Document;
using Excise.Objects.Encryption;

namespace Excise.App.ViewModels;

/// <summary>
/// What <see cref="FormFieldActions"/> needs from the window's view-model: the open document and
/// page, the /P gate, telling the Save button and status bar that the document became dirty,
/// rebuilding the view after an undo or redo, and the save steps a flattened copy shares with
/// every other save.
/// </summary>
internal interface IFormFieldHost : IOperationStatus
{
    /// <summary>Done when no save or import works on the document.</summary>
    Task DocumentReadyAsync();

    PdfDocument? PdfCoreDocument { get; }

    /// <summary>The 0-based page shown.</summary>
    int CurrentPageIndex { get; }

    /// <summary>Go to a 0-based page, as a jump Go Back returns from.</summary>
    void JumpToPage(int pageIndex);

    /// <summary>Path of the open document; empty when there is none.</summary>
    string CurrentFilePath { get; }

    /// <summary>The /P gate (#642). Returns false, and tells the user, when the action is refused.</summary>
    bool EnsureDocumentPermission(DocumentAction action, string actionDescription);

    /// <summary>Why a signature keeps the field from being filled (#2593); null when none does.</summary>
    string? RefusalToFill(PdfField field);

    /// <summary>Raise SaveButtonText and StatusBarText after the edit count changed.</summary>
    void RaiseDirtyStateChanged();

    /// <summary>
    /// Fields changed and the viewer shows it already: tell what is made from the document
    /// (<see cref="OpenDocument.ReportChange"/>). <paramref name="pages"/> are the page numbers, or null when not known.
    /// </summary>
    void ReportFieldsChanged(IReadOnlyCollection<int>? pages);

    /// <summary>Draw every page again, keeping the reading position, after a change that was reported.</summary>
    Task RedrawPagesAsync();

    /// <summary>Rebuild the viewer after fields were added or removed, keeping the reading position, and report that.</summary>
    Task RefreshKeepingReadingPositionAsync();

    /// <summary>
    /// The same, and the page content changed too, so every rendered page is drawn again (#2030: an
    /// XFA fill lays the form out again in place).
    /// </summary>
    Task RefreshAfterContentChangeAsync();

    /// <summary>A dynamic XFA form was laid out again (#2689): its notice says whether its calculations worked.</summary>
    void RefreshXfaWarnings();

    /// <summary>There is a form or a signature picture to fix in place (#2589).</summary>
    bool CanSaveFlattenedCopy { get; }

    /// <summary>
    /// Open a file a command just wrote (#2603), where Preferences says documents open, asking first
    /// when that would replace unsaved changes.
    /// </summary>
    Task OpenSavedFileAsync(string path);

    /// <summary>Tell the user the save removed a certification (#2024).</summary>
    void ReportCertificationRemovals(IReadOnlyList<string>? removals);
}
