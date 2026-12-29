using System;
using System.IO;
using System.Threading.Tasks;
using Excise.App.Services;
using Excise.App.SingleView;
using Excise.Core.Signatures;
using Microsoft.Extensions.Logging;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// Writing the open document once it is decided where to: the file first, then the undo history and
/// the counts of unsaved edits, then the window. A failed save leaves the edits counted.
/// </summary>
internal sealed class DocumentWriteActions
{
    private readonly ILogger _logger;
    private readonly OpenDocument _document;
    private readonly PdfDocumentService _documentService;
    private readonly DocumentSaver _saver;
    private readonly WriteBackActions _writeBack;
    private readonly EditingStateIndicators _editingState;
    private readonly UndoPastSaveActions _undoPastSave;
    private readonly DocumentReloadActions _reload;
    private readonly BookmarksPaneViewModel _bookmarks;
    private readonly XfaNoticeViewModel _xfaNotice;
    private readonly RecentFilesList _recentFiles;
    private readonly IUserDialogService _dialogService;
    private readonly ToastService _toastService;
    private readonly Func<(int, int)> _editRevision;
    private readonly IOperationStatus _status;

    internal DocumentWriteActions(
        ILogger logger,
        OpenDocument document,
        PdfDocumentService documentService,
        DocumentSaver saver,
        WriteBackActions writeBack,
        EditingStateIndicators editingState,
        UndoPastSaveActions undoPastSave,
        DocumentReloadActions reload,
        BookmarksPaneViewModel bookmarks,
        XfaNoticeViewModel xfaNotice,
        RecentFilesList recentFiles,
        IUserDialogService dialogService,
        ToastService toastService,
        Func<(int, int)> editRevision,
        IOperationStatus status)
    {
        _logger = logger;
        _document = document;
        _documentService = documentService;
        _saver = saver;
        _writeBack = writeBack;
        _editingState = editingState;
        _undoPastSave = undoPastSave;
        _reload = reload;
        _bookmarks = bookmarks;
        _xfaNotice = xfaNotice;
        _recentFiles = recentFiles;
        _dialogService = dialogService;
        _toastService = toastService;
        _editRevision = editRevision;
        _status = status;
    }

    /// <summary>
    /// Save and Save As after their window decisions (#2381): write through
    /// <see cref="DocumentSaver"/>, then show the result. <paramref name="filePath"/> null
    /// writes over the open file.
    /// </summary>
    /// <returns>True when the file was written.</returns>
    internal async Task<bool> WriteAsync(string? filePath, FormAnswers? answers)
    {
        var target = filePath ?? _document.WorkingPath;
        try
        {
            await _documentService.WaitForAllPagesAsync();
            // Form answers are added to the end of the file, which keeps every byte it had.
            if (answers == null
                && _documentService.GetCurrentDocument()?.DescribeUnreadableObjects() is { } lost
                && !await _dialogService.ShowConfirmAsync(
                    "Save Without the Damaged Parts?", lost + " To keep them, cancel and leave the original file as it is."))
            {
                _logger.LogInformation("Save cancelled: parts of the file cannot be read");
                return false;
            }

            var outcome = await _document.WhileBusyAsync(
                "Saving…", _status, () => _saver.SaveAsync(filePath, answers, _editRevision));
            if (!outcome.Succeeded)
            {
                // #1803: a failed save was silent. #1989: say why and what to do next.
                _editingState.RecordSaveFailure(target, outcome.Failure!);
                if (filePath != null)
                    await _writeBack.AbandonSaveAsAsync(filePath);
                if (outcome.NeedsRerender)
                    await _reload.RefreshAfterDocumentMutationAsync();
                return false;
            }

            var sourcePath = _document.FileState.OriginalFilePath;
            var previousPath = _document.WorkingPath;
            var signedFile = _document.Image is { IsSignedFile: true } signed ? signed.ImagePath : null;
            if (filePath != null)
            {
                _document.WorkingPath = filePath;
                _document.FileState.UpdateCurrentPath(filePath);
                _document.ReleaseImage(_document.Image); // #2380: it is a PDF of its own now
            }
            _undoPastSave.Keep(outcome.Previous!);
            _editingState.MarkSavedKeepingMarks();
            // #1989: say which file is the output and that the original was left alone.
            if (filePath != null && !EditingStateText.SamePath(filePath, sourcePath))
                _editingState.RecordSavedOutput(filePath, sourcePath, isRedactedCopy: false);
            else
                _editingState.ClearSaveFailure();
            _document.RaisePropertyChanged(nameof(OpenDocument.Name));
            _document.RaiseEditsChanged();
            _reload.ShowSavedDocument(keepPagesOnScreen: !outcome.ChangedBeforeWrite);
            _bookmarks.DocumentSaved(target, _documentService.GetCurrentDocument()!);
            _logger.LogInformation("Document saved to: {FilePath}", target);
            if (filePath == null && _writeBack.Copies == null)
                _toastService.ShowSuccess("Document saved");
            if (filePath != null && signedFile != null)
                _toastService.ShowInfo(
                    "Saved without the signature around it",
                    $"The signature stays in {Path.GetFileName(signedFile)}, which was not changed.");
            _xfaNotice.ReportCertificationRemovals(_documentService.LastSaveCertificationRemovals);
            _xfaNotice.ReportStaleAnswers(_documentService.LastSaveStaleXfaAnswers);
            if (!await _writeBack.WriteBackAsync(target))
                return false;
            if (filePath != null && _writeBack.Copies != null)
            {
                OpenedCopies.ForgetUnfinished(previousPath);
                if (OpenedCopies.IsKept(filePath))
                    _recentFiles.Add(filePath);
            }
            return true;
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Save stopped: the document was closed");
            return false;
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving document to: {FilePath}", target);
            _editingState.RecordSaveFailure(target, ex);
            return false;
        }
#pragma warning restore CA1031
    }
}
