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

    /// <summary>Save after its window decisions (#2381): write over the open file, then show the result.</summary>
    /// <returns>True when the file was written.</returns>
    internal Task<bool> SaveAsync(FormAnswers? answers)
    {
        var target = _document.WorkingPath;
        return ReportingFailureAsync(target, async () =>
        {
            if (await WriteFileAsync(null, target, answers) is not { } outcome)
                return false;
            if (!outcome.Succeeded)
            {
                await RedrawAfterFailureAsync(outcome);
                return false;
            }

            _undoPastSave.Keep(outcome.Previous!);
            _editingState.MarkSavedKeepingMarks();
            _editingState.ClearSaveFailure();
            ShowSaved(target, outcome);
            if (_writeBack.Copies == null)
                _toastService.ShowSuccess(Strings.DocumentSaved);
            ReportXfaLosses();
            return await _writeBack.WriteBackAsync(target);
        });
    }

    /// <summary>
    /// Save As after its window decisions (#2381): write <paramref name="filePath"/>, which becomes
    /// the open file, then show the result.
    /// </summary>
    /// <returns>True when the file was written.</returns>
    internal Task<bool> SaveAsAsync(string filePath, FormAnswers? answers) =>
        ReportingFailureAsync(filePath, async () =>
        {
            if (await WriteFileAsync(filePath, filePath, answers) is not { } outcome)
                return false;
            if (!outcome.Succeeded)
            {
                await _writeBack.AbandonSaveAsAsync(filePath);
                await RedrawAfterFailureAsync(outcome);
                return false;
            }

            var sourcePath = _document.FileState.OriginalFilePath;
            var previousPath = _document.WorkingPath;
            var signedFile = _document.Image is { IsSignedFile: true } signed ? signed.ImagePath : null;
            _document.WorkingPath = filePath;
            _document.FileState.UpdateCurrentPath(filePath);
            _document.ReleaseImage(_document.Image); // #2380: it is a PDF of its own now

            _undoPastSave.Keep(outcome.Previous!);
            _editingState.MarkSavedKeepingMarks();
            // #1989: say which file is the output and that the original was left alone.
            if (EditingStateText.SamePath(filePath, sourcePath))
                _editingState.ClearSaveFailure();
            else
                _editingState.RecordSavedOutput(filePath, sourcePath, isRedactedCopy: false);
            ShowSaved(filePath, outcome);
            if (signedFile != null)
                _toastService.ShowInfo(
                    Strings.SavedWithoutTheSignatureAroundIt,
                    UiText.Format(Strings.TheSignatureStaysInWhichWas, Path.GetFileName(signedFile)));
            ReportXfaLosses();
            if (!await _writeBack.WriteBackAsync(filePath))
                return false;
            if (_writeBack.Copies != null)
            {
                OpenedCopies.ForgetUnfinished(previousPath);
                if (OpenedCopies.IsKept(filePath))
                    _recentFiles.Add(filePath);
            }
            return true;
        });

    /// <summary>
    /// Ask about parts of the file that would be lost, then write through <see cref="DocumentSaver"/>, which
    /// takes <paramref name="newPath"/> null for the open file. A failure is recorded for
    /// <paramref name="target"/>.
    /// </summary>
    /// <returns>What the write did; null when the user cancelled and nothing was written.</returns>
    private async Task<SaveOutcome?> WriteFileAsync(string? newPath, string target, FormAnswers? answers)
    {
        await _documentService.WaitForAllPagesAsync();
        // Form answers are added to the end of the file, which keeps every byte it had.
        if (answers == null
            && _documentService.GetCurrentDocument()?.DescribeUnreadableObjects() is { } lost
            && !await _dialogService.ShowConfirmAsync(
                Strings.SaveWithoutTheDamagedParts, UiText.Format(Strings.ToKeepThemCancelAndLeave, lost)))
        {
            _logger.LogInformation("Save cancelled: parts of the file cannot be read");
            return null;
        }

        var outcome = await _document.WhileBusyAsync(
            Strings.Saving, _status, () => _saver.SaveAsync(newPath, answers, _editRevision));
        // #1803: a failed save was silent. #1989: say why and what to do next.
        if (!outcome.Succeeded)
            _editingState.RecordSaveFailure(target, outcome.Failure!);
        return outcome;
    }

    private async Task RedrawAfterFailureAsync(SaveOutcome outcome)
    {
        if (outcome.NeedsRerender)
            await _reload.RefreshAfterDocumentMutationAsync(DocumentChangeKinds.Everything);
    }

    /// <summary>The window shows the file as written.</summary>
    private void ShowSaved(string target, SaveOutcome outcome)
    {
        _document.RaisePropertyChanged(nameof(OpenDocument.Name));
        _document.RaiseEditsChanged();
        _reload.ShowSavedDocument(keepPagesOnScreen: !outcome.ChangedBeforeWrite);
        _bookmarks.DocumentSaved(target, _documentService.GetCurrentDocument()!);
        _logger.LogInformation("Document saved to: {FilePath}", target);
    }

    private void ReportXfaLosses()
    {
        _xfaNotice.ReportCertificationRemovals(_documentService.LastSaveCertificationRemovals);
        _xfaNotice.ReportStaleAnswers(_documentService.LastSaveStaleXfaAnswers);
    }

    private async Task<bool> ReportingFailureAsync(string target, Func<Task<bool>> save)
    {
        try
        {
            return await save();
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
