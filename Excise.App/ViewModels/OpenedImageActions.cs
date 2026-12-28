using System.IO;
using System.Threading.Tasks;
using Excise.App.Services;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>An image opened as a document (#2380).</summary>
internal sealed class OpenedImageActions
{
    private readonly MainWindowViewModel _vm;

    internal OpenedImageActions(MainWindowViewModel vm) => _vm = vm;

    internal OpenedImage? Opened { get; set; }

    internal string DocumentPath => Opened?.ImagePath ?? _vm.CurrentFilePath;

    internal string SuggestionPath => Opened is { } opened
        ? Path.ChangeExtension(opened.ImagePath, ".pdf")
        : _vm.CurrentFilePath;

    internal async Task<string> ResolveWorkingPdfAsync(string filePath)
    {
        if (!ImagePages.IsImage(filePath))
            return filePath;
        var opened = await Task.Run(() => OpenedImage.Create(filePath));
        Opened = opened;
        _vm._currentFilePath = opened.PdfPath;
        _vm.FileState.IsTemporaryCopy = true;
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.DocumentName));
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.SaveButtonText));
        return opened.PdfPath;
    }

    internal void Release(OpenedImage? opened)
    {
        if (ReferenceEquals(opened, Opened))
            Opened = null;
        opened?.Dispose();
    }
}
