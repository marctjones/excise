using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Excise.Avalonia.Controls;

/// <summary>Viewer job moved off <see cref="PdfViewerControl"/> (#2814).</summary>
internal sealed class ViewerWheelPan
{
    private readonly PdfViewerControl _viewer;
    internal ViewerWheelPan(PdfViewerControl viewer) => _viewer = viewer;


    #region Wheel zoom + middle-button pan (#827)

    // Pan gesture state. Pan is an ambient middle-button-drag gesture available
    // in every InteractionMode. Grabbing the page and dragging moves the active
    // ScrollViewer's offset so the content follows the pointer (browser "grab"
    // convention).
    private bool _isPanning;
    internal bool IsPanning => _isPanning;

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
    internal void OnViewerPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        _viewer._renderLoopWarmth.Touch();
        // The page moves under the pointer: the lock badge would be left behind (#2508).
        _viewer.HideLockBadge();
        bool zoomModifier = e.KeyModifiers.HasFlag(KeyModifiers.Control) ||
                            e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (!zoomModifier)
            return; // plain wheel → let the ScrollViewer scroll normally

        if (e.Delta.Y == 0 || double.IsNaN(e.Delta.Y))
            return;

        _viewer.ZoomAt(PdfViewerControl.WheelZoomTarget(_viewer.ZoomLevel, e.Delta.Y), e.GetPosition(_viewer));

        // Consumed: stop the ScrollViewer from also scrolling on this wheel tick.
        e.Handled = true;
    }


    // A left press only ARMS a pan; the pan starts once the pointer has moved this far. Capturing on
    // the press itself would steal the release from a form field, checkbox or link that the press
    // meant to click.
    internal const double LeftPanStartDistance = 4;

    private bool _leftPanArmed;


    internal void OnPanPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var props = e.GetCurrentPoint(_viewer).Properties;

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
            _viewer.InteractionMode == InteractionMode.None &&
            !_viewer.IsFingerReading(e) && !_viewer.IsSelectionHandleEvent(e) &&
            !IsFromScrollBar(e) && !IsFromInteractiveControl(e) &&
            !_viewer.IsPointerOverText(e) && !_viewer.MayDragSelection(e) && !_viewer.IsOverMovableAnnotation(e))
        {
            var scroller = _viewer.ActiveViewportScrollViewer();
            if (scroller == null)
                return;

            _leftPanArmed = true;
            _panStartPointer = e.GetPosition(_viewer);
            _panStartOffset = scroller.Offset;
        }
    }


    internal bool BeginPan(PointerEventArgs e)
    {
        var scroller = _viewer.ActiveViewportScrollViewer();
        if (scroller == null)
            return false;

        _isPanning = true;
        _panStartPointer = e.GetPosition(_viewer);
        _panStartOffset = scroller.Offset;
        e.Pointer.Capture(_viewer);
        _viewer.Cursor = new Cursor(StandardCursorType.SizeAll);
        return true;
    }


    /// <summary>True when the event came from a scrollbar (or a part of one).</summary>
    internal static bool IsFromScrollBar(RoutedEventArgs e) =>
        e.Source is Visual v && (v is ScrollBar || v.FindAncestorOfType<ScrollBar>() != null);


    /// <summary>True when the event came from a control that handles its own press: a text box, button, check box or combo box.</summary>
    internal static bool IsFromInteractiveControl(RoutedEventArgs e) =>
        e.Source is Visual v &&
        (v is TextBox or Button or ToggleButton or ComboBox ||
         v.FindAncestorOfType<TextBox>() != null || v.FindAncestorOfType<Button>() != null ||
         v.FindAncestorOfType<ToggleButton>() != null || v.FindAncestorOfType<ComboBox>() != null);


    internal void OnPanPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_leftPanArmed && !_isPanning)
        {
            if (!e.GetCurrentPoint(_viewer).Properties.IsLeftButtonPressed)
            {
                _leftPanArmed = false;
            }
            else if (Math.Abs((e.GetPosition(_viewer) - _panStartPointer).X) + Math.Abs((e.GetPosition(_viewer) - _panStartPointer).Y) >= LeftPanStartDistance)
            {
                _leftPanArmed = false;
                var scroller = _viewer.ActiveViewportScrollViewer();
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

        var panScroller = _viewer.ActiveViewportScrollViewer();
        if (panScroller == null)
            return;

        // Content follows the pointer: dragging down reveals content above, so
        // the offset moves opposite to the pointer delta.
        var current = e.GetPosition(_viewer);
        var delta = current - _panStartPointer;
        panScroller.Offset = _panStartOffset - delta;
        e.Handled = true;
    }


    internal void OnPanPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        _leftPanArmed = false;
        if (!_isPanning)
            return;

        _isPanning = false;
        e.Pointer.Capture(null);
        _viewer.Cursor = Cursor.Default;
        e.Handled = e.InitialPressMouseButton == MouseButton.Middle;
    }


    #endregion

}
