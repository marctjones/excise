using Avalonia;
using Avalonia.Controls;

namespace Excise.Avalonia.Controls;

/// <summary>
/// The viewer reacts to visibility, document, zoom, mode, selection, path and
/// annotation-display changes (#2814). The override stays on
/// <see cref="PdfViewerControl"/> and forwards here.
/// </summary>
internal sealed class ViewerPropertyReactions
{
    private readonly PdfViewerControl _viewer;

    internal ViewerPropertyReactions(PdfViewerControl viewer) => _viewer = viewer;

    internal void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        // #2346: the viewer is hidden until a document loads, and Avalonia 12.2 can
        // arrange it while hidden. That records the slot and marks the arrange valid
        // without setting Bounds. When IsVisible turns true while the measure is
        // already invalid, Avalonia's own InvalidateMeasure is a no-op, the arrange
        // stays "valid", the parent re-arranges with the same rect and the arrange is
        // skipped: the viewer keeps 0x0 bounds and no page is ever drawn.
        if (change.Property == Visual.IsVisibleProperty && change.GetNewValue<bool>())
            _viewer.InvalidateArrange();

        if (change.Property == PdfViewerControl.DocumentProperty || change.Property == PdfViewerControl.ZoomLevelProperty ||
            change.Property == PdfViewerControl.InteractionModeProperty || change.Property == PdfViewerControl.ViewModeProperty ||
            change.Property == PdfViewerControl.ShowAnnotationsProperty || change.Property == PdfViewerControl.ShowCommentAnnotationsProperty)
            _viewer.HideLockBadge();

        if (change.Property == PdfViewerControl.DocumentProperty || change.Property == PdfViewerControl.InteractionModeProperty)
            _viewer.SelectedAnnotation = null;
        if (change.Property == PdfViewerControl.SelectedAnnotationProperty)
        {
            var (before, now) = change.GetOldAndNewValue<PageAnnotation?>();
            _viewer.OnSelectedAnnotationChanged(before, now);
        }

        if (change.Property == PdfViewerControl.DocumentProperty ||
            change.Property == PdfViewerControl.InteractionModeProperty ||
            change.Property == PdfViewerControl.PathCaptureKindProperty)
        {
            _viewer.Pointer.Tool.Cancel();
        }

        // Turning the page ends a path being clicked out, on the page it was drawn on.
        // Scrolling past a page does not: the path is on its page still.
        if (change.Property == PdfViewerControl.CurrentPageProperty && !_viewer.PageFollowsScroll)
            _viewer.Pointer.Tool.OnPageTurned();

        // Toggling annotations changes the PIXELS, so cached page bands are
        // stale. Without this the setting appears to do nothing until something
        // else happens to invalidate the cache — which is how a toggle ends up
        // reported as "doesn't work" when the renderer is fine.
        if (change.Property == PdfViewerControl.ShowAnnotationsProperty
            || change.Property == PdfViewerControl.ShowCommentAnnotationsProperty
            || change.Property == PdfViewerControl.ShowFieldAndLinkAnnotationsProperty
            || change.Property == PdfViewerControl.RevealHiddenAnnotationsProperty
            || change.Property == PdfViewerControl.ShowExtendedOptionalContentProperty
            || change.Property == PdfViewerControl.HighlightFormFieldsProperty)
        {
            _viewer.ContinuousPart.InvalidateContinuousCache();
            _viewer.SinglePagePart.InvalidateSinglePageLookAhead();
            _viewer.InvalidateVisual();
            // #1473: no hidden single-page render in continuous view; the switch
            // to single-page renders with the new annotation settings. The
            // single-page cache is keyed by page and DPI only, so drop it here
            // or that switch would show bitmaps rendered with the old settings.
            // Dropping it disposes the bitmap the hidden Image may still show.
            if (_viewer.ViewMode == PdfViewMode.Continuous)
            {
                _viewer.InvalidatePageCache();
                _viewer.ClearDisplay();
                // The pages on screen lost their pixels above, and nothing else asks for new
                // ones until the reader scrolls: marking text left them blank (#2738).
                _viewer.ContinuousPart.RenderVisibleContinuousTiles();
            }
            else
            {
                // The same key problem in single-page view: without the drop,
                // the re-render is a cache hit on the bitmap rendered with the
                // old settings (#2088: entering redaction mode kept showing the
                // §14.6 render). As OnRenderVersionChanged does.
                _viewer.InvalidatePageCache();
                _ = _viewer.RenderCurrentPageAsync();
            }
        }
    }
}
