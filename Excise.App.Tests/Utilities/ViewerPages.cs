using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using Excise.Avalonia.Controls;

namespace Excise.App.Tests.Utilities;

/// <summary>The current page as the viewer shows it, in either layout, for a test that clicks or drags on it.</summary>
internal static class ViewerPages
{
    /// <summary>
    /// A canvas over the current page, in its viewer DIPs (page points × 120 / 72, before the zoom). Translate a
    /// point of it to the window to aim at the page.
    /// </summary>
    internal static Canvas PageCanvas(this PdfViewerControl viewer) =>
        viewer.ViewMode == PdfViewMode.SinglePage
            ? viewer.SinglePagePart.OverlayCanvas
            : viewer.ContinuousPart.OverlayOn(viewer.CurrentPage)
              ?? throw new InvalidOperationException($"the viewer has no page {viewer.CurrentPage}");

    /// <summary>What is drawn over the current page in one layer.</summary>
    internal static Canvas PageLayerCanvas(this PdfViewerControl viewer, PageLayer layer) =>
        viewer.Pointer.Mapping.ActiveHitSurface.LayerOn(viewer.CurrentPage, layer)
        ?? throw new InvalidOperationException($"the viewer has no page {viewer.CurrentPage}");

    /// <summary>What scrolls the pages of the view on screen.</summary>
    internal static ScrollViewer Scroller(this PdfViewerControl viewer) =>
        viewer.ViewMode == PdfViewMode.SinglePage
            ? viewer.SinglePagePart.PdfScrollViewer
            : viewer.ContinuousPart.ContinuousScrollViewer;

    /// <summary>
    /// Wait until the current page is drawn and laid out. Before that a point of the page translates to the
    /// wrong place in the window.
    /// </summary>
    internal static async Task WaitForPageShownAsync(
        Window window, PdfViewerControl viewer, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(30));
        while (true)
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            if (IsPageShown(viewer))
            {
                window.UpdateLayout();
                return;
            }
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException(
                    $"page {viewer.CurrentPage} not shown: loading={viewer.IsLoading} {viewer.ContinuousPart.ContinuousDiagnostics()}");
            await Task.Delay(25);
        }
    }

    private static bool IsPageShown(PdfViewerControl viewer)
    {
        if (viewer.IsLoading)
            return false;
        if (viewer.ViewMode == PdfViewMode.SinglePage)
            return viewer.SinglePagePart.PdfImage.Source != null && viewer.SinglePagePart.SinglePagePlaceholderForTests == null
                && viewer.SinglePagePart.ZoomHost.Bounds is { Width: > 0, Height: > 0 };
        var view = viewer.ContinuousPart;
        return view.PendingContinuousPage is null && view.PendingZoomAnchorPage == 0 && !view.SlotLayoutAwaitingMeasure
            && view.Slots is { } slots && viewer.CurrentPage <= slots.Count && slots[viewer.CurrentPage - 1].Bitmap != null;
    }
}
