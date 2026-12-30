using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.GestureRecognizers;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Excise.Core.Document;

namespace Excise.Avalonia.Controls;

/// <summary>Viewer job moved off <see cref="PdfViewerControl"/> (#2814).</summary>
internal sealed class ViewerTouch
{
    private readonly PdfViewerControl _viewer;
    internal ViewerTouch(PdfViewerControl viewer)
    {
        _viewer = viewer;
        _fingers = new FingerTracker(this);
    }


    /// <summary>How far outside a link's rectangle a tap still counts, in DIPs.</summary>
    private const double TapSlack = 8;


    private readonly FingerTracker _fingers;

    private bool _fingerSelection;

    private bool _extendingSelection;

    private Rect? _reportedSelection;


    /// <summary>
    /// While true the pages only scroll and zoom: no link is followed, no form field entered and no text
    /// selected. For a host that has something of its own open over the page.
    /// </summary>
    public bool OnlyScrolls
    {
        get => _onlyScrolls;
        set
        {
            if (_onlyScrolls == value)
                return;
            _onlyScrolls = value;
            // A field takes the focus even from a press that is handled.
            _viewer.ContinuousPart.LetFieldsTakePresses(!value);
        }
    }


    private bool _onlyScrolls;


    internal bool IsFingerReading(PointerEventArgs e) =>
        e.Pointer.Type == PointerType.Touch && _viewer.InteractionMode == InteractionMode.None;


    internal bool IsSelectionHandleEvent(RoutedEventArgs e) =>
        e.Source is Visual source && _viewer.SelectionHandleLayer.IsVisualAncestorOf(source);


    internal void WireTouch()
    {
        _viewer.GestureRecognizers.Add(_fingers);
        // A handled press starts no selection and opens no note; the scroll and zoom gestures still see it.
        _viewer.AddHandler(InputElement.PointerPressedEvent, (_, e) => e.Handled |= OnlyScrolls, RoutingStrategies.Tunnel);
        _viewer.AddHandler(InputElement.ScrollGestureEvent, (_, e) => _fingers.Scrolled(e.Delta), RoutingStrategies.Bubble, handledEventsToo: true);
        _viewer.AddHandler(InputElement.TappedEvent, OnViewerTapped);
        _viewer.AddHandler(InputElement.HoldingEvent, OnViewerHolding);
        WireSelectionHandle(_viewer.FirstSelectionHandle, first: true);
        WireSelectionHandle(_viewer.LastSelectionHandle, first: false);
    }


    // ── tap ─────────────────────────────────────────────────────────────────

    /// <summary>Handled when the tap did something, so that the host does nothing more with it.</summary>
    internal void OnViewerTapped(object? sender, TappedEventArgs e)
    {
        if (OnlyScrolls || e.Pointer.Type != PointerType.Touch || _viewer.InteractionMode != InteractionMode.None)
            return;
        if (IsSelectionHandleEvent(e))
        {
            e.Handled = true;
            return;
        }
        if (PdfViewerControl.IsFormFieldInputEvent(e) && !_viewer.PressIsNoteOverFormField)
            return;

        if (_viewer.ContinuousPart.TryMapPointToPage(e.GetPosition(_viewer), out var notePage, out var at)
            && _viewer.ContinuousPart.MarkNotes.At(notePage, new Point(at.X, at.Y)) is { Kind: PageMarkNoteKind.Tag } tag)
        {
            _viewer.RaiseMarkNotePressed(tag);
            e.Handled = true;
            return;
        }
        if (_viewer.TryGetPagePoint(e.GetPosition(_viewer), out var page, out var x, out var y))
        {
            if (LinkNear(page, x, y) is { } link)
            {
                _viewer.ActivateLink(link);
                e.Handled = true;
                return;
            }
            if (_viewer.StickyNoteAt(page, x, y) is { } note)
            {
                _viewer.RaiseStickyNoteClicked( new StickyNoteClickedEventArgs(page, note.Rect));
                e.Handled = true;
                return;
            }
        }
        if (_fingerSelection)
        {
            _viewer.ClearTextSelection();
            e.Handled = true;
        }
    }


    /// <summary>The link at a content point or, a finger being wider than a line of small text, the nearest within <see cref="TapSlack"/>.</summary>
    internal PdfLink? LinkNear(int page, double x, double y)
    {
        var links = _viewer.PageCaches.Links(page);
        if (ViewerLinkPointer.FindLinkAt(links, x, y) is { } exact)
            return exact;
        var slack = TapSlack / (PdfViewerControl.PointsToDip * Math.Max(_viewer.ZoomLevel, PdfViewerControl.GestureMinimumZoom));
        double Distance(PdfLink link) =>
            link.Boxes.Min(r => Math.Max(Math.Max(r.Left - x, x - r.Right), Math.Max(r.Bottom - y, y - r.Top)));
        return links.Where(l => Distance(l) <= slack).MinBy(Distance);
    }


    // ── long press ──────────────────────────────────────────────────────────

    internal void OnViewerHolding(object? sender, HoldingRoutedEventArgs e)
    {
        if (e.PointerType != PointerType.Touch || e.HoldingState != HoldingState.Started ||
            _viewer.InteractionMode != InteractionMode.None)
            return;
        if (OnlyScrolls || _fingers.Pinched || IsSelectionHandleEvent(e))
        {
            e.Handled = true; // no menu either
            return;
        }
        if (PdfViewerControl.IsFormFieldInputEvent(e) || (e.Source as Visual)?.TranslatePoint(e.Position, _viewer) is not { } point ||
            !_viewer.TryGetPagePoint(point, out var page, out var x, out var y))
            return;

        // What a right click sets for the menu that Avalonia opens after this (#1817, #1815).
        _viewer.ContextMenuPageNumber = page;
        _viewer.ContextMenuPagePoint = new Point(x, y);
        _viewer.ContextMenuAnnotation = _viewer.ContextMenuAnnotationAt(page, x, y);
        if (!SelectWord(page, x, y))
            return;

        if (_viewer.ContextMenu == null && _viewer.ContextFlyout == null)
        {
            // No menu will take the finger: until it lifts, it extends the selection.
            _extendingSelection = true;
            _fingers.Take();
            e.Handled = true;
        }
        ShowSelectionHandles();
    }


    internal bool SelectWord(int page, double x, double y)
    {
        try
        {
            if (!_viewer.IsOverText(page, x, y, cachedLettersOnly: false) || !_viewer.ContinuousPart.SelectWordAt(page, x, y))
                return false;
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            return false; // a page whose text cannot be read has none to select
        }
        _viewer.ContinuousPart.EndContinuousTextSelection();
        return true;
    }


    internal void ExtendSelection(Point point)
    {
        if (_viewer.TryGetPagePoint(point, out var page, out var x, out var y))
            _viewer.ContinuousPart.ExtendSelectionTo(page, x, y);
        PlaceSelectionHandles();
    }


    internal void FinishExtendingSelection()
    {
        if (!_extendingSelection)
            return;
        _extendingSelection = false;
        _viewer.ContinuousPart.EndContinuousTextSelection();
        PlaceSelectionHandles();
    }


    // ── the two handles ─────────────────────────────────────────────────────

    internal void WireSelectionHandle(Border handle, bool first)
    {
        // From the finger to the text the handle stands for, which the finger is below.
        var toText = default(Vector);
        handle.PointerPressed += (_, e) =>
        {
            if (FingerSelectionEnds() is not { } ends)
                return;
            var end = first ? ends.First : ends.Last;
            toText = new Point(first ? end.Left : end.Right, end.Center.Y) - e.GetPosition(_viewer);
            _viewer.ContinuousPart.HoldSelectionEnd(first: !first);
            _extendingSelection = true;
            e.Pointer.Capture(handle);
            e.Handled = true;
            PlaceSelectionHandles();
        };
        handle.PointerMoved += (_, e) =>
        {
            if (!_extendingSelection || !ReferenceEquals(e.Pointer.Captured, handle))
                return;
            ExtendSelection(e.GetPosition(_viewer) + toText);
            e.Handled = true;
        };
        handle.PointerReleased += (_, e) => e.Handled = true;
        handle.PointerCaptureLost += (_, _) => FinishExtendingSelection();
    }


    internal void ShowSelectionHandles()
    {
        if (!_fingerSelection)
        {
            _fingerSelection = true;
            // Scrolling, zooming and turning the device all move the text, and all end in a layout pass.
            _viewer.LayoutUpdated += OnLayoutWithFingerSelection;
        }
        PlaceSelectionHandles();
    }


    internal void OnLayoutWithFingerSelection(object? sender, EventArgs e) => PlaceSelectionHandles();


    internal void ForgetFingerSelection()
    {
        if (!_fingerSelection)
            return;
        _fingerSelection = false;
        _extendingSelection = false;
        _viewer.LayoutUpdated -= OnLayoutWithFingerSelection;
        _viewer.SelectionHandleLayer.IsVisible = false;
        ReportFingerSelection(null);
    }


    internal void PlaceSelectionHandles()
    {
        if (!_fingerSelection)
            return;
        if (FingerSelectionEnds() is not { } ends)
        {
            ForgetFingerSelection(); // another document, a selection made with the mouse, another view
            return;
        }
        _viewer.SelectionHandleLayer.IsVisible = true;
        Place(_viewer.FirstSelectionHandle, ends.First.BottomLeft);
        Place(_viewer.LastSelectionHandle, ends.Last.BottomRight);
        ReportFingerSelection(_extendingSelection ? null : ends.First.Union(ends.Last));

        static void Place(Border handle, Point under)
        {
            Canvas.SetLeft(handle, under.X - (handle.Width / 2));
            Canvas.SetTop(handle, under.Y);
        }
    }


    /// <summary>The first and last selected letter, in this control's coordinates.</summary>
    internal (Rect First, Rect Last)? FingerSelectionEnds()
    {
        if (_viewer.Document == null || _viewer.ContinuousPart.SelectionEnds() is not { } ends)
            return null;
        return _viewer.GetViewerPositionForPageRect(ends.First.Page, ends.First.Letter.GlyphRectangle) is { } first &&
               _viewer.GetViewerPositionForPageRect(ends.Last.Page, ends.Last.Letter.GlyphRectangle) is { } last
            ? (first, last)
            : null;
    }


    internal void ReportFingerSelection(Rect? bounds)
    {
        if (_reportedSelection == bounds)
            return;
        _reportedSelection = bounds;
        _viewer.RaiseFingerSelectionChanged( new FingerSelectionChangedEventArgs(bounds));
    }


    // ── two fingers ─────────────────────────────────────────────────────────

    /// <summary>
    /// The fingers on the page. Avalonia's own pinch recognizer loses its first finger once that has
    /// begun to scroll, and holds the point it zooms around still; this one takes over from a scroll,
    /// and the page follows the fingers as well.
    /// </summary>
    private sealed class FingerTracker(ViewerTouch touch) : GestureRecognizer
    {
        private readonly List<(IPointer Pointer, Point At)> _down = [];
        private bool _taken;

        /// <summary>Two fingers have been down since the first one was.</summary>
        internal bool Pinched { get; private set; }

        /// <summary>
        /// The ScrollViewer has the first finger, so its moves come only as the distance scrolled. Needed for
        /// where it is when a second finger comes down.
        /// </summary>
        internal void Scrolled(Vector delta)
        {
            if (_down.Count == 1 && !_taken)
                _down[0] = (_down[0].Pointer, _down[0].At - delta);
        }

        /// <summary>Take the finger for extending a selection, so that it does not scroll.</summary>
        internal void Take()
        {
            if (_down.Count != 1)
                return;
            _taken = true;
            Capture(_down[0].Pointer);
        }

        protected override void PointerPressed(PointerPressedEventArgs e)
        {
            if (e.Pointer.Type != PointerType.Touch)
                return;
            if (e.Pointer.IsPrimary)
            {
                // The only finger down. One that the ScrollViewer took was never seen to leave.
                _down.Clear();
                _taken = Pinched = false;
            }
            if (touch._viewer.InteractionMode != InteractionMode.None || touch._extendingSelection || _down.Count == 2)
                return;
            _down.Add((e.Pointer, e.GetPosition(touch._viewer)));
            if (_down.Count < 2)
                return;
            _taken = Pinched = true;
            foreach (var (pointer, _) in _down)
                Capture(pointer);
            touch._viewer.BeginPinch();
        }

        protected override void PointerMoved(PointerEventArgs e)
        {
            var moved = _down.FindIndex(f => f.Pointer == e.Pointer);
            if (moved < 0)
                return;
            var before = _down.ToArray();
            _down[moved] = (e.Pointer, e.GetPosition(touch._viewer));
            if (!_taken)
                return;
            e.Handled = true;
            if (Pinched)
                touch.FollowFingers(before.Select(f => f.At).ToArray(), _down.Select(f => f.At).ToArray());
            else
                touch.ExtendSelection(_down[0].At);
        }

        protected override void PointerReleased(PointerReleasedEventArgs e) => Lifted(e.Pointer);

        protected override void PointerCaptureLost(IPointer pointer)
        {
            // Before a finger is taken this says only that the ScrollViewer has it now.
            if (_taken)
                Lifted(pointer);
        }

        internal void Lifted(IPointer pointer)
        {
            if (_down.RemoveAll(f => f.Pointer == pointer) == 0 || !_taken)
                return;
            if (Pinched)
                touch._viewer.EndPinch();
            else
                touch.FinishExtendingSelection();
        }
    }


    /// <summary>One or two fingers moved: the page keeps the same points under them. One is what is left of a pinch.</summary>
    internal void FollowFingers(Point[] before, Point[] after)
    {
        _viewer.BeginPinch();
        _viewer.StopPinchIdleTimer();
        _viewer.StartPinchIdleTimer();
        if (after.Length == 1)
        {
            _viewer.ZoomAt(_viewer.ZoomLevel, before[0], after[0]);
            return;
        }
        var was = Point.Distance(before[0], before[1]);
        var scale = was < 1 ? 1 : Point.Distance(after[0], after[1]) / was;
        _viewer.ZoomAt(_viewer.ZoomLevel * scale, (before[0] + before[1]) / 2, (after[0] + after[1]) / 2);
    }
}
