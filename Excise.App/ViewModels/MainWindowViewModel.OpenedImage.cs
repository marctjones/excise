using System.Threading.Tasks;
using Excise.App.Services;

namespace Excise.App.ViewModels;

/// <summary>An image opened as a document (#2380): the app works on a converted copy and shows the image's name.</summary>
internal partial class MainWindowViewModel
{
    internal OpenedImage? _openedImage
    {
        get => OpenedImageOwner.Opened;
        set => OpenedImageOwner.Opened = value;
    }

    /// <summary>The file the user opened or saved: the image, not its converted copy.</summary>
    internal string DocumentPath => OpenedImageOwner.DocumentPath;

    /// <summary>Where the names and folders of new files come from: the image's own, as a PDF.</summary>
    internal string SuggestionPath => OpenedImageOwner.SuggestionPath;

    /// <summary>The PDF to load for <paramref name="filePath"/>: itself, or an image's converted copy.</summary>
    internal Task<string> ResolveWorkingPdfAsync(string filePath) => OpenedImageOwner.ResolveWorkingPdfAsync(filePath);

    internal void ReleaseOpenedImage(OpenedImage? opened) => OpenedImageOwner.Release(opened);
}
