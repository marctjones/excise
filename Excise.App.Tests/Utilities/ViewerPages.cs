using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.App.Tests.Utilities;

/// <summary>The current page as the viewer shows it, in either layout, for a test that clicks or drags on it.</summary>
internal static class ViewerPages
{
    /// <summary>
    /// A canvas over the current page, in its viewer DIPs (page points × 120 / 72, before the zoom). Translate a
    /// point of it to the window to aim at the page.
    /// </summary>
    internal static Canvas PageCanvas(this PdfViewerControl viewer)
    {
        var canvas = viewer.ContinuousPart.OverlayOn(viewer.CurrentPage)
            ?? throw new InvalidOperationException($"the viewer has no page {viewer.CurrentPage}");
        // It is made on first use, and has no size before it is laid out.
        TopLevel.GetTopLevel(viewer)?.UpdateLayout();
        return canvas;
    }

    /// <summary>How many DIPs of the window one of <see cref="PageCanvas"/> is.</summary>
    internal static double PageCanvasScale(this PdfViewerControl viewer) =>
        viewer.ContinuousPart.OverlayOn(viewer.CurrentPage)!.Scale;

    /// <summary>What is drawn over the current page in one layer.</summary>
    internal static Canvas PageLayerCanvas(this PdfViewerControl viewer, PageLayer layer) =>
        viewer.ContinuousPart.LayerOn(viewer.CurrentPage, layer)
        ?? throw new InvalidOperationException($"the viewer has no page {viewer.CurrentPage}");

    /// <summary>What scrolls the pages of the view on screen.</summary>
    internal static ScrollViewer Scroller(this PdfViewerControl viewer) =>
        viewer.ContinuousPart.ContinuousScrollViewer;

    /// <summary>The current page in the page list, or null while no document is open.</summary>
    internal static PdfPageSlot? PageSlot(this PdfViewerControl viewer) =>
        viewer.ContinuousPart.ContinuousSlots is { } slots && viewer.CurrentPage >= 1 && viewer.CurrentPage <= slots.Count
            ? slots[viewer.CurrentPage - 1]
            : null;

    /// <summary>What is drawn of the current page, or null while nothing is.</summary>
    internal static WriteableBitmap? DrawnPart(this PdfViewerControl viewer) => viewer.PageSlot()?.Bitmap;

    private static readonly ConditionalWeakTable<WriteableBitmap, WriteableBitmap> Pictures = new();

    /// <summary>
    /// The current page as a picture of the whole page, white where the view has not drawn it because it is out
    /// of sight. Null while nothing is drawn.
    /// </summary>
    internal static unsafe WriteableBitmap? PagePicture(this PdfViewerControl viewer)
    {
        if (viewer.PageSlot() is not { Bitmap: { } drawn } slot)
            return null;
        return Pictures.GetValue(drawn, _ =>
        {
            var scale = drawn.PixelSize.Width / slot.TileDisplayWidth;
            var size = new PixelSize((int)Math.Ceiling(Math.Round(slot.DisplayWidth * scale, 3)), (int)Math.Ceiling(Math.Round(slot.DisplayHeight * scale, 3)));
            var picture = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            using var from = drawn.Lock();
            using var to = picture.Lock();
            new Span<byte>((void*)to.Address, to.RowBytes * size.Height).Fill(0xFF);
            int left = (int)Math.Round(slot.TileDisplayX * scale), top = (int)Math.Round(slot.TileDisplayY * scale);
            var width = Math.Min(from.Size.Width, size.Width - left);
            for (var y = 0; y < Math.Min(from.Size.Height, size.Height - top); y++)
                new Span<uint>((byte*)from.Address + ((long)y * from.RowBytes), width)
                    .CopyTo(new Span<uint>((byte*)to.Address + ((long)(y + top) * to.RowBytes), size.Width)[left..]);
            return picture;
        });
    }

    private static Control? PageContainer(PdfViewerControl viewer) =>
        viewer.ContinuousPart.ContinuousItems?.GetRealizedContainers()
            .FirstOrDefault(c => (c.DataContext as PdfPageSlot)?.PageNumber == viewer.CurrentPage);

    /// <summary>The rectangles of the text selection on the current page.</summary>
    internal static IReadOnlyList<Rectangle> SelectionRectangles(this PdfViewerControl viewer) =>
        PageContainer(viewer)?.GetVisualDescendants().OfType<Rectangle>()
            .Where(r => r.DataContext is PdfSelectionHighlight).ToList() ?? [];

    /// <summary>The inputs of the form fields on the current page.</summary>
    internal static IReadOnlyList<Control> FormInputs(this PdfViewerControl viewer) =>
        viewer.PageSlot()?.FormFieldControls ?? (IReadOnlyList<Control>)[];

    /// <summary>The layer with the search highlights of the current page.</summary>
    internal static SearchHighlightLayer SearchLayer(this PdfViewerControl viewer) =>
        PageContainer(viewer)?.GetVisualDescendants().OfType<SearchHighlightLayer>().Single()
        ?? throw new InvalidOperationException($"page {viewer.CurrentPage} is not on screen");

    /// <summary>
    /// Where a part of one visual is on another. It goes through the window, because TranslatePoint between two
    /// siblings applies the scale of the second before the offset of the first.
    /// </summary>
    internal static Rect Place(Visual visual, Rect part, Visual on)
    {
        var top = TopLevel.GetTopLevel(visual) ?? throw new InvalidOperationException($"{visual} is not on screen");
        Point At(Point point) => top.TranslatePoint(visual.TranslatePoint(point, top)!.Value, on)!.Value;
        return new Rect(At(part.TopLeft), At(part.BottomRight));
    }

    /// <summary>Where something drawn on the page is on <see cref="PageCanvas"/>.</summary>
    internal static Rect OnPageCanvas(this PdfViewerControl viewer, Visual visual) =>
        Place(visual, new Rect(visual.Bounds.Size), viewer.PageCanvas());

    /// <summary>Where a rectangle in content points of the current page is on <see cref="PageCanvas"/>.</summary>
    internal static Rect OnPageCanvas(this PdfViewerControl viewer, PdfRectangle rect) =>
        viewer.PageRectToOverlay(PdfPageRect.FromContentPoints(viewer.CurrentPage, rect));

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
        var view = viewer.ContinuousPart;
        if (view.ShownAlone is { } only && only.PageNumber != viewer.CurrentPage)
            return false;
        return view.PendingContinuousPage is null && view.PendingZoomAnchorPage == 0 && !view.SlotLayoutAwaitingMeasure
            && view.Slots is { } slots && viewer.CurrentPage <= slots.Count && slots[viewer.CurrentPage - 1].Bitmap != null;
    }
}
