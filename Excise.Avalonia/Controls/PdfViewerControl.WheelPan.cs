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
    /// Ctrl (or Meta/⌘) + wheel zooms around the pointer, in proportion to the delta (#2390):
    /// a mouse notch is one toolbar step, and a trackpad's or precision touchpad's stream of
    /// small deltas (Windows sends its pinch this way) zooms smoothly instead of a step per
    /// event. A plain wheel is left untouched so the ScrollViewer scrolls natively.
    /// Registered on the Tunnel pass at the root so it runs before the inner ScrollViewer's
    /// wheel handler; marking the event Handled for the zoom case suppresses the native scroll.
    /// </summary>
    private void OnViewerPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        _renderLoopWarmth.Touch();
        // The page moves under the pointer: the lock badge would be left behind (#2508).
        HideLockBadge();
        bool zoomModifier = e.KeyModifiers.HasFlag(KeyModifiers.Control) ||
                            e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (!zoomModifier)
            return; // plain wheel → let the ScrollViewer scroll normally

        if (e.Delta.Y == 0 || double.IsNaN(e.Delta.Y))
            return;

        ZoomAt(WheelZoomTarget(ZoomLevel, e.Delta.Y), e.GetPosition(this));

        // Consumed: stop the ScrollViewer from also scrolling on this wheel tick.
        e.Handled = true;
    }

    // A left press only ARMS a pan; the pan starts once the pointer has moved this far. Capturing on
    // the press itself would steal the release from a form field, checkbox or link that the press
    // meant to click.
    private const double LeftPanStartDistance = 4;
    private bool _leftPanArmed;

    private void OnPanPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var props = e.GetCurrentPoint(this).Properties;

        if (props.IsMiddleButtonPressed)
        {
            // Middle button pans in every mode, at once: it has no other meaning.
            if (BeginPan(e))
                e.Handled = true;
            return;
        }

        // The left button pans too, but only when no tool is active (InteractionMode.None), and never
        // from a press on a scrollbar or an interactive control inside the page, or on text or an
        // annotation, which a no-tool press selects (#2320, #2752).
        // A finger scrolls through the ScrollViewer's own gesture, which also carries on when it
        // lets go (#2680).
        if (props.IsLeftButtonPressed &&
            InteractionMode == InteractionMode.None &&
            !IsFingerReading(e) && !IsSelectionHandleEvent(e) &&
            !IsFromScrollBar(e) && !IsFromInteractiveControl(e) &&
            !IsPointerOverText(e) && !MayDragSelection(e) && !IsOverMovableAnnotation(e))
        {
            var scroller = ActiveViewportScrollViewer();
            if (scroller == null)
                return;

            _leftPanArmed = true;
            _panStartPointer = e.GetPosition(this);
            _panStartOffset = scroller.Offset;
        }
    }

    private bool BeginPan(PointerEventArgs e)
    {
        var scroller = ActiveViewportScrollViewer();
        if (scroller == null)
            return false;

        _isPanning = true;
        _panStartPointer = e.GetPosition(this);
        _panStartOffset = scroller.Offset;
        e.Pointer.Capture(this);
        Cursor = new Cursor(StandardCursorType.SizeAll);
        return true;
    }

    /// <summary>True when the event came from a scrollbar (or a part of one).</summary>
    private static bool IsFromScrollBar(RoutedEventArgs e) =>
        e.Source is Visual v && (v is ScrollBar || v.FindAncestorOfType<ScrollBar>() != null);

    /// <summary>True when the event came from a control that handles its own press: a text box, button, check box or combo box.</summary>
    private static bool IsFromInteractiveControl(RoutedEventArgs e) =>
        e.Source is Visual v &&
        (v is TextBox or Button or ToggleButton or ComboBox ||
         v.FindAncestorOfType<TextBox>() != null || v.FindAncestorOfType<Button>() != null ||
         v.FindAncestorOfType<ToggleButton>() != null || v.FindAncestorOfType<ComboBox>() != null);

    private void OnPanPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_leftPanArmed && !_isPanning)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                _leftPanArmed = false;
            }
            else if (Math.Abs((e.GetPosition(this) - _panStartPointer).X) + Math.Abs((e.GetPosition(this) - _panStartPointer).Y) >= LeftPanStartDistance)
            {
                _leftPanArmed = false;
                var scroller = ActiveViewportScrollViewer();
                if (scroller != null)
                {
                    // Keep the offset and start point from the press, so the page does not jump.
                    var startPointer = _panStartPointer;
                    var startOffset = _panStartOffset;
                    if (BeginPan(e))
                    {
                        _panStartPointer = startPointer;
                        _panStartOffset = startOffset;
                    }
                }
            }
        }

        if (!_isPanning)
            return;

        var panScroller = ActiveViewportScrollViewer();
        if (panScroller == null)
            return;

        // Content follows the pointer: dragging down reveals content above, so
        // the offset moves opposite to the pointer delta.
        var current = e.GetPosition(this);
        var delta = current - _panStartPointer;
        panScroller.Offset = _panStartOffset - delta;
        e.Handled = true;
    }

    private void OnPanPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        _leftPanArmed = false;
        if (!_isPanning)
            return;

        _isPanning = false;
        e.Pointer.Capture(null);
        Cursor = Cursor.Default;
        e.Handled = e.InitialPressMouseButton == MouseButton.Middle;
    }

    #endregion
}
