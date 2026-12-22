using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Excise.App.ViewModels;

/// <summary>
/// #1002 — drag-and-drop a PDF onto the window to open it.
/// </summary>
/// <remarks>
/// This was not an untested workflow, it was a missing one: there were zero
/// references to <c>DragEventArgs</c>, <c>DragDrop</c> or <c>AllowDrop</c>
/// anywhere in <c>Excise.App</c> or <c>Excise.Avalonia</c>, so nothing would
/// have happened had a user dropped a file on the window.
/// </remarks>
internal partial class MainWindowViewModel
{
    /// <summary>
    /// Open the PDFs of an OS drag-and-drop payload: every one in a workspace, else the first.
    /// </summary>
    /// <param name="pdfPaths">
    /// The payload's local, existing PDFs and pictures (#2380) in payload order, without duplicates, as
    /// <see cref="Services.DroppedPdfResolver.ResolvePageFiles"/> returns them. The view resolves
    /// the platform's storage items, so this view-model sees only paths (#2150).
    /// </param>
    /// <param name="droppedItemCount">How many items the payload carried, PDFs or not, for the log.</param>
    /// <returns>
    /// <c>true</c> when a document was opened. <c>false</c> when the drop
    /// carried no local, existing PDF, or when the user declined to abandon
    /// unsaved changes.
    /// </returns>
    /// <remarks>
    /// The decision (which file, whether to replace the open document, what to
    /// do about unsaved edits) is here so the drop handler in code-behind stays
    /// a short adapter from <c>DragEventArgs</c> to this call.
    /// </remarks>
    public async Task<bool> OpenDroppedFilesAsync(IReadOnlyList<string> pdfPaths, int droppedItemCount)
    {
        if (pdfPaths.Any(Services.DraggedPages.IsOne))
        {
            OperationStatus = "Drop pages on the thumbnails to add them.";
            return false;
        }

        // #1463: in a workspace a drop may open every PDF it carries, each in
        // its own window or tab; replacing still takes only the first.
        if (SessionHost is { } host)
        {
            if (pdfPaths.Count == 0)
            {
                _logger.LogInformation("Drop ignored: no local, existing PDF or picture among {Count} dropped item(s)", droppedItemCount);
                OperationStatus = "Dropped item is not a PDF or a picture.";
                return false;
            }

            _logger.LogInformation("Opening {Count} dropped PDF(s)", pdfPaths.Count);
            await host.OpenDocumentsAsync(pdfPaths, replaceConfirmed: false);
            return true;
        }

        var path = pdfPaths.Count > 0 ? pdfPaths[0] : null;
        if (path == null)
        {
            // Silently ignoring a drop the user meant as an open is worse than
            // saying nothing happened, but a dialog for every stray drag would
            // be noise — a status line is the proportionate signal.
            _logger.LogInformation("Drop ignored: no local, existing PDF or picture among {Count} dropped item(s)", droppedItemCount);
            OperationStatus = "Dropped item is not a PDF or a picture.";
            return false;
        }

        // #1233: a drop REPLACES the open document, so it destroys unsaved
        // edits exactly as File ▸ Open does and must ask the same question.
        if (!await ConfirmDiscardUnsavedChangesAsync("open the dropped document"))
        {
            _logger.LogInformation("Drop of {Path} cancelled at the unsaved-changes prompt", path);
            return false;
        }

        _logger.LogInformation("Opening dropped PDF: {Path}", path);
        await LoadDocumentAsync(path);
        return true;
    }

    /// <summary>
    /// Files dropped on the thumbnail strip (#2462) become pages at that place, as Insert Pages does
    /// with every page of each; one undo step.
    /// </summary>
    /// <param name="paths">PDFs and pictures, as <see cref="Services.DroppedPdfResolver.ResolvePageFiles"/> returns them.</param>
    public async Task InsertDroppedFilesAsync(IReadOnlyList<string> paths, int insertAtIndex)
    {
        if (paths.Count == 0)
        {
            OperationStatus = "Only PDFs and pictures can be added as pages.";
            return;
        }

        await PageOrganization.InsertPagesFromFilesAsync(paths, insertAtIndex);
    }
}
