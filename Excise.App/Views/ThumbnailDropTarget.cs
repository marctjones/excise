using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Excise.App.Models;

namespace Excise.App.Views;

/// <summary>
/// Files (#2462) or the strip's own pages (#2596) dragged over the thumbnail strip: where between
/// the pages they would go, the line that shows it, and scrolling while the pointer is held near
/// the top or bottom edge. View geometry only; the view model decides what a drop does.
/// </summary>
internal sealed class ThumbnailDropTarget
{
    private const double ScrollEdge = 32;
    private const double SlowestScrollStep = 6;
    private const double FastestScrollStep = 40;

    private readonly ListBox _strip;
    private readonly Control _line;

    // A pointer held still sends no events, so the timer scrolls and keeps the line on the gap.
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(30) };
    private Point _pointer;

    internal ThumbnailDropTarget(ListBox strip, Control line)
    {
        _strip = strip;
        _line = line;
        _timer.Tick += (_, _) =>
        {
            if (DragOver(_pointer) != null)
                ScrollNearEdge(_pointer.Y);
        };
    }

    /// <summary>
    /// The page index a drop at <paramref name="pointer"/>, in the strip's coordinates, would insert
    /// at, or null when it is not over a strip with pages. Shows the line there, or hides it.
    /// </summary>
    internal int? DragOver(Point pointer)
    {
        var index = IndexAt(pointer);
        if (index == null)
        {
            Hide();
            return null;
        }

        _pointer = pointer;
        _timer.Start();
        ShowLine(index.Value);
        return index;
    }

    /// <summary>The index for a drop at the pointer; the line goes away.</summary>
    internal int? Drop(Point pointer)
    {
        Hide();
        return IndexAt(pointer);
    }

    internal void Hide()
    {
        _timer.Stop();
        _line.IsVisible = false;
    }

    private int? IndexAt(Point pointer)
    {
        if (!_strip.IsEffectivelyVisible || _strip.ItemCount == 0)
            return null;
        if (!new Rect(_strip.Bounds.Size).Contains(pointer))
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
        _line.Margin = new Thickness(8, Math.Clamp(y - _line.Height / 2, 0, Math.Max(0, _strip.Bounds.Height - _line.Height)), 8, 0);
        _line.IsVisible = true;
    }

    /// <summary>The laid-out pages, top to bottom, in the strip's coordinates, margins included.</summary>
    private (int Index, double Top, double Bottom)[] Pages() =>
    [
        .. _strip.GetRealizedContainers()
            .Where(c => c is { IsVisible: true, DataContext: PageThumbnail })
            .Select(c =>
            {
                var top = c.TranslatePoint(new Point(0, -c.Margin.Top), _strip)?.Y ?? 0;
                return (((PageThumbnail)c.DataContext!).PageIndex, top, top + c.Bounds.Height + c.Margin.Top + c.Margin.Bottom);
            })
            .OrderBy(p => p.PageIndex),
    ];

    /// <summary>Scroll one step when the pointer is near an edge, faster the nearer it is.</summary>
    private void ScrollNearEdge(double y)
    {
        var fromTop = ScrollEdge - y;
        var fromBottom = y - (_strip.Bounds.Height - ScrollEdge);
        var depth = Math.Max(fromTop, fromBottom);
        if (depth <= 0 || _strip.FindDescendantOfType<ScrollViewer>() is not { } scroller)
            return;
        var step = SlowestScrollStep + (FastestScrollStep - SlowestScrollStep) * Math.Min(1, depth / ScrollEdge);
        var furthest = Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height);
        scroller.Offset = scroller.Offset.WithY(
            Math.Clamp(scroller.Offset.Y + (fromTop > fromBottom ? -step : step), 0, furthest));
    }
}
