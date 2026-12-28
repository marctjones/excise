using System;
using System.Threading.Tasks;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>Re-pointing the viewer after the document's structure changes.</summary>
internal sealed class DocumentReloadActions
{
    private readonly MainWindowViewModel _vm;

    internal DocumentReloadActions(MainWindowViewModel vm) => _vm = vm;

    internal async Task RefreshAfterDocumentMutationAsync()
    {
        await ReloadPdfCoreDocumentFromCurrentDocumentAsync();
        _vm.Navigation.ReapplyFitModeIfNeeded();
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.TotalPages));
        _vm.RefreshAnnotationInventory();
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.StatusBarText));
    }

    internal Task ReloadPdfCoreDocumentFromCurrentDocumentAsync()
    {
        var current = _vm._documentService.GetCurrentDocument();
        if (current == null)
            return Task.CompletedTask;

        if (!ReferenceEquals(current, _vm.PdfCoreDocument))
            _vm.PdfCoreDocument = current;

        _vm.RaiseDocumentStructureChanged();

        _vm.CurrentPageIndex = Math.Clamp(_vm.CurrentPageIndex, 0, Math.Max(0, _vm._documentService.PageCount - 1));
        var mutationVersion = System.Threading.Interlocked.Increment(ref _vm._documentMutationVersion);
        if (!string.IsNullOrWhiteSpace(_vm.CurrentFilePath))
        {
            _vm.StartThumbnailSession(
                _vm.CurrentFilePath,
                _vm.PdfCoreDocument!,
                cacheSalt: $"memory-version-{mutationVersion}");
        }
        else
        {
            _vm.ResetThumbnailSession();
        }

        _vm._textIndexSession.Start(_vm.PdfCoreDocument!);

        _vm.RefreshCurrentPageBindings();
        return Task.CompletedTask;
    }
}
