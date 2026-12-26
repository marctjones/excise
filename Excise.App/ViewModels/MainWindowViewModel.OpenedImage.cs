using System;
using System.IO;
using System.Threading.Tasks;
using Excise.App.Services;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>An image opened as a document (#2380): the app works on a converted copy and shows the image's name.</summary>
internal partial class MainWindowViewModel
{
    internal OpenedImage? _openedImage;

    /// <summary>The file the user opened or saved: the image, not its converted copy.</summary>
    internal string DocumentPath => _openedImage?.ImagePath ?? _currentFilePath;

    /// <summary>Where the names and folders of new files come from: the image's own, as a PDF.</summary>
    internal string SuggestionPath => _openedImage is { } opened
        ? Path.ChangeExtension(opened.ImagePath, ".pdf")
        : _currentFilePath;

    /// <summary>The PDF to load for <paramref name="filePath"/>: itself, or an image's converted copy.</summary>
    internal async Task<string> ResolveWorkingPdfAsync(string filePath)
    {
        if (!ImagePages.IsImage(filePath))
            return filePath;
        var opened = await Task.Run(() => OpenedImage.Create(filePath));
        _openedImage = opened;
        _currentFilePath = opened.PdfPath;
        FileState.IsTemporaryCopy = true;
        this.RaisePropertyChanged(nameof(DocumentName));
        this.RaisePropertyChanged(nameof(SaveButtonText));
        return opened.PdfPath;
    }

    internal void ReleaseOpenedImage(OpenedImage? opened)
    {
        if (ReferenceEquals(opened, _openedImage))
            _openedImage = null;
        opened?.Dispose();
    }
}
