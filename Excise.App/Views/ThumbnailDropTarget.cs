using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Excise.App.Models;

namespace Excise.App.Views;

/// <summary>
/// Files dragged over the thumbnail strip (#2462): where between the pages they would go, the
/// line that shows it, and scrolling when the pointer is held near the top or bottom edge.
/// View geometry only; the view model decides what a drop does.
/// </summary>
internal sealed class ThumbnailDropTarget(ListBox strip, Control line)
{
    private const double ScrollEdge = 32;
    private const double ScrollStep = 16;

    /// <summary>
    /// The page index a drop at the pointer would insert at, or null when the pointer is not over
    /// a strip with pages. Shows the line there, or hides it.
    /// </summary>
    internal int? DragOver(DragEventArgs e)
    {
        var index = IndexAt(e);
        if (index == null)
        {
            Hide();
            return null;
        }

        ScrollNearEdge(e.GetPosition(strip).Y);
        ShowLine(index.Value);
        return index;
    }

    /// <summary>The index for a drop at the pointer; the line goes away.</summary>
    internal int? Drop(DragEventArgs e)
    {
        Hide();
        return IndexAt(e);
    }

    internal void Hide() => line.IsVisible = false;

    private int? IndexAt(DragEventArgs e)
    {
        if (!strip.IsEffectivelyVisible || strip.ItemCount == 0)
            return null;
        var pointer = e.GetPosition(strip);
        if (!new Rect(strip.Bounds.Size).Contains(pointer))
            return null;

        // A page's upper half means before it, its lower half and the gap below mean after it.
        var pages = Pages();
        if (pages.Length == 0)
            return null;
        foreach (var (index, top, bottom) in pages)
        {
            if (pointer.Y < (top + bottom) / 2)
                return index;
        }
        return pages[^1].Index + 1;
    }

    private void ShowLine(int index)
    {
        var pages = Pages();
        var y = pages.FirstOrDefault(p => p.Index == index) is { Bottom: > 0 } before
            ? before.Top
            : pages.Length > 0 ? pages[^1].Bottom : 0;
        line.Margin = new Thickness(8, Math.Clamp(y - line.Height / 2, 0, Math.Max(0, strip.Bounds.Height - line.Height)), 8, 0);
        line.IsVisible = true;
    }

    /// <summary>The laid-out pages, top to bottom, in the strip's coordinates, margins included.</summary>
    private (int Index, double Top, double Bottom)[] Pages() =>
    [
        .. strip.GetRealizedContainers()
            .Where(c => c is { IsVisible: true, DataContext: PageThumbnail })
            .Select(c =>
            {
                var top = c.TranslatePoint(new Point(0, -c.Margin.Top), strip)?.Y ?? 0;
                return (((PageThumbnail)c.DataContext!).PageIndex, top, top + c.Bounds.Height + c.Margin.Top + c.Margin.Bottom);
            })
            .OrderBy(p => p.PageIndex),
    ];

    private void ScrollNearEdge(double y)
    {
        var step = y < ScrollEdge ? -ScrollStep : y > strip.Bounds.Height - ScrollEdge ? ScrollStep : 0;
        if (step == 0 || strip.FindDescendantOfType<ScrollViewer>() is not { } scroller)
            return;
        var furthest = Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height);
        scroller.Offset = scroller.Offset.WithY(Math.Clamp(scroller.Offset.Y + step, 0, furthest));
    }
}
