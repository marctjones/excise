using System;
using System.Collections.Generic;
using System.Linq;
using global::Avalonia;
using global::Avalonia.Controls;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Keeps the rows of the continuous view's page list where <see cref="ContinuousSlotLayout"/> says they stand.
/// Hit testing, tiles and navigation all go by the slots. The list's stock <see cref="VirtualizingStackPanel"/>
/// places a row it comes to by a jump from the average height of the rows it had on screen. In a document with
/// pages of different sizes another page then stood in view, away from its slot, and stayed white.
/// </summary>
internal sealed class ContinuousPagePlacement(ContinuousPageView view, ContinuousSlotLayout layout)
{
    private bool _placing;

    /// <summary>
    /// The list is as high as its slots, not as high as the panel estimates. A lower estimate would stop a
    /// scroll before the last pages, and a higher one would let it go past them.
    /// </summary>
    internal void SizeList() =>
        view.ContinuousItems.Height = layout is { Only: null, Slots.Count: > 0 } ? layout.ContentHeight() : double.NaN;

    /// <summary>
    /// After a layout pass and before the frame is drawn: if the rows in view don't stand where their slots say,
    /// have the panel start again from the row that belongs at the scroll position. From there on it places rows by
    /// their measured heights, so this runs after a jump, not while scrolling.
    /// </summary>
    internal void PlaceRowsInView()
    {
        if (_placing || layout.Only != null || view.ContinuousItems is not { IsEffectivelyVisible: true, ItemsSource: IReadOnlyList<object> rows } items
            || layout.Slots is not { Count: > 0 } slots || InPlace())
            return;

        var top = view.ContinuousScrollViewer.Offset.Y;
        var slot = slots.LastOrDefault(s => s.TopDip <= top) ?? slots[0];
        var index = Enumerable.Range(0, rows.Count).First(i => ReferenceEquals(rows[i], RowOf(slot)));
        _placing = true;
        try
        {
            // The panel leaves a row that it already shows where it is. Going to a row out of view first makes it
            // let go of this one. Giving the list its rows again would too, but takes the focus from a form field.
            if (items.ContainerFromIndex(index) != null)
                StartFrom(items, items.ContainerFromIndex(0) == null ? 0 : rows.Count - 1, top);
            StartFrom(items, index, slot.TopDip);
        }
        finally
        {
            _placing = false;
        }
    }

    /// <summary>
    /// The panel lays its rows out from the row it is asked to bring into view, starting at where that row stands
    /// when it asks the scroller to show it. So the row is put in its place at that moment, and the scroll position,
    /// which is already right, stays.
    /// </summary>
    private static void StartFrom(ItemsControl items, int index, double top)
    {
        void Place(object? sender, RequestBringIntoViewEventArgs e)
        {
            e.Handled = true;
            if (e.TargetObject is Control row)
                row.Arrange(new Rect(0, top, items.Bounds.Width, row.DesiredSize.Height));
        }

        items.AddHandler(Control.RequestBringIntoViewEvent, Place);
        try
        {
            items.ScrollIntoView(index);
        }
        finally
        {
            items.RemoveHandler(Control.RequestBringIntoViewEvent, Place);
        }
    }

    // The rows in view stand one below the other, so the first tells for all.
    private bool InPlace() =>
        view.RealizedSlots().FirstOrDefault() is not { } first
        || view.ContinuousItems.ContainerFromItem(RowOf(first)) is not { } container
        || Math.Abs(container.Bounds.Y - first.TopDip) < 1;

    private static object RowOf(PdfPageSlot slot) => slot.Row is { } row ? row : slot;
}
