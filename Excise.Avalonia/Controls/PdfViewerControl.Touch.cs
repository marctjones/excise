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

/// <summary>
/// Reading with fingers (#2680), while no tool is active: one finger scrolls (the ScrollViewer's own
/// gesture), two zoom, a tap follows a link or opens a note, and a long press selects a word whose two
/// ends can then be dragged. A mouse and a pen keep the behaviour in <c>Interaction.cs</c>.
/// </summary>
public partial class PdfViewerControl
{
    /// <summary>How far outside a link's rectangle a tap still counts, in DIPs.</summary>
    private const double TapSlack = 8;

    private readonly FingerTracker _fingers;
    private bool _fingerSelection;
    private bool _extendingSelection;
    private Rect? _reportedSelection;

    /// <summary>
    /// Text was selected with a finger, or the selection moved on screen, or is gone: where to put a menu
    /// for it. While a finger is changing the selection it counts as gone.
    /// </summary>
    public event EventHandler<FingerSelectionChangedEventArgs>? FingerSelectionChanged;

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
            SinglePagePart.FormFieldsLayer?.IsHitTestVisible = !value;
            ContinuousPart.LetFieldsTakePresses(!value);
        }
    }

    private bool _onlyScrolls;

    private bool IsFingerReading(PointerEventArgs e) =>
        e.Pointer.Type == PointerType.Touch && InteractionMode == InteractionMode.None;

    private bool IsSelectionHandleEvent(RoutedEventArgs e) =>
        e.Source is Visual source && SelectionHandleLayer.IsVisualAncestorOf(source);

    private void WireTouch()
    {
        GestureRecognizers.Add(_fingers);
        // A handled press starts no selection and opens no note; the scroll and zoom gestures still see it.
        AddHandler(PointerPressedEvent, (_, e) => e.Handled |= OnlyScrolls, RoutingStrategies.Tunnel);
        AddHandler(ScrollGestureEvent, (_, e) => _fingers.Scrolled(e.Delta), RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(TappedEvent, OnViewerTapped);
        AddHandler(HoldingEvent, OnViewerHolding);
        WireSelectionHandle(FirstSelectionHandle, first: true);
        WireSelectionHandle(LastSelectionHandle, first: false);
    }

    // ── tap ─────────────────────────────────────────────────────────────────

    /// <summary>Handled when the tap did something, so that the host does nothing more with it.</summary>
    private void OnViewerTapped(object? sender, TappedEventArgs e)
    {
        if (OnlyScrolls || e.Pointer.Type != PointerType.Touch || InteractionMode != InteractionMode.None)
            return;
        if (IsSelectionHandleEvent(e))
        {
            e.Handled = true;
            return;
        }
        if (IsFormFieldInputEvent(e) && !_pressIsNoteOverFormField)
            return;

        if (TryGetPagePoint(e.GetPosition(this), out var page, out var x, out var y))
        {
            if (LinkNear(page, x, y) is { } link)
            {
                ActivateLink(link);
                e.Handled = true;
                return;
            }
            if (StickyNoteAt(page, x, y) is { } note)
            {
                StickyNoteClicked?.Invoke(this, new StickyNoteClickedEventArgs(page, note.Rect));
                e.Handled = true;
                return;
            }
        }
        if (_fingerSelection)
        {
            ClearTextSelection();
            e.Handled = true;
        }
    }

    /// <summary>The link at a content point or, a finger being wider than a line of small text, the nearest within <see cref="TapSlack"/>.</summary>
    private PdfLink? LinkNear(int page, double x, double y)
    {
        var links = _pageCaches.Links(page);
        if (FindLinkAt(links, x, y) is { } exact)
            return exact;
        var slack = TapSlack / (PointsToDip * Math.Max(ZoomLevel, GestureMinimumZoom));
        double Distance(PdfLink link)
        {
            var r = link.Rect;
            return Math.Max(Math.Max(r.Left - x, x - r.Right), Math.Max(r.Bottom - y, y - r.Top));
        }
        return links.Where(l => Distance(l) <= slack).MinBy(Distance);
    }

    // ── long press ──────────────────────────────────────────────────────────

    private void OnViewerHolding(object? sender, HoldingRoutedEventArgs e)
    {
        if (e.PointerType != PointerType.Touch || e.HoldingState != HoldingState.Started ||
            InteractionMode != InteractionMode.None)
            return;
        if (OnlyScrolls || _fingers.Pinched || IsSelectionHandleEvent(e))
        {
            e.Handled = true; // no menu either
            return;
        }
        if (IsFormFieldInputEvent(e) || (e.Source as Visual)?.TranslatePoint(e.Position, this) is not { } point ||
            !TryGetPagePoint(point, out var page, out var x, out var y))
            return;

        // What a right click sets for the menu that Avalonia opens after this (#1817, #1815).
        ContextMenuPageNumber = page;
        ContextMenuPagePoint = new Point(x, y);
        ContextMenuAnnotation = ContextMenuAnnotationAt(page, x, y);
        if (ViewMode != PdfViewMode.Continuous || !SelectWord(page, x, y))
            return;

        if (ContextMenu == null && ContextFlyout == null)
        {
            // No menu will take the finger: until it lifts, it extends the selection.
            _extendingSelection = true;
            _fingers.Take();
            e.Handled = true;
        }
        ShowSelectionHandles();
    }

    private bool SelectWord(int page, double x, double y)
    {
        try
        {
            if (!IsOverText(page, x, y, cachedLettersOnly: false) || !ContinuousPart.SelectWordAt(page, x, y))
                return false;
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            return false; // a page whose text cannot be read has none to select
        }
        ContinuousPart.EndContinuousTextSelection();
        return true;
    }

    private void ExtendSelection(Point point)
    {
        if (TryGetPagePoint(point, out var page, out var x, out var y))
            ContinuousPart.ExtendSelectionTo(page, x, y);
        PlaceSelectionHandles();
    }

    private void FinishExtendingSelection()
    {
        if (!_extendingSelection)
            return;
        _extendingSelection = false;
        ContinuousPart.EndContinuousTextSelection();
        PlaceSelectionHandles();
    }

    // ── the two handles ─────────────────────────────────────────────────────

    private void WireSelectionHandle(Border handle, bool first)
    {
        // From the finger to the text the handle stands for, which the finger is below.
        var toText = default(Vector);
        handle.PointerPressed += (_, e) =>
        {
            if (FingerSelectionEnds() is not { } ends)
                return;
            var end = first ? ends.First : ends.Last;
            toText = new Point(first ? end.Left : end.Right, end.Center.Y) - e.GetPosition(this);
            ContinuousPart.HoldSelectionEnd(first: !first);
            _extendingSelection = true;
            e.Pointer.Capture(handle);
            e.Handled = true;
            PlaceSelectionHandles();
        };
        handle.PointerMoved += (_, e) =>
        {
            if (!_extendingSelection || !ReferenceEquals(e.Pointer.Captured, handle))
                return;
            ExtendSelection(e.GetPosition(this) + toText);
            e.Handled = true;
        };
        handle.PointerReleased += (_, e) => e.Handled = true;
        handle.PointerCaptureLost += (_, _) => FinishExtendingSelection();
    }

    private void ShowSelectionHandles()
    {
        if (!_fingerSelection)
        {
            _fingerSelection = true;
            // Scrolling, zooming and turning the device all move the text, and all end in a layout pass.
            LayoutUpdated += OnLayoutWithFingerSelection;
        }
        PlaceSelectionHandles();
    }

    private void OnLayoutWithFingerSelection(object? sender, EventArgs e) => PlaceSelectionHandles();

    private void ForgetFingerSelection()
    {
        if (!_fingerSelection)
            return;
        _fingerSelection = false;
        _extendingSelection = false;
        LayoutUpdated -= OnLayoutWithFingerSelection;
        SelectionHandleLayer.IsVisible = false;
        ReportFingerSelection(null);
    }

    private void PlaceSelectionHandles()
    {
        if (!_fingerSelection)
            return;
        if (FingerSelectionEnds() is not { } ends)
        {
            ForgetFingerSelection(); // another document, a selection made with the mouse, another view
            return;
        }
        SelectionHandleLayer.IsVisible = true;
        Place(FirstSelectionHandle, ends.First.BottomLeft);
        Place(LastSelectionHandle, ends.Last.BottomRight);
        ReportFingerSelection(_extendingSelection ? null : ends.First.Union(ends.Last));

        static void Place(Border handle, Point under)
        {
            Canvas.SetLeft(handle, under.X - (handle.Width / 2));
            Canvas.SetTop(handle, under.Y);
        }
    }

    /// <summary>The first and last selected letter, in this control's coordinates.</summary>
    private (Rect First, Rect Last)? FingerSelectionEnds()
    {
        if (ViewMode != PdfViewMode.Continuous || Document == null || ContinuousPart.SelectionEnds() is not { } ends)
            return null;
        return GetViewerPositionForPageRect(ends.First.Page, ends.First.Letter.GlyphRectangle) is { } first &&
               GetViewerPositionForPageRect(ends.Last.Page, ends.Last.Letter.GlyphRectangle) is { } last
            ? (first, last)
            : null;
    }

    private void ReportFingerSelection(Rect? bounds)
    {
        if (_reportedSelection == bounds)
            return;
        _reportedSelection = bounds;
        FingerSelectionChanged?.Invoke(this, new FingerSelectionChangedEventArgs(bounds));
    }

    // ── two fingers ─────────────────────────────────────────────────────────

    /// <summary>
    /// The fingers on the page. Avalonia's own pinch recognizer loses its first finger once that has
    /// begun to scroll, and holds the point it zooms around still; this one takes over from a scroll,
    /// and the page follows the fingers as well.
    /// </summary>
    private sealed class FingerTracker(PdfViewerControl viewer) : GestureRecognizer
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
            if (viewer.InteractionMode != InteractionMode.None || viewer._extendingSelection || _down.Count == 2)
                return;
            _down.Add((e.Pointer, e.GetPosition(viewer)));
            if (_down.Count < 2)
                return;
            _taken = Pinched = true;
            foreach (var (pointer, _) in _down)
                Capture(pointer);
            viewer.BeginPinch();
        }

        protected override void PointerMoved(PointerEventArgs e)
        {
            var moved = _down.FindIndex(f => f.Pointer == e.Pointer);
            if (moved < 0)
                return;
            var before = _down.ToArray();
            _down[moved] = (e.Pointer, e.GetPosition(viewer));
            if (!_taken)
                return;
            e.Handled = true;
            if (Pinched)
                viewer.FollowFingers(before.Select(f => f.At).ToArray(), _down.Select(f => f.At).ToArray());
            else
                viewer.ExtendSelection(_down[0].At);
        }

        protected override void PointerReleased(PointerReleasedEventArgs e) => Lifted(e.Pointer);

        protected override void PointerCaptureLost(IPointer pointer)
        {
            // Before a finger is taken this says only that the ScrollViewer has it now.
            if (_taken)
                Lifted(pointer);
        }

        private void Lifted(IPointer pointer)
        {
            if (_down.RemoveAll(f => f.Pointer == pointer) == 0 || !_taken)
                return;
            if (Pinched)
                viewer.EndPinch();
            else
                viewer.FinishExtendingSelection();
        }
    }

    /// <summary>One or two fingers moved: the page keeps the same points under them. One is what is left of a pinch.</summary>
    private void FollowFingers(Point[] before, Point[] after)
    {
        BeginPinch();
        _pinchIdleTimer?.Stop();
        _pinchIdleTimer?.Start();
        if (after.Length == 1)
        {
            ZoomAt(ZoomLevel, before[0], after[0]);
            return;
        }
        var was = Point.Distance(before[0], before[1]);
        var scale = was < 1 ? 1 : Point.Distance(after[0], after[1]) / was;
        ZoomAt(ZoomLevel * scale, (before[0] + before[1]) / 2, (after[0] + after[1]) / 2);
    }
}

/// <summary>Where on screen the text selected with a finger is.</summary>
public class FingerSelectionChangedEventArgs(Rect? bounds) : EventArgs
{
    /// <summary>
    /// From the selection's first letter to its last, in the viewer's coordinates; the handles hang below
    /// it. Null when there is no menu to show.
    /// </summary>
    public Rect? Bounds { get; } = bounds;
}
