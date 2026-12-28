using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.App.SingleView;
using Excise.Core.Signatures;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using PdfCoreDocument = Excise.Core.Document.PdfDocument;

namespace Excise.App.ViewModels;

/// <summary>
/// Saving, closing and the pickers that write or reopen a document (#2814).
/// The view-model keeps the public names and forwards.
/// </summary>
internal sealed class DocumentSaveActions
{
    private readonly MainWindowViewModel _vm;
    private readonly OpenDocument _document;
    private readonly PageTool _tool;
    private readonly DocumentOutline _outline;

    internal DocumentSaveActions(MainWindowViewModel vm, OpenDocument document, PageTool tool, DocumentOutline outline)
    {
        _vm = vm;
        _document = document;
        _tool = tool;
        _outline = outline;
    }


    /// <param name="original">
    /// The answer to "replace the file you opened?" when a prompt already got it (#2614); null asks.
    /// </param>
    /// <param name="marks">The answer about areas marked for redaction, likewise (#2617).</param>
    /// <returns>True when the open file was written over.</returns>
    internal async Task<bool> SaveFileAsync(
        SaveOverOriginalDecision? original = null, MarkedAreasDecision? marks = null)
    {
        _vm._logger.LogInformation("Save command triggered");

        if (!_vm._documentService.IsDocumentLoaded)
        {
            _vm._logger.LogWarning("Cannot save: No document loaded");
            return false;
        }

        // #2284: text still being typed is an edit, so it must count before the route is chosen;
        // otherwise an original whose only edit is that text would seem to have nothing to save.
        _vm.FinishTypingOnPage();

        // With nothing to save, writing would replace the original with a rewritten file all the
        // same, without its signatures: a form's only edit had been refused, and Save took the
        // certification off the author's file.
        if (_document.FileState.SaveRoute == SaveRoute.InPlace && _document.FileState.IsOriginalFile && !_document.FileState.HasUnsavedChanges)
        {
            _vm._logger.LogInformation("Save: the original has no unsaved changes, so it is not written");
            _vm._toastService.ShowInfo("There are no changes to save");
            return false;
        }

        // The last save is in the app's copy and did not get further (#2679): saving again would
        // change nothing in it, and could break its signatures.
        if (_document.FileState.IsNotWrittenBack && !_document.FileState.DiffersFromFile && !_document.FileState.IsTemporaryCopy)
            return await _vm.WriteBackAsync(_document.WorkingPath);

        // #2617: a file made with Save As is written over as it is, marked content included. An
        // original with marks takes the redacted-copy route below, so there is nothing to ask.
        if (_document.FileState.SaveRoute == SaveRoute.InPlace)
        {
            switch (marks ?? await _vm.OutgoingCopies.AskBeforeSaveAsync())
            {
                case MarkedAreasDecision.Redact:
                    await _vm.ApplyAllRedactionsFromSaveAsync();
                    return false;
                case MarkedAreasDecision.Cancel:
                    _vm._logger.LogInformation("Save cancelled: areas are marked for redaction");
                    return false;
            }
        }

        var (proceed, answers) = await _vm.ConfirmProceedIfDocumentSignedAsync();
        if (!proceed)
        {
            _vm._logger.LogInformation("Save cancelled: user declined the signed-document warning");
            return false;
        }

        // CRITICAL: an original is only replaced after the user agreed to it (#2599), and never
        // by a redaction: pending ones force the redacted-copy workflow.
        switch (_document.FileState.SaveRoute)
        {
            case SaveRoute.RedactedCopy:
                _vm._logger.LogInformation("Original file with pending redactions detected - triggering redacted-copy workflow");
                await _vm.ApplyAllRedactionsFromSaveAsync();
                return false;
            case SaveRoute.SaveAsCopy:
                _vm._logger.LogInformation("The open file must not be written over - triggering Save As workflow");
                if (_vm.Copies?.IsReadOnly(_document.WorkingPath) == true && !await _vm.ConfirmSaveCopyOfReadOnlyAsync())
                    return false;
                await SaveAsAsync();
                return false;
            case SaveRoute.AskToReplaceOriginal:
                switch (original ?? await AskToReplaceOriginalAsync())
                {
                    case SaveOverOriginalDecision.Replace:
                        _document.FileState.MayReplaceOriginal = true;
                        break;
                    case SaveOverOriginalDecision.SaveCopy:
                        await SaveAsAsync();
                        return false;
                    default:
                        _vm._logger.LogInformation("Save cancelled: the original is not replaced");
                        return false;
                }
                break;
        }

        return await SaveToAsync(null, answers);
    }


    internal Task<SaveOverOriginalDecision> AskToReplaceOriginalAsync() =>
        _vm._dialogService.AskToReplaceOriginalAsync(
            "Replace the Original?",
            $"Saving replaces {System.IO.Path.GetFileName(_document.WorkingPath)} with your edited version. "
            + "To keep the file as it was, save a copy instead. Excise won't ask again while this document is open.");


    // File Menu Commands

    internal async Task SaveAsAsync()
    {
        _vm._logger.LogInformation("Save As command triggered");

        if (!_vm._documentService.IsDocumentLoaded)
        {
            _vm._logger.LogWarning("Cannot save: No document loaded");
            return;
        }

        _vm.FinishTypingOnPage();
        switch (await _vm.OutgoingCopies.AskBeforeSaveAsync()) // #2617
        {
            case MarkedAreasDecision.Redact:
                await _vm.ApplyAllRedactionsFromSaveAsync();
                return;
            case MarkedAreasDecision.Cancel:
                _vm._logger.LogInformation("Save As cancelled: areas are marked for redaction");
                return;
        }

        // Route through the shared picker helper rather than reaching for the
        // storage provider inline. It is behaviourally identical (same title,
        // extension, file-type patterns) but honours _vm.PickSavePdfPathOverride,
        // the #816 test seam that Combine/Extract already use.
        //
        // Without this, SaveAsCommand — the Save As a user actually clicks —
        // was unreachable from a headless test: GetStorageProvider() returns
        // null there, so the command returned having written nothing. Every GUI
        // test that wanted to save therefore called SaveFileAsAsync(path)
        // directly, which cannot catch the command being mis-wired.
        var filePath = await PickSavePdfPathAsync("Save PDF As", _document.Image != null
            ? System.IO.Path.GetFileName(_document.SuggestionPath)
            : _vm._filenameSuggestionService.SuggestCopyFilename(_document.WorkingPath), isSaveAs: true);

        if (string.IsNullOrWhiteSpace(filePath))
        {
            _vm._logger.LogInformation("Save As dialog cancelled or unavailable");
            return;
        }

        await SaveFileAsAsync(filePath);
    }


    internal async Task SaveFileAsAsync(string filePath)
    {
        _vm._logger.LogInformation("Saving document to: {FilePath}", filePath);

        _vm.FinishTypingOnPage();
        var (proceed, answers) = await _vm.ConfirmProceedIfDocumentSignedAsync();
        if (!proceed)
        {
            _vm._logger.LogInformation("Save cancelled: user declined the signed-document warning");
            await _vm.AbandonSaveAsAsync(filePath);
            return;
        }

        await SaveToAsync(filePath, answers);
    }


    /// <summary>
    /// Save and Save As after their window decisions (#2381): write through
    /// <see cref="DocumentSaver"/>, then show the result. <paramref name="filePath"/> null
    /// writes over the open file.
    /// </summary>
    /// <returns>True when the file was written.</returns>
    internal async Task<bool> SaveToAsync(string? filePath, FormAnswers? answers)
    {
        var target = filePath ?? _document.WorkingPath;
        try
        {
            // Form answers are added to the end of the file, which keeps every byte it had.
            if (answers == null
                && _vm._documentService.GetCurrentDocument()?.DescribeUnreadableObjects() is { } lost
                && !await _vm._dialogService.ShowConfirmAsync(
                    "Save Without the Damaged Parts?", lost + " To keep them, cancel and leave the original file as it is."))
            {
                _vm._logger.LogInformation("Save cancelled: parts of the file cannot be read");
                return false;
            }

            var outcome = _vm._saver.Save(filePath, answers);
            if (!outcome.Succeeded)
            {
                // #1803: a failed save was silent. #1989: say why and what to do next.
                _vm.EditingState.RecordSaveFailure(target, outcome.Failure!);
                if (filePath != null)
                    await _vm.AbandonSaveAsAsync(filePath);
                if (outcome.NeedsRerender)
                    await _vm.RefreshAfterDocumentMutationAsync();
                return false;
            }

            var sourcePath = _document.FileState.OriginalFilePath;
            var previousPath = _document.WorkingPath;
            if (filePath != null)
            {
                _document.WorkingPath = filePath;
                _document.FileState.UpdateCurrentPath(filePath);
                _document.ReleaseImage(_document.Image); // #2380: it is a PDF of its own now
            }
            _vm.KeepUndoPastSave(outcome.Previous!);
            _vm.EditingState.MarkSavedKeepingMarks();
            // #1989: say which file is the output and that the original was left alone.
            if (filePath != null && !EditingStateText.SamePath(filePath, sourcePath))
                _vm.EditingState.RecordSavedOutput(filePath, sourcePath, isRedactedCopy: false);
            else
                _vm.EditingState.ClearSaveFailure();
            _document.RaisePropertyChanged(nameof(OpenDocument.Name));
            _document.RaiseEditsChanged();
            ShowSavedDocument(keepPagesOnScreen: !outcome.ChangedBeforeWrite);
            _vm.BookmarksPane.DocumentSaved(target, _vm._documentService.GetCurrentDocument()!);
            _vm._logger.LogInformation("Document saved to: {FilePath}", target);
            if (filePath == null && _vm.Copies == null)
                _vm._toastService.ShowSuccess("Document saved");
            _vm.ReportCertificationRemovals(_vm._documentService.LastSaveCertificationRemovals);
            _vm.XfaNotice.ReportStaleAnswers(_vm._documentService.LastSaveStaleXfaAnswers);
            if (!await _vm.WriteBackAsync(target))
                return false;
            if (filePath != null && _vm.Copies != null)
            {
                SingleView.OpenedCopies.ForgetUnfinished(previousPath);
                if (SingleView.OpenedCopies.IsKept(filePath))
                    _vm.AddToRecentFiles(filePath);
            }
            return true;
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _vm._logger.LogError(ex, "Error saving document to: {FilePath}", target);
            _vm.EditingState.RecordSaveFailure(target, ex);
            return false;
        }
#pragma warning restore CA1031
    }


    /// <summary>
    /// Show the instance a save reopened (#1877): the one on screen is no longer the current one. Every save comes here, or the view model and the viewer
    /// stay on the old instance and later edits never reach the next save (#917).
    /// </summary>
    /// <param name="keepPagesOnScreen">
    /// The saved bytes are the pages drawn, so the viewer keeps them up until it has
    /// re-rendered them (#1876). Not after a flatten or a flush changed the document.
    /// </param>
    internal void ShowSavedDocument(bool keepPagesOnScreen)
    {
        var saved = _vm._documentService.GetCurrentDocument()!;
        _vm.RedactionWorkflow.DocumentSaved(saved);
        var pageIndex = Math.Clamp(_vm.CurrentPageIndex, 0, Math.Max(0, saved.PageCount - 1));
        if (keepPagesOnScreen)
            _vm.RaiseKeepPagesOnScreen(saved);
        _document.Pdf = saved;
        _vm.CurrentPageIndex = pageIndex;
        _vm.StartThumbnailSession(_document.WorkingPath, saved);
        _vm._textIndexSession.Start(saved);
        _vm.SignatureNotice.StartCheck(); // #2558: the file on disk is another one now
        _document.RaisePropertyChanged(nameof(OpenDocument.PageCount));
        _vm.RefreshCurrentPageBindings();
    }


    /// <summary>
    /// Ctrl+W / File ▸ Close Document. Prompts first when the document has
    /// unsaved changes (#1233) — before this it discarded every pending edit
    /// silently, exactly like the window-close path did.
    /// </summary>
    internal async Task CloseDocumentAsync()
    {
        if (!await _vm.ConfirmDiscardUnsavedChangesAsync("close this document"))
            return;

        // #1463: with other documents open, closing this one closes its
        // window or tab. The last one keeps the empty window, as before.
        if (_vm.SessionHost?.TryCloseSession() == true)
            return;

        CloseDocument();
    }


    internal void CloseDocument()
    {
        _vm._logger.LogInformation("Close document command triggered");
        _vm._textIndexSession.Cancel();
        _vm.Search.Cancel();

        if (!_vm._documentService.IsDocumentLoaded)
        {
            _vm._logger.LogWarning("No document to close");
            return;
        }

        try
        {
            SaveDocumentState();
            _vm._documentService.CloseDocument();
            _document.ReleaseImage(_document.Image);
            ResetClosedDocumentWorkspaceState();
            PublishClosedDocumentState();

            _vm._logger.LogInformation("Document closed successfully - all state cleared");
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            _vm._logger.LogError(ex, "Error closing document");
        }
    }


    internal void ResetClosedDocumentWorkspaceState()
    {
        _document.WorkingPath = string.Empty;
        _document.Pdf = null;
        _vm.ResetThumbnailSession();

        _vm.CurrentRedactionArea = default;
        _vm.ClearCurrentTextSelection();
        // Each feature clears what it keeps about the closed document (#2381).
        _vm.Lifecycle.RaiseClosing();

        _vm.SearchText = string.Empty;
        // #1562: ClearSearch (not SearchMatches.Clear()) so the per-page match
        // index is emptied too, and drop the current page's highlight rects —
        // nothing else clears them when the page index is already 0.
        _vm.Search.ClearSearch();
        _vm.CurrentPageSearchHighlights.Clear();
        _vm.IsSearchVisible = false;

        // #1562: per-document panels the open path refreshes but close never
        // did. Each of these showed the CLOSED document's data afterwards.
        _outline.Clear();
        _vm.RefreshAttachments(); // no document loaded -> empties the list
        _vm.RepairNotice.Clear(); // #2276
        _vm.FormScriptsNotice.Clear(); // #2369
        _vm.HiddenText.RefreshHiddenTextHighlights(); // no document loaded -> cancels + empties
        _vm.OperationStatus = string.Empty; // e.g. a stale "Indexing for search… 3/10"

        _tool.Set(ActiveTool.Redaction, on: false);
        _tool.Set(ActiveTool.Typewriter, on: false);
        _tool.Set(ActiveTool.FormAuthoring, on: false);
        _tool.Set(ActiveTool.PathAnnotation, on: false);
        _vm.CurrentPageIndex = 0;
        _vm.Navigation.ResetZoomWithoutPersisting();
    }


    internal void PublishClosedDocumentState()
    {
        _document.RaisePropertyChanged(nameof(OpenDocument.Name));
        _document.RaisePropertyChanged(nameof(OpenDocument.PageCount));
        _vm.RefreshAnnotationInventory();
        _vm.RaisePropertyChanged(nameof(_vm.StatusBarText));
        _document.RaisePropertyChanged(nameof(OpenDocument.IsLoaded));
        _vm.RaisePropertyChanged(nameof(_vm.CurrentRedactionArea));
        _vm.RaisePropertyChanged(nameof(_vm.CurrentTextSelectionPageArea));
        _vm.RaisePropertyChanged(nameof(_vm.IsRedactionMode));
        _vm.RaisePropertyChanged(nameof(_vm.ShowsExtendedOptionalContent));
        _vm.RaisePropertyChanged(nameof(_vm.ShowsDarkPages));
        _vm.RaisePropertyChanged(nameof(_vm.IsTypewriterMode));
        _vm.RaisePropertyChanged(nameof(_vm.SaveButtonText));
    }


    /// <summary>
    /// File ▸ Exit. Asks about unsaved changes before quitting (#1233).
    /// </summary>
    /// <remarks>
    /// The prompt is issued HERE rather than relying on the window's
    /// <c>Closing</c> handler to catch it. <c>IControlledApplicationLifetime
    /// .Shutdown()</c> is the non-cancellable overload — Avalonia's own docs
    /// reserve cancellation for <c>TryShutdown()</c> — so a quit that went
    /// through <c>Shutdown()</c> could tear the window down regardless of what
    /// <c>Closing</c> decided. Asking first makes the answer independent of
    /// that framework detail, and <c>TryShutdown</c> then keeps the window's
    /// own guard meaningful as a second line rather than a contradiction.
    /// </remarks>
    internal async Task ExitAsync()
    {
        _vm._logger.LogInformation("Exit command triggered");

        // #1463: every open document is reviewed, not only this one.
        if (_vm.SessionHost is { } host)
        {
            await host.RequestQuitAsync();
            return;
        }

        if (!await _vm.ConfirmDiscardUnsavedChangesAsync("quit excise"))
            return;

        _vm._windowHost.RequestShutdown();
    }


    internal async Task LoadRecentFileAsync(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            _vm._logger.LogWarning("Recent file path is empty");
            return;
        }

        if (_vm.Copies is { } copies && SingleView.OpenedCopies.Owns(filePath))
        {
            // #2679: only its address was kept.
            if (!await copies.RefreshAsync(filePath))
            {
                _vm._toastService.ShowError("The file could not be opened", "It may have been moved or deleted.");
                RemoveFromRecentFiles(filePath);
                return;
            }
        }
        else if (!System.IO.File.Exists(filePath))
        {
            _vm._logger.LogWarning("Recent file not found: {FilePath}", filePath);
            // Issue #25: Remove deleted file from recent files list
            RemoveFromRecentFiles(filePath);
            return;
        }

        await OpenPathAsync(filePath);
    }


    /// <summary>The Open button on the message after a command wrote a new file (#2603).</summary>
    internal async Task OpenSavedFileAsync(string path)
    {
        if (!System.IO.File.Exists(path))
        {
            _vm._toastService.ShowError("The file is no longer there", path);
            return;
        }

        try
        {
            await OpenPathAsync(path);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _vm._logger.LogError(ex, "Error opening a file just saved");
            _vm._toastService.ShowError("Failed to open the file", ex.Message);
        }
#pragma warning restore CA1031
    }


    internal async Task OpenPathAsync(string filePath)
    {
        // #1463: the workspace decides where the file goes, and asks about
        // unsaved changes only when it replaces this session's document.
        if (_vm.SessionHost is { } host)
        {
            await host.OpenDocumentsAsync([filePath], replaceConfirmed: false);
            return;
        }

        // #1233: same document-replacement hazard as File ▸ Open.
        if (!await _vm.ConfirmDiscardUnsavedChangesAsync("open a different document"))
            return;

        await _vm.LoadDocumentAsync(filePath);
    }


    /// <summary>
    /// Shows the picker for PDFs and images whose pages are wanted (#2375) and returns the selected local paths, or
    /// an empty list if cancelled / unavailable. Honors
    /// <see cref="MainWindowViewModel.PickPdfFilesOverride"/> in tests.
    /// </summary>
    internal async Task<IReadOnlyList<string>> PickPageFilesAsync(string title, bool allowMultiple)
    {
        if (_vm.PickPdfFilesOverride != null)
            return await _vm.PickPdfFilesOverride(allowMultiple);

        return await _vm._filePicker.OpenFilesAsync(new OpenFilesRequest
        {
            Title = title,
            AllowMultiple = allowMultiple,
            Filters = new[] { FilePickerFilters.PdfsAndImages },
        });
    }


    /// <summary>
    /// Shows the "save PDF as" picker and returns the chosen local path, or
    /// null if cancelled / unavailable. Honors
    /// <see cref="MainWindowViewModel.PickSavePdfPathOverride"/> in tests.
    /// </summary>
    internal async Task<string?> PickSavePdfPathAsync(string title, string suggestedName, bool isSaveAs = false)
    {
        if (_vm.PickSavePdfPathOverride != null)
            return await _vm.PickSavePdfPathOverride();

        return await _vm._filePicker.SaveFileAsync(new SaveFileRequest
        {
            Title = title,
            DefaultExtension = "pdf",
            SuggestedFileName = suggestedName,
            Filters = new[] { FilePickerFilters.Pdf },
            IsSaveAs = isSaveAs,
        });
    }


    /// <summary>
    /// Shows the folder picker and returns the chosen local path, or null if
    /// cancelled / unavailable. Honors <see cref="MainWindowViewModel.PickFolderOverride"/> in tests.
    /// </summary>
    internal async Task<string?> PickFolderAsync(string title)
    {
        if (_vm.PickFolderOverride != null)
            return await _vm.PickFolderOverride();

        return await _vm._filePicker.PickFolderAsync(title);
    }


    /// <summary>Removes a file from the recent files list (Issue #25: handles deleted files).</summary>
    internal void RemoveFromRecentFiles(string filePath) => _vm._recentFilesList.Remove(filePath);


    /// <summary>
    /// Restore document state (zoom level and last page index) from persisted settings.
    /// Called after a document is successfully loaded.
    /// </summary>
    internal async Task RestoreDocumentStateAsync(string filePath)
    {
        try
        {
            var settings = _vm._settingsStore.Load();
            var docState = settings.DocumentStates.FirstOrDefault(d =>
                System.IO.Path.GetFullPath(d.FilePath) == System.IO.Path.GetFullPath(filePath));

            if (docState != null)
            {
                _vm._logger.LogInformation("Restoring document state: ZoomLevel={Zoom}, LastPageIndex={Page}",
                    docState.ZoomLevel, docState.LastPageIndex);

                // Restore zoom level
                if (docState.ZoomLevel > 0 &&
                    docState.ZoomLevel <= DocumentViewportSession.MaximumZoom)
                {
                    _vm.Navigation.RestoreManualZoom(docState.ZoomLevel);
                    _vm._logger.LogDebug("Zoom restored: {Zoom}", docState.ZoomLevel);
                }

                // Restore last page index
                if (docState.LastPageIndex >= 0 && docState.LastPageIndex < _document.PageCount)
                {
                    await _vm.GoToPageAsync(docState.LastPageIndex);
                    _vm._logger.LogDebug("Page restored: {Page}", docState.LastPageIndex);
                }
            }
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _vm._logger.LogWarning(ex, "Failed to restore document state for {FilePath}", filePath);
            // Don't fail document load if state restoration fails
        }
#pragma warning restore CA1031
    }


    /// <summary>
    /// Save document state (zoom level and current page) to persistent settings.
    /// Called when the document is being closed.
    /// </summary>
    internal void SaveDocumentState()
    {
        try
        {
            if (string.IsNullOrEmpty(_document.WorkingPath) || !_vm._documentService.IsDocumentLoaded)
                return;

            var filePath = _document.FilePath;
            // On a phone (#2679), 0 leaves the page fitted to the screen, which may have been turned by then.
            var zoom = _vm.Copies != null && _vm.Navigation.FitMode != ZoomFitMode.Manual ? 0 : _vm.ZoomLevel;
            var pageIndex = _vm.CurrentPageIndex;
            _vm._settingsStore.Update(settings => settings.UpdateDocumentState(filePath, zoom, pageIndex));
            _vm._logger.LogDebug("Document state saved for {FilePath}: Zoom={Zoom}, Page={Page}",
                _document.WorkingPath, _vm.ZoomLevel, _vm.CurrentPageIndex);
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            _vm._logger.LogWarning(ex, "Failed to save document state");
        }
    }

}
