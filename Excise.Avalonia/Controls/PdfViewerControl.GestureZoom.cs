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
    /// What stays at the left edge of the view in continuous scrolling, so that a page wider than the view
    /// scrolls up and down only (#2695): its distance from the middle of the pages, in DIPs at 100 %, negative to
    /// the left. Null, which a zoom around a point also sets, lets the pages scroll sideways.
    /// </summary>
    public double? HeldLeft
    {
        get => ContinuousPart.Position.HeldLeft;
        set => ContinuousPart.Position.HeldLeft = value;
    }


    /// <summary>
    /// Zoom to <paramref name="zoom"/> (clamped to the gesture range) keeping the document
    /// point at <paramref name="point"/>, in this control's coordinates, where it is on screen.
    /// The zoom level and the scroll offset change in the same turn, so nothing jumps.
    /// </summary>
    public void ZoomAt(double zoom, Point point) => _gestureZoom.ZoomAt(zoom, point);


    /// <summary>As the public one, and moves the document point at <paramref name="point"/> to <paramref name="to"/>.</summary>
    internal void ZoomAt(double zoom, Point point, Point to) => _gestureZoom.ZoomAt(zoom, point, to);


    /// <summary>The zoom a Ctrl/⌘ + wheel event of <paramref name="deltaY"/> asks for: one notch is one toolbar step, a trackpad's small deltas zoom in proportion.</summary>
    internal static double WheelZoomTarget(double zoom, double deltaY) =>
        zoom * Math.Pow(WheelZoomStep, Math.Clamp(deltaY, -4, 4));

    /// <summary>The zoom a pinch event of <paramref name="magnification"/> asks for (the platform's relative change).</summary>
    internal static double PinchZoomTarget(double zoom, double magnification) =>
        zoom * (1 + Math.Clamp(magnification, -0.5, 1.0));

    private void OnViewerMagnifyStarted(object? sender, PointerTouchPadGestureStartedEventArgs e) => _gestureZoom.OnViewerMagnifyStarted(sender, e);


    private void OnViewerMagnify(object? sender, PointerDeltaEventArgs e) => _gestureZoom.OnViewerMagnify(sender, e);


    private void OnViewerMagnifyEnded(object? sender, PointerTouchPadGestureEndedEventArgs e) => _gestureZoom.OnViewerMagnifyEnded(sender, e);


    /// <summary>
    /// macOS two-finger double-tap: zoom to 100 % at the pointer (twice the zoom when already
    /// at or above 100 %), and a second tap goes back to the zoom the first one left.
    /// </summary>
    private void OnViewerSmartMagnify(object? sender, PointerEventArgs e) => _gestureZoom.OnViewerSmartMagnify(sender, e);


    /// <summary>
    /// A pinch stretches what is on screen and renders nothing until it ends: rendering at
    /// every intermediate zoom would cancel almost every render it started.
    /// </summary>
    internal void BeginPinch() => _gestureZoom.BeginPinch();

    internal void EndPinch() => _gestureZoom.EndPinch();
}
