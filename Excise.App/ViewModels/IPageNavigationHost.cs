using PdfCoreDocument = Excise.Core.Document.PdfDocument;

namespace Excise.App.ViewModels;

/// <summary>
/// What <see cref="PageNavigationViewModel"/> needs from the window's view-model: the open
/// document, and a callback around each page change so the window can refresh the state it
/// derives from the current page. Kept this small so navigation and zoom are testable without
/// the rest of the window (#2381).
/// </summary>
internal interface IPageNavigationHost
{
    PdfCoreDocument? PdfCoreDocument { get; }
    int TotalPages { get; }

    /// <summary>Pages shown side by side (#2313): 2 in the two-page continuous view, else 1. Fit Width and Fit Page fit them all.</summary>
    int PagesAcross { get; }

    /// <summary>Degrees the reader has turned the view (#2324); Fit Width and Fit Page fit the page as shown.</summary>
    int ShownViewRotation { get; }

    /// <summary>Called before the current page changes.</summary>
    void OnCurrentPageIndexChanging();

    /// <summary>Called after the current page changed.</summary>
    void OnCurrentPageIndexChanged();

    /// <summary>Called after the zoom level changed.</summary>
    void OnZoomLevelChanged();
}
