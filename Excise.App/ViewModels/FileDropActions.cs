using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Excise.App.ViewModels;

/// <summary>
/// #1002 — drag-and-drop a PDF onto the window to open it.
/// </summary>
internal sealed class FileDropActions
{
    private readonly MainWindowViewModel _vm;

    internal FileDropActions(MainWindowViewModel vm) => _vm = vm;

    /// <summary>
    /// Open the PDFs of an OS drag-and-drop payload: every one in a workspace, else the first.
    /// </summary>
    internal async Task<bool> OpenDroppedFilesAsync(IReadOnlyList<string> pdfPaths, int droppedItemCount)
    {
        if (pdfPaths.Any(Services.DraggedPages.IsOne))
        {
            _vm.OperationStatus = "Drop pages on the thumbnails to add them.";
            return false;
        }

        // #1463: in a workspace a drop may open every PDF it carries, each in
        // its own window or tab; replacing still takes only the first.
        if (_vm.SessionHost is { } host)
        {
            if (pdfPaths.Count == 0)
            {
                _vm._logger.LogInformation("Drop ignored: no local, existing PDF or picture among {Count} dropped item(s)", droppedItemCount);
                _vm.OperationStatus = "Dropped item is not a PDF or a picture.";
                return false;
            }

            _vm._logger.LogInformation("Opening {Count} dropped PDF(s)", pdfPaths.Count);
            await host.OpenDocumentsAsync(pdfPaths, replaceConfirmed: false);
            return true;
        }

        var path = pdfPaths.Count > 0 ? pdfPaths[0] : null;
        if (path == null)
        {
            // Silently ignoring a drop the user meant as an open is worse than
            // saying nothing happened, but a dialog for every stray drag would
            // be noise — a status line is the proportionate signal.
            _vm._logger.LogInformation("Drop ignored: no local, existing PDF or picture among {Count} dropped item(s)", droppedItemCount);
            _vm.OperationStatus = "Dropped item is not a PDF or a picture.";
            return false;
        }

        // #1233: a drop REPLACES the open document, so it destroys unsaved
        // edits exactly as File ▸ Open does and must ask the same question.
        if (!await _vm.ConfirmDiscardUnsavedChangesAsync("open the dropped document"))
        {
            _vm._logger.LogInformation("Drop of {Path} cancelled at the unsaved-changes prompt", path);
            return false;
        }

        _vm._logger.LogInformation("Opening dropped PDF: {Path}", path);
        await _vm.LoadDocumentAsync(path);
        return true;
    }

    /// <summary>
    /// Files dropped on the thumbnail strip (#2462) become pages at that place, as Insert Pages does
    /// with every page of each; one undo step.
    /// </summary>
    internal async Task InsertDroppedFilesAsync(IReadOnlyList<string> paths, int insertAtIndex)
    {
        if (paths.Count == 0)
        {
            _vm.OperationStatus = "Only PDFs and pictures can be added as pages.";
            return;
        }

        await _vm.PageOrganization.InsertPagesFromFilesAsync(paths, insertAtIndex);
    }
}
