using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Reactive;

namespace Excise.Avalonia.Controls;

/// <summary>
/// The view on screen as something that scrolls: its size inside the scrollbars, where it is, and moving
/// it, whichever of the two views it is. What the continuous view waits to scroll to is
/// <see cref="ContinuousScrollPosition"/>'s.
/// </summary>
internal sealed class ViewerViewport
{
    private readonly PdfViewerControl _viewer;
    private Size _lastReported;
    private IDisposable? _subscription;

    internal ViewerViewport(PdfViewerControl viewer) => _viewer = viewer;

    internal void SubscribeSinglePage()
    {
        if (_subscription != null || _viewer.SinglePagePart.PdfScrollViewer == null) return;

        // AnonymousObserver (Avalonia.Reactive) rather than a Subscribe(Action<T>)
        // overload — the latter comes from System.Reactive (Rx), which this
        // library deliberately does NOT depend on (the app got it transitively
        // via ReactiveUI). Avalonia ships AnonymousObserver for exactly this. (#365)
        _subscription = _viewer.SinglePagePart.PdfScrollViewer
            .GetObservable(ScrollViewer.ViewportProperty)
            .Subscribe(new AnonymousObserver<Size>(_viewer.OnScrollViewerViewportChanged));
    }

    internal void Unsubscribe()
    {
        _subscription?.Dispose();
        _subscription = null;
    }

    internal Size GetVisibleViewportSize()
    {
        if (_viewer.ViewMode == PdfViewMode.Continuous && _viewer.ContinuousPart.ContinuousScrollViewer != null)
        {
            var cv = _viewer.ContinuousPart.ContinuousScrollViewer.Viewport;
            if (cv.Width > 0 && cv.Height > 0) return cv;
        }

        if (_viewer.SinglePagePart.PdfScrollViewer != null)
        {
            var v = _viewer.SinglePagePart.PdfScrollViewer.Viewport;
            if (v.Width > 0 && v.Height > 0) return v;
        }
        return _viewer.Bounds.Size;
    }

    internal void OnScrollViewerViewportChanged(Size newViewport)
    {
        if (newViewport.Width <= 0 || newViewport.Height <= 0) return;
        if (Math.Abs(newViewport.Width - _lastReported.Width) < 0.5 &&
            Math.Abs(newViewport.Height - _lastReported.Height) < 0.5) return;
        _lastReported = newViewport;
        _viewer.RaiseVisibleViewportChanged(newViewport);
    }

    internal void ReportActiveViewport()
    {
        var viewport = GetVisibleViewportSize();
        if (viewport.Width > 0 && viewport.Height > 0)
            OnScrollViewerViewportChanged(viewport);
    }

    /// <summary>
    /// The scroller of the view on screen: the continuous stack in Continuous mode, otherwise the
    /// single-page one. Null before the views have their templates.
    /// </summary>
    private ScrollViewer? Scroller =>
        _viewer.ViewMode == PdfViewMode.Continuous ? _viewer.ContinuousPart.ContinuousScrollViewer : _viewer.SinglePagePart.PdfScrollViewer;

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

    /// <summary>
    /// Zoom the single page and keep the document point under <paramref name="from"/>, in the view's
    /// coordinates, at <paramref name="to"/>. <paramref name="zoom"/> sets the zoom and returns how much
    /// larger the page became.
    /// </summary>
    internal void ZoomCentredAround(Point from, Point to, Func<double> zoom)
    {
        if (Scroller is not { } scroller)
            return;
        // Single page: the page is centred in the scrolled content, so a point's distance
        // from the content centre scales with the zoom.
        var fromCentre = scroller.Offset + (Vector)from - (new Vector(scroller.Extent.Width, scroller.Extent.Height) / 2);
        var ratio = zoom();
        scroller.UpdateLayout();
        var target = (new Vector(scroller.Extent.Width, scroller.Extent.Height) / 2) + (fromCentre * ratio) - (Vector)to;
        scroller.Offset = new Vector(
            Math.Clamp(target.X, 0, Math.Max(0, scroller.Extent.Width - scroller.Viewport.Width)),
            Math.Clamp(target.Y, 0, Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height)));
    }
}
