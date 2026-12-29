using System;
using Avalonia;
using Avalonia.Controls;

namespace Excise.Avalonia.Controls;

/// <summary>
/// The view on screen as something that scrolls: its size inside the scrollbars, where it is, and moving
/// it. What it waits to scroll to is <see cref="ContinuousScrollPosition"/>'s.
/// </summary>
internal sealed class ViewerViewport
{
    private readonly PdfViewerControl _viewer;
    private Size _lastReported;

    internal ViewerViewport(PdfViewerControl viewer) => _viewer = viewer;

    internal Size GetVisibleViewportSize() =>
        Scroller?.Viewport is { Width: > 0, Height: > 0 } viewport ? viewport : _viewer.Bounds.Size;

    internal void OnScrollViewerViewportChanged(Size newViewport)
    {
        if (newViewport.Width <= 0 || newViewport.Height <= 0) return;
        if (Math.Abs(newViewport.Width - _lastReported.Width) < 0.5 &&
            Math.Abs(newViewport.Height - _lastReported.Height) < 0.5) return;
        _lastReported = newViewport;
        _viewer.RaiseVisibleViewportChanged(newViewport);
    }

    /// <summary>What scrolls the pages; null before the view has its template.</summary>
    private ScrollViewer? Scroller => _viewer.ContinuousPart.ContinuousScrollViewer;

    /// <summary>Where the view on screen is scrolled to, or null when there is none.</summary>
    internal Vector? Offset => Scroller?.Offset;

    /// <summary>Scroll the view on screen to <paramref name="offset"/>; the scroller keeps it within its extent.</summary>
    internal void ScrollTo(Vector offset)
    {
        if (Scroller is { } scroller)
            scroller.Offset = offset;
    }

    internal PdfViewerViewportDiagnostics GetViewportDiagnostics()
    {
        var viewport = Scroller;
        return viewport == null
            ? new PdfViewerViewportDiagnostics(_viewer.ViewMode, default, default, default, false)
            : new PdfViewerViewportDiagnostics(
                _viewer.ViewMode,
                viewport.Extent,
                viewport.Viewport,
                viewport.Offset,
                true);
    }

    internal bool TryScrollViewportBy(double deltaY)
    {
        if (!double.IsFinite(deltaY))
            throw new ArgumentOutOfRangeException(nameof(deltaY), "Scroll delta must be finite.");

        var viewport = Scroller;
        if (viewport == null)
            return false;

        SetVerticalOffset(viewport, viewport.Offset.Y + deltaY);
        return true;
    }

    internal bool TrySetViewportVerticalFraction(double fraction)
    {
        if (!double.IsFinite(fraction) || fraction < 0 || fraction > 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(fraction),
                "Viewport fraction must be finite and between 0 and 1.");
        }

        var viewport = Scroller;
        if (viewport == null)
            return false;

        var maximum = Math.Max(0, viewport.Extent.Height - viewport.Viewport.Height);
        SetVerticalOffset(viewport, maximum * fraction);
        return true;
    }

    private static void SetVerticalOffset(ScrollViewer viewport, double requestedY)
    {
        var maximum = Math.Max(0, viewport.Extent.Height - viewport.Viewport.Height);
        var target = Math.Clamp(requestedY, 0, maximum);
        viewport.Offset = new Vector(viewport.Offset.X, target);
    }

    /// <summary>A point of the viewer in the coordinates of the view on screen, or null when there is none.</summary>
    internal Point? PointInView(Point point) =>
        Scroller is { } scroller ? _viewer.TranslatePoint(point, scroller) : null;
}
