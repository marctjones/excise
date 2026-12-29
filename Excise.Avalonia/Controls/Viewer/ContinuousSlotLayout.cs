using System;
using System.Collections.Generic;
using System.Linq;
using global::Avalonia.Layout;
using static Excise.Avalonia.Controls.PdfViewerControl;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Where each page stands at the current zoom, one below the other or alone in the view, and whether the
/// page list has measured that yet. It knows nothing of the scroller: <see cref="ContinuousScrollPosition"/> does.
/// </summary>
internal sealed class ContinuousSlotLayout
{
    internal List<PdfPageSlot>? Slots { get; private set; }

    /// <summary>The page shown where one page shows at a time; null where they follow each other.</summary>
    /// <remarks>Not in <see cref="Slots"/> when the list was rebuilt and the new page is not drawn yet.</remarks>
    internal PdfPageSlot? Only { get; private set; }

    /// <summary>The height that a page shown alone is centred in.</summary>
    private double _viewportHeight;

    // #2313: the two-page rows the page list shows, or null in the one-page layout.
    private List<PdfSpreadRow>? _rows;

    /// <summary>
    /// The slots were re-laid out (a new zoom, a rebuild) and no layout pass has measured
    /// them yet, so the scroller's extent is still the old layout's (#2393). Cleared by the
    /// page list's next LayoutUpdated. A navigation waits only while this is set: comparing
    /// the extent with the slots instead (the first #2393 fix) also deferred every page turn
    /// in a document of mixed page sizes, where the panel's extent is an estimate (#2416).
    /// </summary>
    internal bool AwaitsMeasure { get; private set; }

    /// <summary>The display's scale the slots were laid out for; a window can move to another display.</summary>
    internal double Scale { get; private set; } = 1;

    /// <summary>The page list was given <paramref name="slots"/>, to lay out at <paramref name="zoom"/>.</summary>
    internal void Replace(
        List<PdfPageSlot> slots, List<PdfSpreadRow>? rows, PdfPageSlot? only, double viewportHeight, double zoom, double scale)
    {
        Slots = slots;
        _rows = rows;
        Only = only;
        _viewportHeight = viewportHeight;
        ApplyZoom(zoom, scale);
    }

    internal void Clear()
    {
        Slots = null;
        _rows = null;
        Only = null;
    }

    /// <summary>Show another page alone.</summary>
    internal void ShowOnly(PdfPageSlot slot) => Only = slot;

    /// <summary>The view has another height: a page shown alone stays in its middle. False when nothing moved.</summary>
    internal bool Centre(double viewportHeight)
    {
        if (Only == null || _viewportHeight.Equals(viewportHeight))
            return false;
        _viewportHeight = viewportHeight;
        CentrePages();
        return true;
    }

    private void CentrePages()
    {
        // All of them: what a turn will show is worked out before the page is on screen.
        foreach (var slot in Slots!.Append(Only!))
            slot.PlaceAlone(Math.Max(0, Math.Floor((_viewportHeight - slot.DisplayHeight) / 2 * Scale) / Scale));
    }

    internal void Measured() => AwaitsMeasure = false;

    /// <summary>Place every slot at a zoom. The list keeps its old layout until its next layout pass.</summary>
    internal void ApplyZoom(double zoom, double scale)
    {
        if (Slots is not { } slots)
            return;
        AwaitsMeasure = true;
        Scale = scale;
        if (Only != null)
        {
            foreach (var slot in slots)
                slot.ApplyLayout(0, zoom);
            if (!slots.Contains(Only))
                Only.ApplyLayout(0, zoom);
            CentrePages();
            return;
        }
        if (_rows is { } rows)
        {
            ApplySpreadLayout(rows, zoom, scale);
            return;
        }

        double top = 0;
        foreach (var slot in slots)
        {
            slot.ApplyLayout(top, zoom);
            top += LaidOutHeight(slot.DisplayHeight, scale);
        }
    }

    /// <summary>
    /// The height a row takes in the page list, with the gap below it. Layout rounds both to whole screen pixels,
    /// and over hundreds of pages that adds up to more than a tile's overscan: the far pages stood lower than their
    /// slots said, and what was in view there was not drawn.
    /// </summary>
    private static double LaidOutHeight(double height, double scale) =>
        LayoutHelper.RoundLayoutValueUp(height, scale) + LayoutHelper.RoundLayoutValue(PageGapDip, scale);

    /// <summary>
    /// Lay out two-page rows (#2313): both columns as wide as the row's wider page, each page
    /// centred in its column and aligned to the row's top, the columns <see cref="PageGapDip"/>
    /// apart. Mirrors the row template in ContinuousPageView.axaml, which the hit test and
    /// the tile coverage rely on.
    /// </summary>
    internal static void ApplySpreadLayout(IReadOnlyList<PdfSpreadRow> rows, double zoom, double scale = 1)
    {
        double top = 0;
        foreach (var row in rows)
        {
            double column = 0;
            double height = 0;
            foreach (var slot in row.Slots)
            {
                slot.ApplyZoom(zoom);
                column = Math.Max(column, slot.DisplayWidth);
                height = Math.Max(height, slot.DisplayHeight);
            }

            row.ColumnWidth = column;
            var rowWidth = (2 * column) + PageGapDip;
            row.Left?.ApplyRowGeometry(top, height, (column - row.Left.DisplayWidth) / 2, rowWidth);
            row.Right?.ApplyRowGeometry(top, height, column + PageGapDip + ((column - row.Right.DisplayWidth) / 2), rowWidth);
            top += LaidOutHeight(height, scale);
        }
    }

    /// <summary>
    /// The scrolled content's width for the current slot layout: the widest row, or the
    /// viewport when every row is narrower (the rows are centred in it).
    /// </summary>
    internal double ContentWidth(double viewportWidth)
    {
        double widest = 0;
        if (Only != null)
            widest = Only.RowWidthDip;
        else if (Slots != null)
        {
            foreach (var slot in Slots)
                widest = Math.Max(widest, slot.RowWidthDip);
        }
        return Math.Max(widest, viewportWidth);
    }

    /// <summary>The scrolled content's height for the current slot layout.</summary>
    internal double ContentHeight()
    {
        if (Slots == null || Slots.Count == 0)
            return 0;
        if (Only != null)
            return Math.Max(_viewportHeight, Only.TopDip + Only.RowHeightDip);
        var last = Slots[^1];
        return last.TopDip + last.RowHeightDip + PageGapDip;
    }

    /// <summary>Project the live slots onto the pure vertical geometry the reading-anchor math uses.</summary>
    internal IReadOnlyList<SlotBox> Boxes()
    {
        if (Slots is not { } slots)
            return [];
        var boxes = new SlotBox[slots.Count];
        for (int i = 0; i < slots.Count; i++)
            boxes[i] = new SlotBox(slots[i].TopDip, slots[i].RowHeightDip);
        return boxes;
    }
}
