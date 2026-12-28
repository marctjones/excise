namespace Excise.Avalonia.Controls;

/// <summary>Dropping cached page pictures and rebuilding after a structure change.</summary>
internal sealed class ViewerPageRefresh
{
    private readonly PdfViewerControl _viewer;

    internal ViewerPageRefresh(PdfViewerControl viewer) => _viewer = viewer;

    internal void InvalidatePageCache()
    {
        _viewer.SinglePagePart.InvalidateCache();

        // #1794: a sticky-note edit or drag-to-move mutates an existing
        // annotation's /Rect/Contents on the SAME PdfAnnotation-owning
        // PdfDocument instance in place — the annotation cache holds
        // PdfAnnotation wrappers whose Rect/Contents were captured at parse
        // time, so a stale entry here would hit-test a moved note at its OLD
        // position (or an edited one with its OLD text) until the next
        // unrelated cache-clearing event. Content edits invalidating prior
        // renders is exactly this case, even in single-page view where
        // RefreshContinuousLayout's own clear is a no-op.
        _viewer.PageCaches.ClearAnnotations();

        // An added, edited or deleted comment changes what the automation tree
        // announces (#2406). Null, and free, without an automation client.
        _viewer.AutomationProperties.NotifyPageTextChanged();
    }

    internal void RefreshAfterStructureChange()
    {
        _viewer.RememberFocusedFormField();
        _viewer.RefreshContinuousLayout();
        _viewer.PageCaches.Clear(); // the line above does so only in continuous view
        _viewer.RefreshSelectedAnnotation();
        if (_viewer.Document == null || _viewer.ViewMode != PdfViewMode.SinglePage)
            return;

        _viewer.SinglePagePart.ForgetLetterSelection();
        _viewer.ClearSelectionHighlight();
        _ = _viewer.RenderCurrentPageAsync();
    }
}
