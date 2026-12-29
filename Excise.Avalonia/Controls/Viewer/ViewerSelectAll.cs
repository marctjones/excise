namespace Excise.Avalonia.Controls;

/// <summary>Select All Text (#1814).</summary>
internal sealed class ViewerSelectAll
{
    private readonly PdfViewerControl _viewer;

    internal ViewerSelectAll(PdfViewerControl viewer) => _viewer = viewer;

    /// <summary>
    /// Select every letter of one page and report it exactly as a finished drag would, so the
    /// highlight, <see cref="PdfViewerControl.TextSelected"/> and everything downstream of it (Copy, Highlight,
    /// Redact Selection) treat it as an ordinary selection.
    /// </summary>
    internal bool SelectAllText(int pageNumber = 0)
    {
        if (_viewer.Document == null) return false;
        _viewer.SelectedAnnotation = null;
        if (_viewer.ViewMode == PdfViewMode.SinglePage)
            pageNumber = 0; // the page shown
        else if (pageNumber <= 0)
            pageNumber = _viewer.ContextMenuPageNumber;
        return _viewer.ContinuousPart.SelectAll(pageNumber);
    }
}
