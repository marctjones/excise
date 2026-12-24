using System;
using System.Threading.Tasks;
using Excise.App.SingleView;
using Microsoft.Extensions.Logging;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>Saving where the open file is the app's copy of a document kept elsewhere (#2679).</summary>
internal partial class MainWindowViewModel
{
    private int _writeBackTurn;

    /// <summary>The app's copies of documents without paths; null where documents have paths.</summary>
    internal OpenedCopies? Copies { get; set; }

    /// <summary>
    /// The copy at <paramref name="path"/> is saved: put it where the document came from. Until that
    /// is done the document counts as unsaved, so nothing closes it without asking.
    /// </summary>
    /// <returns>True when it is there, or belongs nowhere else.</returns>
    private async Task<bool> WriteBackAsync(string path)
    {
        if (Copies is not { } copies || !OpenedCopies.Owns(path))
            return true;

        var turn = ++_writeBackTurn;
        FileState.IsNotWrittenBack = true;
        this.RaisePropertyChanged(nameof(SaveButtonText));
        try
        {
            await copies.WriteBackAsync(path);
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            _logger.LogError(ex, "Could not write the saved document back");
            RecordSaveFailure(path, ex);
            return false;
        }

        // Another document may be open by now, or a later save under way.
        if (turn == _writeBackTurn && _currentFilePath == path)
        {
            FileState.IsNotWrittenBack = false;
            ClearSaveFailure();
            this.RaisePropertyChanged(nameof(SaveButtonText));
        }
        _toastService.ShowSuccess("Document saved");
        return true;
    }

    private Task<bool> ConfirmSaveCopyOfReadOnlyAsync() => _dialogService.ShowConfirmAsync(
        "Save a Copy?",
        "The app this document came from lets Excise read it but not change it. "
        + "You can save it with your changes as a new file.");

    private async Task AbandonSaveAsAsync(string path)
    {
        if (Copies is { } copies)
            await copies.AbandonAsync(path);
    }
}
