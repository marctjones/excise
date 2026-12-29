using System.Threading.Tasks;

namespace Excise.App.ViewModels;

/// <summary>
/// What <see cref="HiddenTextRevealViewModel"/> needs from the window's view-model: whether a
/// document is open, the file it scans (fresh from disk), and the page it scans.
/// </summary>
internal interface IHiddenTextHost
{
    bool IsDocumentLoaded { get; }
    string CurrentFilePath { get; }
    int CurrentPageIndex { get; }

    /// <inheritdoc cref="Services.PdfDocumentService.WaitForAllPagesAsync"/>
    Task WaitForAllPagesAsync();
}
