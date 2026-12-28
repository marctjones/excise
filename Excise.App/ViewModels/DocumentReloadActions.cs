using System;
using System.Threading.Tasks;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>Re-pointing the viewer after the document's structure changes.</summary>
internal sealed class DocumentReloadActions
{
    private readonly MainWindowViewModel _vm;
    private readonly OpenDocument _document;
    private long _mutationVersion;

    internal DocumentReloadActions(MainWindowViewModel vm, OpenDocument document)
    {
        _vm = vm;
        _document = document;
    }

    internal async Task RefreshAfterDocumentMutationAsync()
    {
        await ReloadPdfCoreDocumentFromCurrentDocumentAsync();
        _vm.Navigation.ReapplyFitModeIfNeeded();
        _document.RaisePropertyChanged(nameof(OpenDocument.PageCount));
        _vm.RefreshAnnotationInventory();
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.StatusBarText));
    }

    internal Task ReloadPdfCoreDocumentFromCurrentDocumentAsync()
    {
        var current = _vm._documentService.GetCurrentDocument();
        if (current == null)
            return Task.CompletedTask;

        if (!ReferenceEquals(current, _document.Pdf))
            _document.Pdf = current;

        _vm.RaiseDocumentStructureChanged();

        _vm.CurrentPageIndex = Math.Clamp(_vm.CurrentPageIndex, 0, Math.Max(0, _vm._documentService.PageCount - 1));
        var mutationVersion = System.Threading.Interlocked.Increment(ref _mutationVersion);
        if (!string.IsNullOrWhiteSpace(_document.WorkingPath))
        {
            _vm.StartThumbnailSession(
                _document.WorkingPath,
                _document.Pdf!,
                cacheSalt: $"memory-version-{mutationVersion}");
        }
        else
        {
            _vm.ResetThumbnailSession();
        }

        _vm._textIndexSession.Start(_document.Pdf!);

        _vm.RefreshCurrentPageBindings();
        return Task.CompletedTask;
    }
}
