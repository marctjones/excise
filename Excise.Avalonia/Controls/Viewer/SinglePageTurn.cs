using System;
using System.Collections.Generic;
using System.Linq;
using global::Avalonia;
using global::Avalonia.Controls;
using global::Avalonia.Threading;
using static Excise.Avalonia.Controls.PdfViewerControl;
using Excise.Core.Localization;
using Excise.Objects.Localization;

namespace Excise.Avalonia.Controls;

/// <summary>
/// The turn to another page where one page shows at a time: the page on screen stays until the next one is
/// drawn, so that no turn shows a white page. Also the one owner of the viewer's loading and error state.
/// </summary>
internal sealed class SinglePageTurn(ContinuousPageView view, ContinuousSlotLayout layout)
{
    /// <summary>The page being drawn before it takes the place of the one on screen, or null.</summary>
    internal PdfPageSlot? Awaited { get; private set; }

    // How far into the page to show it; null leaves the scroll position as it is.
    private double? _fraction;

    /// <summary>Show a page, once it is drawn.</summary>
    internal void To(int pageNumber, double? fraction)
    {
        if (layout.Slots is not { } slots || pageNumber < 1 || pageNumber > slots.Count)
            return;
        var slot = slots[pageNumber - 1];
        _fraction = fraction ?? (ReferenceEquals(slot, Awaited) ? _fraction : null);
        view.Viewer.SetError(null);
        if (ReferenceEquals(slot, layout.Only))
        {
            Awaited = null;
            GoToFraction(slot);
        }
        else
        {
            Awaited = slot;
            ShowIfDrawn();
        }
        view.RenderVisibleContinuousTiles();
        ReportLoading();
    }

    /// <summary>The page list was rebuilt around a page that stays on screen until <paramref name="slot"/> is drawn.</summary>
    internal void Await(PdfPageSlot? slot)
    {
        Awaited = slot;
        _fraction = null;
    }

    /// <summary>A part of a page was drawn: turn to it if nothing of what will show is missing.</summary>
    internal void ShowIfDrawn()
    {
        if (Awaited is not { } slot)
            return;
        // With nothing on screen yet, there is nothing to keep.
        if (layout.Only?.Bitmap != null && !IsDrawn(slot))
            return;
        if (layout.Only?.FormFieldControls.OfType<Button>().FirstOrDefault(b => b.IsPressed) is { } pressed)
        {
            // A click needs its release on the input it started on.
            pressed.PropertyChanged -= ShowOnceReleased; // every part drawn asks
            pressed.PropertyChanged += ShowOnceReleased;
            return;
        }
        Show();
    }

    private void ShowOnceReleased(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != Button.IsPressedProperty)
            return;
        ((Button)sender!).PropertyChanged -= ShowOnceReleased;
        Dispatcher.UIThread.Post(ShowIfDrawn);
    }

    /// <summary>Turn now, drawn or not.</summary>
    internal void Show()
    {
        if (Awaited is not { } slot)
            return;
        Awaited = null;
        // The same page, drawn again after an edit: the field being filled in is still on the drawing that
        // leaves, so its focus, and what is typed in it, go to its new input here.
        var focused = layout.Only?.PageNumber == slot.PageNumber
            ? FormFieldInputFactory.CaptureFocus(layout.Only.FormFieldControls)
            : null;
        if (focused is { PendingText: null }) // a box left commits what is typed in it
            view.Viewer.HoldFocus();
        view.Pipeline.ShowOnly(slot);
        if (focused != null)
        {
            view.SyncContinuousSlotFormFields(slot);
            FormFieldInputFactory.RestoreFocus(slot.FormFieldControls, focused);
        }
        GoToFraction(slot);
        ReportLoading();
    }

    private void GoToFraction(PdfPageSlot slot)
    {
        if (_fraction is { } fraction)
            view.Position.GoTo(slot.PageNumber, fraction);
        _fraction = null;
    }

    /// <summary>Where the scroller will stand when the awaited page is on screen.</summary>
    internal Vector OffsetOnAwaited() => Awaited is { } slot ? OffsetOn(slot, _fraction) : default;

    /// <summary>Where the scroller will stand after a turn to <paramref name="slot"/>: where it is, as far as the page goes.</summary>
    internal Vector OffsetOn(PdfPageSlot slot, double? fraction = null)
    {
        var scroller = view.ContinuousScrollViewer;
        var y = fraction is { } f ? slot.TopDip + (f * slot.DisplayHeight) : scroller.Offset.Y;
        return new Vector(
            Math.Clamp(scroller.Offset.X, 0, Math.Max(0, slot.RowWidthDip - scroller.Viewport.Width)),
            Math.Clamp(y, 0, Math.Max(0, slot.TopDip + slot.RowHeightDip - scroller.Viewport.Height)));
    }

    private bool IsDrawn(PdfPageSlot slot)
    {
        var dpi = view.ContinuousRenderDpi;
        return RequiredTileCells(slot.DisplayWidth, slot.DisplayHeight, slot.TopDip, OffsetOnAwaited(),
                view.ContinuousScrollViewer.Viewport, ContinuousTileQuantumDip, ContinuousTileOverscanDip, view.SlotLeftInItems(slot))
            .All(cell => view.Tiles.Peek(CellKey(slot.PageNumber, dpi, slot.DisplayWidth, slot.DisplayHeight, cell)) != null);
    }

    /// <summary>
    /// A drawing of part of a page ended. If the page still lacks what was to be drawn, it can't be: turn to it
    /// as it is, rather than stay on another page.
    /// </summary>
    internal void OnDrawingEnded(int pageNumber, IReadOnlyList<(GridCell Cell, ContinuousTileKey Key)> cells, Exception? failure)
    {
        if (layout.Only == null || pageNumber != view.CurrentPage)
            return;
        if (failure != null)
            view.Viewer.SetError(MessageText.Format(Messages.FailedToRenderPage, failure.Message));
        if (Awaited?.PageNumber == pageNumber
            && cells.Any(c => view.Schedule.RequiredKeys.Contains(c.Key) && view.Tiles.Peek(c.Key) == null))
            Show();
        ReportLoading();
    }

    /// <summary>
    /// The viewer is loading while the page shown is not the current one, or is not drawn for its size.
    /// Scrolling through all pages never counts as loading.
    /// </summary>
    internal void ReportLoading() =>
        view.Viewer.SetLoading(layout.Only is { } only && view.Document != null && !view.Detached && !view.Viewer.HasError
            && (Awaited != null || !ContinuousViewPipeline.SlotCompositeIsCurrent(only, view.ContinuousRenderDpi)));
}
