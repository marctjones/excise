using System;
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
    private readonly ILogger _logger;
    private readonly SessionActions _session;
    private readonly IUnsavedChangesPrompt _unsavedChanges;
    private readonly DocumentLoadActions _load;
    private readonly PageOrganizationViewModel _pages;
    private readonly Action<string> _showStatus;

    internal FileDropActions(
        ILogger logger,
        SessionActions session,
        IUnsavedChangesPrompt unsavedChanges,
        DocumentLoadActions load,
        PageOrganizationViewModel pages,
        Action<string> showStatus)
    {
        _logger = logger;
        _session = session;
        _unsavedChanges = unsavedChanges;
        _load = load;
        _pages = pages;
        _showStatus = showStatus;
    }

    /// <summary>
    /// Open the PDFs of an OS drag-and-drop payload: every one in a workspace, else the first.
    /// </summary>
    internal async Task<bool> OpenDroppedFilesAsync(IReadOnlyList<string> pdfPaths, int droppedItemCount)
    {
        if (pdfPaths.Any(Services.DraggedPages.IsOne))
        {
            _showStatus("Drop pages on the thumbnails to add them.");
            return false;
        }

        // #1463: in a workspace a drop may open every PDF it carries, each in
        // its own window or tab; replacing still takes only the first.
        if (_session.SessionHost is { } host)
        {
            if (pdfPaths.Count == 0)
            {
                _logger.LogInformation("Drop ignored: no local, existing PDF or picture among {Count} dropped item(s)", droppedItemCount);
                _showStatus("Dropped item is not a PDF or a picture.");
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
            _showStatus("Dropped item is not a PDF or a picture.");
            return false;
        }

        // #1233: a drop REPLACES the open document, so it destroys unsaved
        // edits exactly as File ▸ Open does and must ask the same question.
        if (!await _unsavedChanges.ConfirmDiscardUnsavedChangesAsync("open the dropped document"))
        {
            _logger.LogInformation("Drop of {Path} cancelled at the unsaved-changes prompt", path);
            return false;
        }

        _logger.LogInformation("Opening dropped PDF: {Path}", path);
        await _load.LoadDocumentAsync(path, recovered: null);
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
            _showStatus("Only PDFs and pictures can be added as pages.");
            return;
        }

        await _pages.InsertPagesFromFilesAsync(paths, insertAtIndex);
    }
}
