using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Pointer-anchored zoom (#2390): trackpad pinch, Ctrl/⌘ + wheel in proportion to the wheel
/// delta, and the macOS two-finger double-tap. Each keeps the document point under the
/// pointer where it is, the way Preview, Acrobat Reader and the browsers do.
/// </summary>
public partial class PdfViewerControl
{
    /// <summary>Smallest zoom a pointer gesture reaches; the app's zoom range starts here too.</summary>
    internal const double GestureMinimumZoom = 0.25;

    /// <summary>Largest zoom a pointer gesture reaches.</summary>
    internal const double GestureMaximumZoom = 5.0;

    /// <summary>The zoom factor of one mouse-wheel notch (a wheel delta of 1), the toolbar's step.</summary>
    internal const double WheelZoomStep = 1.25;

    /// <summary>
    /// A pinch ends this long after its last event when the platform reports no end (or the
    /// end went elsewhere), so the deferred sharp render always runs.
    /// </summary>
    private static readonly TimeSpan PinchIdleEnd = TimeSpan.FromMilliseconds(300);

    private bool _pinchActive;
    private bool _pinchDeferredTiles;
    private DispatcherTimer? _pinchIdleTimer;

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
            ContinuousPart.KeepHeldLeft();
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
    private void ZoomAt(double zoom, Point point, Point to)
    {
        if (double.IsNaN(zoom))
            return;
        zoom = Math.Clamp(zoom, GestureMinimumZoom, GestureMaximumZoom);
        var oldZoom = ZoomLevel;
        var scroller = ActiveViewportScrollViewer();
        if (Math.Abs(zoom - oldZoom) < 1e-6)
        {
            if (point == to || scroller == null)
                return;
            if (ViewMode == PdfViewMode.Continuous)
                ContinuousPart.ScrollWithFinger(to - point);
            else
                scroller.Offset -= to - point;
            return;
        }

        var inViewport = scroller == null ? null : this.TranslatePoint(point, scroller);
        if (scroller == null || inViewport is not { } p || oldZoom <= 0)
        {
            SetCurrentValue(ZoomLevelProperty, zoom);
            UpdateViewerAutomationProperties();
            return;
        }

        if (ViewMode == PdfViewMode.Continuous)
        {
            // The continuous view re-lays its slots and restores the anchor once the new
            // extent is measured, the same path every other zoom takes (#700).
            HeldLeft = null;
            ContinuousPart.SetNextZoomFocus(p, p + (to - point));
            SetCurrentValue(ZoomLevelProperty, zoom);
        }
        else
        {
            // Single page: the page is centred in the scrolled content, so a point's distance
            // from the content centre scales with the zoom.
            var fromCentre = scroller.Offset + (Vector)p - (new Vector(scroller.Extent.Width, scroller.Extent.Height) / 2);
            SetCurrentValue(ZoomLevelProperty, zoom);
            scroller.UpdateLayout();
            var target = (new Vector(scroller.Extent.Width, scroller.Extent.Height) / 2) + (fromCentre * (ZoomLevel / oldZoom)) - (Vector)p - (to - point);
            scroller.Offset = new Vector(
                Math.Clamp(target.X, 0, Math.Max(0, scroller.Extent.Width - scroller.Viewport.Width)),
                Math.Clamp(target.Y, 0, Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height)));
        }

        UpdateViewerAutomationProperties();
    }

    /// <summary>The zoom a Ctrl/⌘ + wheel event of <paramref name="deltaY"/> asks for: one notch is one toolbar step, a trackpad's small deltas zoom in proportion.</summary>
    internal static double WheelZoomTarget(double zoom, double deltaY) =>
        zoom * Math.Pow(WheelZoomStep, Math.Clamp(deltaY, -4, 4));

    /// <summary>The zoom a pinch event of <paramref name="magnification"/> asks for (the platform's relative change).</summary>
    internal static double PinchZoomTarget(double zoom, double magnification) =>
        zoom * (1 + Math.Clamp(magnification, -0.5, 1.0));

    private void OnViewerMagnifyStarted(object? sender, PointerTouchPadGestureStartedEventArgs e) => BeginPinch();

    private void OnViewerMagnify(object? sender, PointerDeltaEventArgs e)
    {
        var magnification = e.Delta.X;
        if (magnification == 0 || double.IsNaN(magnification))
            return;

        BeginPinch();
        _pinchIdleTimer?.Stop();
        _pinchIdleTimer?.Start();
        ZoomAt(PinchZoomTarget(ZoomLevel, magnification), e.GetPosition(this));
        e.Handled = true;
    }

    private void OnViewerMagnifyEnded(object? sender, PointerTouchPadGestureEndedEventArgs e) => EndPinch();

    /// <summary>
    /// macOS two-finger double-tap: zoom to 100 % at the pointer (twice the zoom when already
    /// at or above 100 %), and a second tap goes back to the zoom the first one left.
    /// </summary>
    private void OnViewerSmartMagnify(object? sender, PointerEventArgs e)
    {
        double target;
        if (_smartZoomReturn is { } back && Math.Abs(ZoomLevel - _smartZoomLevel) < 0.001)
        {
            target = back;
            _smartZoomReturn = null;
        }
        else
        {
            _smartZoomReturn = ZoomLevel;
            target = Math.Clamp(ZoomLevel < 0.99 ? 1.0 : ZoomLevel * 2, GestureMinimumZoom, GestureMaximumZoom);
            _smartZoomLevel = target;
        }

        ZoomAt(target, e.GetPosition(this));
        e.Handled = true;
    }

    /// <summary>
    /// A pinch stretches what is on screen and renders nothing until it ends: rendering at
    /// every intermediate zoom would cancel almost every render it started.
    /// </summary>
    private void BeginPinch()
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
        if (ViewMode == PdfViewMode.Continuous)
        {
            ContinuousPart.DeferTileRenders = true;
            _pinchDeferredTiles = true;
        }
    }

    private void EndPinch()
    {
        _pinchIdleTimer?.Stop();
        if (!_pinchActive)
            return;
        _pinchActive = false;
        if (_pinchDeferredTiles)
        {
            _pinchDeferredTiles = false;
            ContinuousPart.DeferTileRenders = false;
        }
        if (ViewMode != PdfViewMode.Continuous && Document != null)
            _ = RenderCurrentPageAsync();
    }
}
