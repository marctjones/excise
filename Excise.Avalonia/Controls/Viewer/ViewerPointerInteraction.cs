using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Text;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Pointer routing on the viewer (#2814). Mapping, forms, links, annotations,
/// selection, hover, rubber-band drawing and path capture each have an owner.
/// </summary>
internal sealed class ViewerPointerInteraction
{
    private readonly PdfViewerControl _viewer;

    internal ViewerPointerMapping Mapping { get; }
    internal ViewerFormPointer Forms { get; }
    internal ViewerLinkPointer Links { get; }
    internal ViewerAnnotationPointer Annotations { get; }
    internal ViewerHoverCursor Hover { get; }
    internal ViewerSelectionPointer Selection { get; }
    internal ViewerModeDrawing Drawing { get; }
    internal ViewerPathDrawing Paths { get; }

    internal ViewerPointerInteraction(PdfViewerControl viewer)
    {
        _viewer = viewer;
        Mapping = new ViewerPointerMapping(viewer, this);
        Forms = new ViewerFormPointer(viewer, this);
        Links = new ViewerLinkPointer(viewer, this);
        Annotations = new ViewerAnnotationPointer(viewer, this);
        Hover = new ViewerHoverCursor(viewer, this);
        Selection = new ViewerSelectionPointer(viewer, this);
        Drawing = new ViewerModeDrawing(viewer, this);
        Paths = new ViewerPathDrawing(viewer, this);
    }

    internal void ActivateLink(PdfLink link) => Links.ActivateLink(link);

    internal IPageHitSurface SinglePageSurface => Mapping.SinglePageSurface;
    internal IPageHitSurface ContinuousSurface => Mapping.ContinuousSurface;
    internal IPageHitSurface ActiveHitSurface => Mapping.ActiveHitSurface;
    internal bool IsOwnOverlayEvent(PointerEventArgs e) => Mapping.IsOwnOverlayEvent(e);
    internal bool TryMapPointerToContent(PointerEventArgs e, out int pageNumber, out double pdfX, out double pdfY) =>
        Mapping.TryMapPointerToContent(e, out pageNumber, out pdfX, out pdfY);
    internal bool TryMapPointerToContent(IPageHitSurface surface, PointerEventArgs e, out int pageNumber, out double pdfX, out double pdfY) =>
        Mapping.TryMapPointerToContent(surface, e, out pageNumber, out pdfX, out pdfY);
    public Rect? GetViewerPositionForPageRect(int pageNumber, PdfRectangle rect) => Mapping.GetViewerPositionForPageRect(pageNumber, rect);
    internal Rect? ViewerPositionOf(int pageNumber, PdfRectangle rect, bool exact) => Mapping.ViewerPositionOf(pageNumber, rect, exact);
    public bool TryGetPagePoint(Point point, out int pageNumber, out double pdfX, out double pdfY) =>
        Mapping.TryGetPagePoint(point, out pageNumber, out pdfX, out pdfY);
    internal static Rect UnionRects(IReadOnlyList<Rect> rects) => ViewerPointerMapping.UnionRects(rects);
    internal static Rect CreateRect(Point p1, Point p2) => ViewerPointerMapping.CreateRect(p1, p2);

    internal bool PressIsNoteOverFormField => Forms.PressIsNoteOverFormField;
    internal bool _pressIsNoteOverFormField { get => Forms._pressIsNoteOverFormField; set => Forms._pressIsNoteOverFormField = value; }
    internal void OnNoteOverFormFieldPressedTunnel(object? sender, PointerPressedEventArgs e) => Forms.OnNoteOverFormFieldPressedTunnel(sender, e);
    internal static bool IsFormFieldInputEvent(RoutedEventArgs e) => ViewerFormPointer.IsFormFieldInputEvent(e);

    internal PdfLink? HitTestLinkForEvent(PointerEventArgs e) => Links.HitTestLinkForEvent(e);
    internal static PdfLink? FindLinkAt(IReadOnlyList<PdfLink> links, double pdfX, double pdfY) => ViewerLinkPointer.FindLinkAt(links, pdfX, pdfY);
    internal void UpdateLinkHoverState(PdfLink? link) => Links.UpdateLinkHoverState(link);

    internal PdfAnnotation? HitTestAnnotationForEvent(PointerEventArgs e) => Annotations.HitTestAnnotationForEvent(e);
    internal PdfAnnotation? HitTestAnnotationForContextMenu(PointerEventArgs e) => Annotations.HitTestAnnotationForContextMenu(e);
    internal PdfAnnotation? ContextMenuAnnotationAt(int pageNumber, double pdfX, double pdfY) => Annotations.ContextMenuAnnotationAt(pageNumber, pdfX, pdfY);
    internal PdfAnnotation? HitTestStickyNoteForEvent(PointerEventArgs e, out int pageNumber) => Annotations.HitTestStickyNoteForEvent(e, out pageNumber);
    internal PdfAnnotation? StickyNoteAt(int pageNumber, double pdfX, double pdfY) => Annotations.StickyNoteAt(pageNumber, pdfX, pdfY);
    internal const double StickyNoteDragThreshold = ViewerAnnotationPointer.StickyNoteDragThreshold;
    internal void ResolveStickyNoteDragOrClick(PdfViewerControl.StickyNoteDragCandidate candidate, PointerEventArgs e) => Annotations.ResolveStickyNoteDragOrClick(candidate, e);
    internal static PdfRectangle Translate(PdfRectangle rect, double dx, double dy) => ViewerAnnotationPointer.Translate(rect, dx, dy);
    internal static PdfRectangle ClampRectToPage(PdfRectangle rect, PdfPage page) => ViewerAnnotationPointer.ClampRectToPage(rect, page);
    internal bool ContainsPoint(PdfAnnotation a, int pageNumber, double x, double y) => Annotations.ContainsPoint(a, pageNumber, x, y);
    internal bool IsCategoryShown(PdfAnnotation a) => Annotations.IsCategoryShown(a);
    internal void ForgetHoveredAnnotation() => Annotations.ForgetHoveredAnnotation();
    internal void UpdateAnnotationHoverState(PdfAnnotation? annot, int pageNumber = 0) => Annotations.UpdateAnnotationHoverState(annot, pageNumber);
    internal static string? DescribeAnnotation(PdfAnnotation annot) => ViewerAnnotationPointer.DescribeAnnotation(annot);

    internal Cursor IbeamCursor => Hover.IbeamCursor;
    internal Cursor HandCursor => Hover.HandCursor;
    internal void UpdateHoverCursor(PdfLink? link, PdfAnnotation? annotation, bool overText = false, bool overSelection = false) =>
        Hover.UpdateHoverCursor(link, annotation, overText, overSelection);

    internal bool IsSelectingText => Selection.IsSelectingText;
    internal Point _textSelectionPress { get => Selection._textSelectionPress; set => Selection._textSelectionPress = value; }
    internal static bool IsWithinClick(Vector moved) => ViewerSelectionPointer.IsWithinClick(moved);
    internal bool _ambientTextSelection { get => Selection._ambientTextSelection; set => Selection._ambientTextSelection = value; }
    internal PointerPressedEventArgs? _selectionDragPress { get => Selection._selectionDragPress; set => Selection._selectionDragPress = value; }
    internal bool CanStartSelectionDrag => Selection.CanStartSelectionDrag;
    internal bool MayDragSelection(PointerPressedEventArgs e) => Selection.MayDragSelection(e);
    internal bool IsPointerOverSelection(PointerEventArgs e) => Selection.IsPointerOverSelection(e);
    internal static bool IsOnHighlight(IEnumerable<Rect> glyphs, Point point) => ViewerSelectionPointer.IsOnHighlight(glyphs, point);
    internal Point? _noToolClickStart { get => Selection._noToolClickStart; set => Selection._noToolClickStart = value; }
    internal void ClearTextSelectionAfterClick() => Selection.ClearTextSelectionAfterClick();
    public void ClearTextSelection() => Selection.ClearTextSelection();
    internal bool IsPointerOverText(PointerEventArgs e, bool cachedLettersOnly = false) => Selection.IsPointerOverText(e, cachedLettersOnly);
    internal bool IsOverText(int pageNumber, double pdfX, double pdfY, bool cachedLettersOnly) => Selection.IsOverText(pageNumber, pdfX, pdfY, cachedLettersOnly);

    internal void DrawTemporaryRedactionRectangle(Point start, Point end) => Drawing.DrawTemporaryRedactionRectangle(start, end);
    internal void DrawTemporaryTypewriterRectangle(Point start, Point end) => Drawing.DrawTemporaryTypewriterRectangle(start, end);
    internal void DrawTemporaryCropRectangle(Point start, Point end) => Drawing.DrawTemporaryCropRectangle(start, end);
    internal void ClearTemporaryDrawings() => Drawing.ClearTemporaryDrawings();

    internal bool SegmentAwaitsEnd => Paths.SegmentAwaitsEnd;
    internal bool _segmentAwaitsEnd { get => Paths._segmentAwaitsEnd; set => Paths._segmentAwaitsEnd = value; }
    internal System.Collections.Generic.List<Point> _vertexDips => Paths._vertexDips;
    internal System.Collections.Generic.List<Point> _freehandDips => Paths._freehandDips;
    internal Polyline? _tempFreehandPath => Paths._tempFreehandPath;
    internal Polyline? _tempVertexPath => Paths._tempVertexPath;
    internal bool IsSameSpot(Point a, Point b) => Paths.IsSameSpot(a, b);
    internal void BeginFreehandStroke(Point start) => Paths.BeginFreehandStroke(start);
    internal void ExtendFreehandStroke(Point point) => Paths.ExtendFreehandStroke(point);
    internal void EndFreehandStroke() => Paths.EndFreehandStroke();
    internal (double X, double Y) ToContentPoint(PdfPage page, Point dip, int pageNumber) => Paths.ToContentPoint(page, dip, pageNumber);
    internal void DrawTemporaryFreehandPath() => Paths.DrawTemporaryFreehandPath();
    internal void AppendVertex(Point point) => Paths.AppendVertex(point);
    internal void RemoveLastVertex() => Paths.RemoveLastVertex();
    internal void CancelPathInProgress() => Paths.CancelPathInProgress();
    public void FinishPathInProgress(int minimumPoints = 2) => Paths.FinishPathInProgress(minimumPoints);
    internal void FinishVertexPath() => Paths.FinishVertexPath();
    internal void DrawTemporaryVertexPath(Point cursor) => Paths.DrawTemporaryVertexPath(cursor);
    internal bool HandlePathInProgressKey(Key key) => Paths.HandlePathInProgressKey(key);
    internal void OnInteractionLayerPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (IsOwnOverlayEvent(e) && !_pressIsNoteOverFormField)
            return;

        // A finger scrolls; a tap and a long press come as gestures of their own (#2680).
        if (_viewer.IsFingerReading(e) || _viewer.OnlyScrolls)
            return;

        // Middle-button is reserved for pan (#827, handled in the dedicated pan
        // handlers). Never let it start a redaction/selection drag.
        if (e.GetCurrentPoint(_viewer).Properties.IsMiddleButtonPressed)
            return;

        if (TryHandleRightPress(e) || TryHandleLinkPress(e) || TryHandleStickyNotePress(e))
            return;

        _selectionDragPress = null;
        if (MayDragSelection(e))
        {
            // #2462: a press on selected text may be a drag of it; the move or the release decides.
            _selectionDragPress = e;
            e.Handled = true;
            return;
        }

        if (_viewer.BeginAnnotationDrag(e))
        {
            e.Handled = true;
            return;
        }

        if (!TryBeginNoneModePress(e))
            return;

        if (_viewer.InteractionMode == InteractionMode.StickyNote)
        {
            // A click, not a drag: one point is the whole gesture, so there is
            // no drag-state to arm (contrast Redaction/FormAuthoring below).
            if (TryMapPointerToContent(e, out var placePageNumber, out var placePdfX, out var placePdfY))
            {
                _viewer.RaiseStickyNotePlacementRequested( new StickyNotePlacementRequestedEventArgs(placePageNumber, placePdfX, placePdfY));
            }
            e.Handled = true;
            return;
        }

        BeginModeDrag(e);
    }

    private bool TryHandleRightPress(PointerPressedEventArgs e)
    {
        // Right-press opens the context menu (#1659); it must not begin a new
        // selection, which would clear the very selection the menu acts on.
        if (!e.GetCurrentPoint(_viewer).Properties.IsRightButtonPressed)
            return false;
        // #1817: remember which page the menu was opened on.
        var onPage = TryMapPointerToContent(e, out var menuPage, out var menuX, out var menuY);
        _viewer.ContextMenuPageNumber = onPage ? menuPage : 0;
        _viewer.ContextMenuPagePoint = onPage ? new Point(menuX, menuY) : null;
        _viewer.ContextMenuAnnotation = HitTestAnnotationForContextMenu(e);   // #1815
        _viewer.SelectForContextMenu(e);
        return true;
    }

    private bool TryHandleLinkPress(PointerPressedEventArgs e)
    {
        // First chance: internal-link click in any mode (including None).
        var linkHit = HitTestLinkForEvent(e);
        if (linkHit == null)
            return false;
        _viewer.ActivateLink(linkHit);   // the same path a screen reader's Invoke takes (#2406)
        e.Handled = true;
        return true;
    }

    private bool TryHandleStickyNotePress(PointerPressedEventArgs e)
    {
        // Second chance, still mode-agnostic (#1788, drag added #1794): an
        // existing sticky note's card is ambient — reachable regardless of
        // which tool is active.
        var stickyNoteHit = HitTestStickyNoteForEvent(e, out var stickyNotePageNumber);
        if (stickyNoteHit == null)
            return false;
        if (_viewer.InteractionMode == InteractionMode.None)
            _viewer.SelectAnnotation(stickyNotePageNumber, stickyNoteHit);
        var cardRect = stickyNoteHit.PopupRect ?? stickyNoteHit.Rect;
        _viewer._stickyNoteDragCandidate = TryMapPointerToContent(e, out _, out var pressPdfX, out var pressPdfY)
            ? new PdfViewerControl.StickyNoteDragCandidate(
                stickyNotePageNumber, stickyNoteHit.Rect, cardRect, _viewer.GetPressPoint(e), pressPdfX, pressPdfY)
            : null;
        if (_viewer._stickyNoteDragCandidate == null)
            _viewer.RaiseStickyNoteClicked( new StickyNoteClickedEventArgs(stickyNotePageNumber, stickyNoteHit.Rect));
        e.Handled = true;
        return true;
    }

    /// <summary>False when the press is finished without starting a mode drag.</summary>
    private bool TryBeginNoneModePress(PointerPressedEventArgs e)
    {
        if (_viewer.InteractionMode != InteractionMode.None)
            return true;
        // #2320: with no tool active, a left press on text selects it, as in
        // every other reader; anywhere else the press pans (OnPanPointerPressed).
        if (!e.GetCurrentPoint(_viewer).Properties.IsLeftButtonPressed)
            return false;
        if (!IsPointerOverText(e))
        {
            // #2387: a click (not a pan) off text clears the selection; decided on release.
            _noToolClickStart = e.GetPosition(_viewer);
            return false;
        }
        _ambientTextSelection = true;
        return true;
    }

    private void BeginModeDrag(PointerPressedEventArgs e)
    {
        var point = _viewer.GetPressPoint(e);
        _viewer._dragStart = point;
        _viewer._isDragging = true;

        if (_viewer.InteractionMode == InteractionMode.PathAnnotation)
        {
            if (_viewer.PathCaptureKind == PathCaptureKind.Vertices)
            {
                BeginVertexPress(e, point);
                return;
            }

            // The second click of a line drawn by two clicks ends it on release.
            if (_segmentAwaitsEnd) ExtendFreehandStroke(point);
            else BeginFreehandStroke(point);
        }
        else if (IsSelectingText)
        {
            _textSelectionPress = e.GetPosition(_viewer);
            if (_viewer.ViewMode == PdfViewMode.Continuous)
                _viewer.ContinuousPart.BeginContinuousTextSelection(e);
            else
                _viewer.SinglePagePart.BeginLetterSelection(point);
        }

        e.Handled = true;
    }

    private void BeginVertexPress(PointerPressedEventArgs e, Point point)
    {
        // A vertex gesture spans clicks, so it is NOT a drag.
        _viewer._isDragging = false;
        if (e.ClickCount >= 2 || (_vertexDips.Count >= 2 && IsSameSpot(point, _vertexDips[^1])))
            FinishVertexPath();
        else if (_vertexDips.Count >= 3 && IsSameSpot(point, _vertexDips[0]))
        {
            AppendVertex(_vertexDips[0]);
            FinishVertexPath();
        }
        else
            AppendVertex(point);
        e.Handled = true;
    }

    /// <summary>
    /// Clear hover feedback when the pointer leaves the viewer. See the
    /// registration site for why this must be registered Direct.
    /// </summary>
    internal void OnViewerPointerExited(object? sender, PointerEventArgs e)
    {
        UpdateLinkHoverState(null);
        UpdateAnnotationHoverState(null);
        UpdateHoverCursor(null, null);
        if (!_viewer.LockBadge.IsPointerOver)
            _viewer.HideLockBadge();
    }

    internal void OnInteractionLayerPointerMoved(object? sender, PointerEventArgs e)
    {
        if (IsOwnOverlayEvent(e))
            return;

        // The pan gesture owns the cursor while it runs.
        if (_viewer.IsPanning)
            return;

        // A finger has no hover and no cursor (#2680).
        if (_viewer.IsFingerReading(e))
            return;

        // Scrollbars are chrome, not page: a normal arrow, no hover feedback.
        // Without this they inherit the I-beam set for text selection.
        if (!_viewer._isDragging && PdfViewerControl.IsFromScrollBar(e))
        {
            UpdateLinkHoverState(null);
            UpdateAnnotationHoverState(null);
            _viewer.Cursor = Cursor.Default;
            return;
        }

        // #1794: a sticky-note click/drag candidate is staged on the press
        // (see OnInteractionLayerPointerPressed) and resolved on the release
        // — the design is "apply on release", not a live drag-follow, so
        // there is nothing to draw here. Just claim the event so hover
        // feedback and every mode-specific drag below stay quiet while the
        // gesture is in flight, same as the _isDragging guard does for them.
        if (_viewer._stickyNoteDragCandidate != null)
        {
            e.Handled = true;
            return;
        }

        if (_viewer.ContinueAnnotationDrag(e))
        {
            e.Handled = true;
            return;
        }

        if (TryContinueSelectionDrag(e))
            return;

        if (!_viewer._isDragging)
            UpdateIdleHover(e);

        // The rubber band from the last planted vertex to the pointer. This is
        // the only preview that runs OUTSIDE a drag, because the vertex gesture
        // is the only one where the pointer is up between its own samples.
        if (_viewer.InteractionMode == InteractionMode.PathAnnotation &&
            _viewer.PathCaptureKind == PathCaptureKind.Vertices &&
            _vertexDips.Count > 0)
        {
            DrawTemporaryVertexPath(_viewer.GetPressPoint(e));
            return;
        }

        if (_segmentAwaitsEnd && !_viewer._isDragging)
        {
            ExtendFreehandStroke(_viewer.GetPressPoint(e));
            return;
        }

        if (!_viewer._isDragging || (_viewer.InteractionMode == InteractionMode.None && !_ambientTextSelection))
            return;

        ContinueModeDrag(e);
    }

    private bool TryContinueSelectionDrag(PointerEventArgs e)
    {
        if (_selectionDragPress is not { } dragPress)
            return false;
        if (!e.GetCurrentPoint(_viewer).Properties.IsLeftButtonPressed)
        {
            _selectionDragPress = null; // the release went elsewhere
            return false;
        }

        e.Handled = true;
        var moved = e.GetPosition(_viewer) - dragPress.GetPosition(_viewer);
        if (Math.Abs(moved.X) + Math.Abs(moved.Y) < ViewerWheelPan.LeftPanStartDistance)
            return true;
        _selectionDragPress = null;
        _viewer.RaiseSelectionDragRequested( dragPress);
        return true;
    }

    private void UpdateIdleHover(PointerEventArgs e)
    {
        try
        {
            var hoveredLink = HitTestLinkForEvent(e);
            var hoveredAnnotation = hoveredLink != null ? null : HitTestAnnotationForEvent(e);
            UpdateLinkHoverState(hoveredLink);
            UpdateAnnotationHoverState(hoveredAnnotation,
                hoveredAnnotation != null && TryMapPointerToContent(e, out var hoveredPage, out _, out _) ? hoveredPage : 0);
            UpdateHoverCursor(hoveredLink, hoveredAnnotation,
                overText: _viewer.InteractionMode == InteractionMode.None && IsPointerOverText(e, cachedLettersOnly: true),
                overSelection: CanStartSelectionDrag && IsPointerOverSelection(e));
            if (hoveredLink == null && hoveredAnnotation?.Subtype != PdfAnnotationSubtype.Text && _viewer.IsOverMovableAnnotation(e))
                _viewer.Cursor = _viewer.MoveCursor;
            _viewer.UpdateLockBadge(e);
        }
#pragma warning disable CA1031 // UI boundary: a pointer handler must not throw into the input system; hover state resets
        catch
        {
            UpdateLinkHoverState(null);
            UpdateAnnotationHoverState(null);
            UpdateHoverCursor(null, null);
        }
#pragma warning restore CA1031
    }

    private void ContinueModeDrag(PointerEventArgs e)
    {
        var currentPoint = _viewer.GetPressPoint(e);

        if (_viewer.InteractionMode == InteractionMode.Redaction ||
            _viewer.InteractionMode == InteractionMode.FormAuthoring ||
            _viewer.InteractionMode == InteractionMode.ShapeAnnotation)
        {
            DrawTemporaryRedactionRectangle(_viewer._dragStart, currentPoint);
        }
        else if (_viewer.InteractionMode == InteractionMode.Crop)
        {
            DrawTemporaryCropRectangle(_viewer._dragStart, currentPoint);
        }
        else if (_viewer.InteractionMode == InteractionMode.Typewriter)
        {
            DrawTemporaryTypewriterRectangle(_viewer._dragStart, currentPoint);
        }
        else if (_viewer.InteractionMode == InteractionMode.PathAnnotation)
        {
            ExtendFreehandStroke(currentPoint);
        }
        else if (IsSelectingText && _viewer.ViewMode == PdfViewMode.Continuous)
        {
            _viewer.ContinuousPart.UpdateContinuousTextSelection(e);
        }
        else if (IsSelectingText)
        {
            if (!_viewer.SinglePagePart.ExtendLetterSelection(currentPoint)) return;
        }

        e.Handled = true;
    }

    internal void OnInteractionLayerPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        // #1794: resolve the click-vs-drag candidate staged on press. This is
        // its own gesture, independent of the mode-scoped _isDragging flow
        // below (a sticky-note press is ambient — see the press handler's
        // comment) so it is decided and cleared BEFORE that flow's own guard,
        // and before the overlay check: a note over a form field (#2524) is
        // released over the field's input.
        if (_viewer._stickyNoteDragCandidate is { } candidate)
        {
            _viewer._stickyNoteDragCandidate = null;
            _pressIsNoteOverFormField = false;
            ResolveStickyNoteDragOrClick(candidate, e);
            e.Handled = true;
            return;
        }

        if (_viewer.EndAnnotationDrag(e))
        {
            e.Handled = true;
            return;
        }

        if (IsOwnOverlayEvent(e))
            return;

        if (_selectionDragPress != null)
        {
            // A click on the selection, not a drag of it: clear it, as in other readers.
            _selectionDragPress = null;
            ClearTextSelectionAfterClick();
            e.Handled = true;
            return;
        }

        if (_noToolClickStart is { } clickStart)
        {
            _noToolClickStart = null;
            if (IsWithinClick(e.GetPosition(_viewer) - clickStart))
                ClearTextSelectionAfterClick();
        }

        if (!_viewer._isDragging)
            return;

        _viewer._isDragging = false;
        var selectingText = IsSelectingText;
        _ambientTextSelection = false;
        FinishModeDrag(e, selectingText);
        e.Handled = true;
    }

    private void FinishModeDrag(PointerReleasedEventArgs e, bool selectingText)
    {
        if (_viewer.InteractionMode == InteractionMode.Redaction)
        {
            var endPoint = _viewer.GetPressPoint(e);
            var rect = CreateRect(_viewer._dragStart, endPoint);
            // GetPressPoint returns coordinates in the rendered page's
            // pre-zoom DIP/pixel space. Do not divide by ZoomLevel here.
            _viewer.RaiseRedactionDrawn( new RedactionDrawnEventArgs(_viewer.ViewerDipsRect(rect, _viewer.CurrentPage)));
            ClearTemporaryDrawings();
        }
        else if (_viewer.InteractionMode is InteractionMode.FormAuthoring or InteractionMode.ShapeAnnotation or InteractionMode.Crop)
        {
            FinishRectDrag(e);
        }
        else if (_viewer.InteractionMode == InteractionMode.PathAnnotation)
        {
            FinishPathDrag(e);
        }
        else if (_viewer.InteractionMode == InteractionMode.Typewriter)
        {
            var endPoint = _viewer.GetPressPoint(e);
            ClearTemporaryDrawings();
            _viewer.SinglePagePart.CreateTypewriterTextFromPointer(_viewer._dragStart, endPoint);
        }
        else if (selectingText && IsWithinClick(e.GetPosition(_viewer) - _textSelectionPress))
        {
            ClearTextSelectionAfterClick();
        }
        else if (selectingText && _viewer.ViewMode == PdfViewMode.Continuous)
        {
            _viewer.ContinuousPart.EndContinuousTextSelection();
        }
        else if (selectingText && _viewer.SinglePagePart.HasLetterSelection)
        {
            _viewer.SinglePagePart.FinishLetterSelection();
        }
        else
        {
            ClearTemporaryDrawings();
        }
    }

    private void FinishRectDrag(PointerReleasedEventArgs e)
    {
        var dipRect = CreateRect(_viewer._dragStart, _viewer.GetPressPoint(e));
        ClearTemporaryDrawings();
        if (_viewer.Document == null || dipRect.Width <= 4 || dipRect.Height <= 4)
            return;
        var page = _viewer.ShownPage(_viewer.Document, _viewer.CurrentPage);
        var pdfRect = PdfCoordinateMapper
            .ToContentPoints(page, _viewer.ViewerDipsRect(dipRect, _viewer.CurrentPage))
            .ToPdfRectangle()
            .Normalize();
        if (_viewer.InteractionMode == InteractionMode.FormAuthoring)
            _viewer.RaiseFormFieldRectDrawn(new FormFieldRectDrawnEventArgs(pdfRect, _viewer.CurrentPage));
        else if (_viewer.InteractionMode == InteractionMode.ShapeAnnotation)
            _viewer.RaiseShapeAnnotationRectDrawn(new ShapeAnnotationRectDrawnEventArgs(pdfRect, _viewer.CurrentPage));
        else
            _viewer.RaiseCropRectDrawn(new CropRectDrawnEventArgs(pdfRect, _viewer.CurrentPage));
    }

    private void FinishPathDrag(PointerReleasedEventArgs e)
    {
        var endPoint = _viewer.GetPressPoint(e);
        ExtendFreehandStroke(endPoint);
        if (_viewer.PathCaptureKind == PathCaptureKind.Segment && _freehandDips.Count > 0 &&
            IsSameSpot(_freehandDips[0], endPoint))
        {
            if (_segmentAwaitsEnd) CancelPathInProgress();
            else _segmentAwaitsEnd = true;
        }
        else
        {
            EndFreehandStroke();
        }
    }
}
