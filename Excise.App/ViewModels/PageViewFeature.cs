using System.Reactive.Disposables;
using Excise.App.Services;
using PdfCoreDocument = Excise.Core.Document.PdfDocument;

namespace Excise.App.ViewModels;

/// <summary>
/// The pages on screen: which one, how large, in which layout and turned which way, the outline that leads to
/// them, and what the viewer is asked to do when the document under it changes.
/// </summary>
internal sealed class PageViewFeature : IPageNavigationHost
{
    private readonly FeatureContext _context;
    private readonly DocumentViewportSession _viewport = new();
    private int _keptHistory;

    internal PageViewFeature(FeatureContext context, PdfTextExtractionService textExtraction)
    {
        _context = context;
        var document = context.Document;
        Placing = new PlacementActions(context.DocumentService, context.Lifecycle);
        Navigation = new PageNavigationViewModel(_viewport, context.Settings, context.Logger, this);
        Layout = new PageLayoutActions(_viewport, Navigation);
        ViewTurn = new ViewRotationActions(document, context.Tool, Placing, Navigation);
        FullScreen = new FullScreenMode(document, context.Toasts);
        Display = new PageDisplayOptions(context.Tool, context.Marks);
        Outline = new DocumentOutline(context.Logger);
        OutlineJump = new OutlineJumpActions(context.Logger, document, Navigation, textExtraction);
    }

    internal PageNavigationViewModel Navigation { get; }

    internal PageLayoutActions Layout { get; }

    internal ViewRotationActions ViewTurn { get; }

    internal FullScreenMode FullScreen { get; }

    internal PageDisplayOptions Display { get; }

    internal PlacementActions Placing { get; }

    internal DocumentOutline Outline { get; }

    internal OutlineJumpActions OutlineJump { get; }

    internal ViewerRequests Viewer { get; } = new();

    internal event EventHandler? CurrentPageChanging;

    internal event EventHandler? CurrentPageChanged;

    internal event EventHandler? ZoomChanged;

    /// <summary>
    /// The current page shows something else now, although its number may be the same: what is derived from
    /// it has to be read again. Same-page viewer feedback must not raise it, because that loses the selection.
    /// </summary>
    internal event EventHandler? CurrentPageRefreshed;

    internal void RefreshCurrentPage() => CurrentPageRefreshed?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// The page a command acts on, 0-based: the one right-clicked (#1817), else the one filling the viewport
    /// (#1650), else the current page.
    /// </summary>
    internal int CommandTargetPageIndex
    {
        get
        {
            var pages = Math.Max(1, _context.Document.PageCount);
            if (_context.ContextMenu.PageNumber is >= 1 and var clicked && clicked <= pages)
                return clicked - 1;
            return Viewer.MostVisiblePageProvider?.Invoke() is { } shown && shown >= 1 && shown <= pages
                ? shown - 1
                : Navigation.CurrentPageIndex;
        }
    }

    /// <summary>
    /// #2314: page indices of another document, or of reordered pages, mean nothing in the back and forward
    /// history, unless a page move renumbered them first (#2388).
    /// </summary>
    internal void ForgetHistoryOfOtherPages()
    {
        if (_keptHistory == 0)
            Navigation.ClearHistory();
    }

    /// <summary>
    /// Renumbers the back and forward history for a page move, and keeps it while the document reloads
    /// (until the result is disposed) instead of clearing it (#2388).
    /// </summary>
    internal IDisposable KeepNavigationHistory(Func<int, int> map)
    {
        Navigation.RemapHistory(map);
        _keptHistory++;
        return Disposable.Create(() => _keptHistory--);
    }

    PdfCoreDocument? IPageNavigationHost.PdfCoreDocument => _context.Document.Pdf;

    int IPageNavigationHost.TotalPages => _context.Document.PageCount;

    int IPageNavigationHost.PagesAcross => Layout.PagesAcross;

    int IPageNavigationHost.ShownViewRotation => ViewTurn.ShownViewRotation;

    void IPageNavigationHost.OnCurrentPageIndexChanging() => CurrentPageChanging?.Invoke(this, EventArgs.Empty);

    void IPageNavigationHost.OnCurrentPageIndexChanged() => CurrentPageChanged?.Invoke(this, EventArgs.Empty);

    void IPageNavigationHost.OnZoomLevelChanged() => ZoomChanged?.Invoke(this, EventArgs.Empty);
}
