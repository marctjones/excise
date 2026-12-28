using System;
using System.Threading.Tasks;
using Excise.App.SingleView;
using Microsoft.Extensions.Logging;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>Saving where the open file is the app's copy of a document kept elsewhere (#2679).</summary>
internal sealed class WriteBackActions
{
    private readonly MainWindowViewModel _vm;
    private readonly OpenDocument _document;
    private int _writeBackTurn;

    internal WriteBackActions(MainWindowViewModel vm, OpenDocument document)
    {
        _vm = vm;
        _document = document;
    }

    internal OpenedCopies? Copies { get; set; }

    internal async Task<bool> WriteBackAsync(string path)
    {
        if (Copies is not { } copies || !OpenedCopies.Owns(path))
            return true;

        var turn = ++_writeBackTurn;
        _document.FileState.IsNotWrittenBack = true;
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.SaveButtonText));
        try
        {
            await copies.WriteBackAsync(path);
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            _vm._logger.LogError(ex, "Could not write the saved document back");
            _vm.EditingState.RecordSaveFailure(path, ex);
            return false;
        }

        if (turn == _writeBackTurn && _document.WorkingPath == path)
        {
            _document.FileState.IsNotWrittenBack = false;
            _vm.EditingState.ClearSaveFailure();
            _vm.RaisePropertyChanged(nameof(MainWindowViewModel.SaveButtonText));
        }
        _vm._toastService.ShowSuccess("Document saved");
        return true;
    }

    internal Task<bool> ConfirmSaveCopyOfReadOnlyAsync() => _vm._dialogService.ShowConfirmAsync(
        "Save a Copy?",
        "Excise can't change this document where it is kept. "
        + "You can save it with your changes as a new file.");

    internal async Task AbandonSaveAsAsync(string path)
    {
        if (Copies is { } copies)
            await copies.AbandonAsync(path);
    }
}
