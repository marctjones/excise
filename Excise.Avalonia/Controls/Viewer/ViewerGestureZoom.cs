using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Excise.Avalonia.Controls;

/// <summary>Viewer job moved off <see cref="PdfViewerControl"/> (#2814).</summary>
internal sealed class ViewerGestureZoom
{
    private readonly PdfViewerControl _viewer;
    internal ViewerGestureZoom(PdfViewerControl viewer) => _viewer = viewer;



    /// <summary>
    /// A pinch ends this long after its last event when the platform reports no end (or the
    /// end went elsewhere), so the deferred sharp render always runs.
    /// </summary>
    internal static readonly TimeSpan PinchIdleEnd = TimeSpan.FromMilliseconds(300);


    internal bool PinchActive => _pinchActive;
    private bool _pinchActive;

    private bool _pinchDeferredTiles;

    private DispatcherTimer? _pinchIdleTimer;
    internal void StopPinchIdleTimer() => _pinchIdleTimer?.Stop();
    internal void StartPinchIdleTimer() => _pinchIdleTimer?.Start();


    /// <summary>
    /// What stays at the left edge of the view in continuous scrolling, so that a page wider than the view
    /// scrolls up and down only (#2695): its distance from the middle of the pages, in DIPs at 100 %, negative to
    /// the left. Null, which a zoom around a point also sets, lets the pages scroll sideways.
    /// </summary>
    public double? HeldLeft
    {
        get => _heldLeft;
        set
        {
            _heldLeft = value;
            _viewer.ContinuousPart.KeepHeldLeft();
        }
    }


    private double? _heldLeft;


    // The two-finger double-tap toggles: the zoom it left, and the zoom it set.
    private double? _smartZoomReturn;

    private double _smartZoomLevel;


    /// <summary>
    /// Zoom to <paramref name="zoom"/> (clamped to the gesture range) keeping the document
    /// point at <paramref name="point"/>, in this control's coordinates, where it is on screen.
    /// The zoom level and the scroll offset change in the same turn, so nothing jumps.
    /// </summary>
    public void ZoomAt(double zoom, Point point) => ZoomAt(zoom, point, point);


    /// <summary>As the public one, and moves the document point at <paramref name="point"/> to <paramref name="to"/>.</summary>
    internal void ZoomAt(double zoom, Point point, Point to)
    {
        if (double.IsNaN(zoom))
            return;
        zoom = Math.Clamp(zoom, PdfViewerControl.GestureMinimumZoom, PdfViewerControl.GestureMaximumZoom);
        var oldZoom = _viewer.ZoomLevel;
        var scroller = _viewer.ActiveViewportScrollViewer();
        if (Math.Abs(zoom - oldZoom) < 1e-6)
        {
            if (point == to || scroller == null)
                return;
            if (_viewer.ViewMode == PdfViewMode.Continuous)
                _viewer.ContinuousPart.ScrollWithFinger(to - point);
            else
                scroller.Offset -= to - point;
            return;
        }

        var inViewport = scroller == null ? null : _viewer.TranslatePoint(point, scroller);
        if (scroller == null || inViewport is not { } p || oldZoom <= 0)
        {
            _viewer.SetCurrentValue(PdfViewerControl.ZoomLevelProperty, zoom);
            _viewer.UpdateViewerAutomationProperties();
            return;
        }

        if (_viewer.ViewMode == PdfViewMode.Continuous)
        {
            // The continuous view re-lays its slots and restores the anchor once the new
            // extent is measured, the same path every other zoom takes (#700).
            HeldLeft = null;
            _viewer.ContinuousPart.SetNextZoomFocus(p, p + (to - point));
            _viewer.SetCurrentValue(PdfViewerControl.ZoomLevelProperty, zoom);
        }
        else
        {
            // Single page: the page is centred in the scrolled content, so a point's distance
            // from the content centre scales with the zoom.
            var fromCentre = scroller.Offset + (Vector)p - (new Vector(scroller.Extent.Width, scroller.Extent.Height) / 2);
            _viewer.SetCurrentValue(PdfViewerControl.ZoomLevelProperty, zoom);
            scroller.UpdateLayout();
            var target = (new Vector(scroller.Extent.Width, scroller.Extent.Height) / 2) + (fromCentre * (_viewer.ZoomLevel / oldZoom)) - (Vector)p - (to - point);
            scroller.Offset = new Vector(
                Math.Clamp(target.X, 0, Math.Max(0, scroller.Extent.Width - scroller.Viewport.Width)),
                Math.Clamp(target.Y, 0, Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height)));
        }

        _viewer.UpdateViewerAutomationProperties();
    }


    internal void OnViewerMagnifyStarted(object? sender, PointerTouchPadGestureStartedEventArgs e) => BeginPinch();


    internal void OnViewerMagnify(object? sender, PointerDeltaEventArgs e)
    {
        var magnification = e.Delta.X;
        if (magnification == 0 || double.IsNaN(magnification))
            return;

        BeginPinch();
        _pinchIdleTimer?.Stop();
        _pinchIdleTimer?.Start();
        ZoomAt(PdfViewerControl.PinchZoomTarget(_viewer.ZoomLevel, magnification), e.GetPosition(_viewer));
        e.Handled = true;
    }


    internal void OnViewerMagnifyEnded(object? sender, PointerTouchPadGestureEndedEventArgs e) => EndPinch();


    /// <summary>
    /// macOS two-finger double-tap: zoom to 100 % at the pointer (twice the zoom when already
    /// at or above 100 %), and a second tap goes back to the zoom the first one left.
    /// </summary>
    internal void OnViewerSmartMagnify(object? sender, PointerEventArgs e)
    {
        double target;
        if (_smartZoomReturn is { } back && Math.Abs(_viewer.ZoomLevel - _smartZoomLevel) < 0.001)
        {
            target = back;
            _smartZoomReturn = null;
        }
        else
        {
            _smartZoomReturn = _viewer.ZoomLevel;
            target = Math.Clamp(_viewer.ZoomLevel < 0.99 ? 1.0 : _viewer.ZoomLevel * 2, PdfViewerControl.GestureMinimumZoom, PdfViewerControl.GestureMaximumZoom);
            _smartZoomLevel = target;
        }

        ZoomAt(target, e.GetPosition(_viewer));
        e.Handled = true;
    }


    /// <summary>
    /// A pinch stretches what is on screen and renders nothing until it ends: rendering at
    /// every intermediate zoom would cancel almost every render it started.
    /// </summary>
    internal void BeginPinch()
    {
        if (_pinchActive)
            return;
        _pinchActive = true;
        if (_pinchIdleTimer == null)
        {
            _pinchIdleTimer = new DispatcherTimer { Interval = PinchIdleEnd };
            _pinchIdleTimer.Tick += (_, _) => EndPinch();
        }
        _pinchIdleTimer.Start();
        if (_viewer.ViewMode == PdfViewMode.Continuous)
        {
            _viewer.ContinuousPart.DeferTileRenders = true;
            _pinchDeferredTiles = true;
        }
    }


    internal void EndPinch()
    {
        _pinchIdleTimer?.Stop();
        if (!_pinchActive)
            return;
        _pinchActive = false;
        if (_pinchDeferredTiles)
        {
            _pinchDeferredTiles = false;
            _viewer.ContinuousPart.DeferTileRenders = false;
        }
        if (_viewer.ViewMode != PdfViewMode.Continuous && _viewer.Document != null)
            _ = _viewer.RenderCurrentPageAsync();
    }
}
