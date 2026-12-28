using System;
using System.Threading.Tasks;
using Excise.App.Services;
using Excise.App.SingleView;
using Microsoft.Extensions.Logging;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>Saving where the open file is the app's copy of a document kept elsewhere (#2679).</summary>
internal sealed class WriteBackActions
{
    private readonly ILogger _logger;
    private readonly OpenDocument _document;
    private readonly EditingStateIndicators _editingState;
    private readonly IUserDialogService _dialogService;
    private readonly ToastService _toastService;
    private int _writeBackTurn;

    internal WriteBackActions(
        ILogger logger,
        OpenDocument document,
        EditingStateIndicators editingState,
        IUserDialogService dialogService,
        ToastService toastService)
    {
        _logger = logger;
        _document = document;
        _editingState = editingState;
        _dialogService = dialogService;
        _toastService = toastService;
    }

    internal OpenedCopies? Copies { get; set; }

    internal async Task<bool> WriteBackAsync(string path)
    {
        if (Copies is not { } copies || !OpenedCopies.Owns(path))
            return true;

        var turn = ++_writeBackTurn;
        _document.FileState.IsNotWrittenBack = true;
        _document.RaisePropertyChanged(nameof(OpenDocument.SaveButtonText));
        try
        {
            await copies.WriteBackAsync(path);
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            _logger.LogError(ex, "Could not write the saved document back");
            _editingState.RecordSaveFailure(path, ex);
            return false;
        }

        if (turn == _writeBackTurn && _document.WorkingPath == path)
        {
            _document.FileState.IsNotWrittenBack = false;
            _editingState.ClearSaveFailure();
            _document.RaisePropertyChanged(nameof(OpenDocument.SaveButtonText));
        }
        _toastService.ShowSuccess("Document saved");
        return true;
    }

    internal Task<bool> ConfirmSaveCopyOfReadOnlyAsync() => _dialogService.ShowConfirmAsync(
        "Save a Copy?",
        "Excise can't change this document where it is kept. "
        + "You can save it with your changes as a new file.");

    internal async Task AbandonSaveAsAsync(string path)
    {
        if (Copies is { } copies)
            await copies.AbandonAsync(path);
    }
}
