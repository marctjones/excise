using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Excise.Avalonia.Controls;

public partial class PdfViewerControl
{
    #region Wheel zoom + middle-button pan (#827)

    // Pan gesture state. Pan is an ambient middle-button-drag gesture available
    // in every InteractionMode. Grabbing the page and dragging moves the active
    // ScrollViewer's offset so the content follows the pointer (browser "grab"
    // convention).
    private bool _isPanning;
    private Point _panStartPointer;
    private Vector _panStartOffset;

    /// <summary>
    /// Ctrl (or Meta/⌘) + wheel zooms; a plain wheel is left untouched so the
    /// ScrollViewer scrolls natively. Registered on the Tunnel pass at the root
    /// so it runs before the inner ScrollViewer's wheel handler; marking the
    /// event Handled for the zoom case suppresses the native scroll.
    /// </summary>
    private void OnViewerPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        bool zoomModifier = e.KeyModifiers.HasFlag(KeyModifiers.Control) ||
                            e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (!zoomModifier)
            return; // plain wheel → let the ScrollViewer scroll normally

        if (e.Delta.Y > 0)
            ZoomIn();
        else if (e.Delta.Y < 0)
            ZoomOut();
        else
            return;

        // Consumed: stop the ScrollViewer from also scrolling on this wheel tick.
        e.Handled = true;
    }

    private void OnPanPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var props = e.GetCurrentPoint(this).Properties;

        // Middle button pans in every mode. The left button pans too, but only
        // when no tool is active (InteractionMode.None): dragging the page is
        // then the whole gesture. A press on a scrollbar belongs to the
        // scrollbar, so it never starts a pan.
        bool leftPan = props.IsLeftButtonPressed &&
                       InteractionMode == InteractionMode.None &&
                       !IsFromScrollBar(e);
        if (!props.IsMiddleButtonPressed && !leftPan)
            return;

        var scroller = ActiveViewportScrollViewer();
        if (scroller == null)
            return;

        _isPanning = true;
        _panStartPointer = e.GetPosition(this);
        _panStartOffset = scroller.Offset;
        e.Pointer.Capture(this);
        Cursor = new Cursor(StandardCursorType.SizeAll);
        // A left press is also a click on a link or note, so leave it unhandled
        // for the interaction handler; a middle press has no other meaning.
        e.Handled = props.IsMiddleButtonPressed;
    }

    /// <summary>True when the event came from a scrollbar (or a part of one).</summary>
    private static bool IsFromScrollBar(RoutedEventArgs e) =>
        e.Source is Visual v && (v is ScrollBar || v.FindAncestorOfType<ScrollBar>() != null);

    private void OnPanPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isPanning)
            return;

        var scroller = ActiveViewportScrollViewer();
        if (scroller == null)
            return;

        // Content follows the pointer: dragging down reveals content above, so
        // the offset moves opposite to the pointer delta.
        var current = e.GetPosition(this);
        var delta = current - _panStartPointer;
        scroller.Offset = _panStartOffset - delta;
        e.Handled = true;
    }

    private void OnPanPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isPanning)
            return;

        _isPanning = false;
        e.Pointer.Capture(null);
        Cursor = Cursor.Default;
        e.Handled = e.InitialPressMouseButton == MouseButton.Middle;
    }

    #endregion
}
