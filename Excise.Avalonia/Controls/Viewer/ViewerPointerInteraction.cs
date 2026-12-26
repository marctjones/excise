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

/// <summary>Viewer job moved off <see cref="PdfViewerControl"/> (#2814).</summary>
internal sealed class ViewerPointerInteraction
{
    private readonly PdfViewerControl _viewer;
    internal ViewerPointerInteraction(PdfViewerControl viewer) => _viewer = viewer;


    #region Interaction

    // ── routing: each view is its own hit surface (#1842) ────────────────────

    /// <summary>The single-page view is its own surface (#1842 step 7).</summary>
    internal IPageHitSurface SinglePageSurface => _viewer.SinglePagePart;


    /// <summary>The continuous view is its own surface (#1842 step 6).</summary>
    internal IPageHitSurface ContinuousSurface => _viewer.ContinuousPart;


    /// <summary>The surface of the view on screen.</summary>
    internal IPageHitSurface ActiveHitSurface =>
        _viewer.ViewMode == PdfViewMode.Continuous ? ContinuousSurface : SinglePageSurface;


    /// <summary>
    /// Whether the event belongs to either view's own overlay. Both are asked, as
    /// the root handlers always did; only the visible view's overlays can raise one.
    /// </summary>
    internal bool IsOwnOverlayEvent(PointerEventArgs e) =>
        SinglePageSurface.IsOwnOverlayEvent(e) || ContinuousSurface.IsOwnOverlayEvent(e) || _viewer.IsLockBadgeEvent(e) ||
        _viewer.IsSelectionHandleEvent(e);


    /// <summary>
    /// True while the current press is on a sticky-note icon that sits over a form-field input
    /// (#2524). Set by <see cref="OnNoteOverFormFieldPressedTunnel"/>.
    /// </summary>
    internal bool PressIsNoteOverFormField => _pressIsNoteOverFormField;
    private bool _pressIsNoteOverFormField;


    /// <summary>
    /// A note's icon drawn over a form field belongs to the note (#2524): the field's input is a
    /// control above the page, so without this the press focused the field and the note never
    /// opened. Runs on the tunnel pass, before the input sees the press, and takes the press from
    /// it; the bubble handler then stages the note's click or drag as for any other note.
    /// </summary>
    internal void OnNoteOverFormFieldPressedTunnel(object? sender, PointerPressedEventArgs e)
    {
        _pressIsNoteOverFormField = false;
        if (!e.GetCurrentPoint(_viewer).Properties.IsLeftButtonPressed || !IsFormFieldInputEvent(e))
            return;
        if (HitTestStickyNoteForEvent(e, out _) == null)
            return;
        _pressIsNoteOverFormField = true;
        e.Handled = true;
    }


    /// <summary>Whether the event comes from a form field's input, in either view.</summary>
    internal static bool IsFormFieldInputEvent(RoutedEventArgs e)
    {
        for (var current = e.Source as StyledElement; current != null; current = current.Parent)
        {
            if (current is Control { Tag: PdfField })
                return true;
        }
        return false;
    }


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

        // Right-press opens the context menu (#1659); it must not begin a new
        // selection, which would clear the very selection the menu acts on.
        if (e.GetCurrentPoint(_viewer).Properties.IsRightButtonPressed)
        {
            // #1817: remember which page the menu was opened on.
            var onPage = TryMapPointerToContent(e, out var menuPage, out var menuX, out var menuY);
            _viewer.ContextMenuPageNumber = onPage ? menuPage : 0;
            _viewer.ContextMenuPagePoint = onPage ? new Point(menuX, menuY) : null;
            _viewer.ContextMenuAnnotation = HitTestAnnotationForContextMenu(e);   // #1815
            _viewer.SelectForContextMenu(e);
            return;
        }

        // First chance: internal-link click in any mode (including None).
        // Links are treated as ambient affordances — like a browser, not
        // a drawing tool — so the redaction/text-selection mode shouldn't
        // suppress them. We only consume the event when a link actually
        // hits, otherwise let the rest of the press handling continue.
        // HitTestLinkForEvent picks the coordinate pipeline for the active
        // view mode (single-page overlay vs continuous slot geometry, #667)
        // but both funnel into ActivateLink — the link-activation
        // policy (incl. #625's external/dangerous handling) is never forked.
        var linkHit = HitTestLinkForEvent(e);
        if (linkHit != null)
        {
            _viewer.ActivateLink(linkHit);   // the same path a screen reader's Invoke takes (#2406)
            e.Handled = true;
            return;
        }

        // Second chance, still mode-agnostic (#1788, drag added #1794): an
        // existing sticky note's card is ambient — reachable regardless of
        // which tool is active — the same "ambient affordance" the link
        // check above is. Checked before the None-mode return so reopening a
        // note works even in plain reading mode, matching how a link click
        // already does.
        //
        // A NOTE CURRENTLY BEING EDITED never reaches this hit test: its
        // interactive overlay (StickyNotePopupHost, positioned exactly over
        // the card, higher ZIndex, with its own opaque background) already
        // captured the press before it could reach this control — see
        // MainWindow.axaml's comment on StickyNotePopupHost. So this branch
        // only ever sees a RESTING note, which is exactly when drag-to-move
        // should apply.
        //
        // The press alone cannot tell a click from a drag — that needs the
        // release point too (#1794) — so it only STAGES a candidate here;
        // OnInteractionLayerPointerReleased decides and fires StickyNoteClicked
        // or StickyNoteMoved.
        var stickyNoteHit = HitTestStickyNoteForEvent(e, out var stickyNotePageNumber);
        if (stickyNoteHit != null)
        {
            if (_viewer.InteractionMode == InteractionMode.None)
                _viewer.SelectAnnotation(stickyNotePageNumber, stickyNoteHit);
            // A drag moves the icon and the card with it (#2455); the note's own Rect
            // is also its identity.
            var cardRect = stickyNoteHit.PopupRect ?? stickyNoteHit.Rect;
            _viewer._stickyNoteDragCandidate = TryMapPointerToContent(e, out _, out var pressPdfX, out var pressPdfY)
                ? new PdfViewerControl.StickyNoteDragCandidate(
                    stickyNotePageNumber, stickyNoteHit.Rect, cardRect, _viewer.GetPressPoint(e), pressPdfX, pressPdfY)
                : null;

            // No content mapping (shouldn't happen — the hit test above just
            // used the same mapping — but fail toward the always-worked
            // click behavior rather than silently eating the press).
            if (_viewer._stickyNoteDragCandidate == null)
            {
                _viewer.RaiseStickyNoteClicked( new StickyNoteClickedEventArgs(stickyNotePageNumber, stickyNoteHit.Rect));
            }

            e.Handled = true;
            return;
        }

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

        if (_viewer.InteractionMode == InteractionMode.None)
        {
            // #2320: with no tool active, a left press on text selects it, as in
            // every other reader; anywhere else the press pans (OnPanPointerPressed).
            if (!e.GetCurrentPoint(_viewer).Properties.IsLeftButtonPressed)
                return;
            if (!IsPointerOverText(e))
            {
                // #2387: a click (not a pan) off text clears the selection; decided on release.
                _noToolClickStart = e.GetPosition(_viewer);
                return;
            }
            _ambientTextSelection = true;
        }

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

        var point = _viewer.GetPressPoint(e);
        _viewer._dragStart = point;
        _viewer._isDragging = true;

        if (_viewer.InteractionMode == InteractionMode.PathAnnotation)
        {
            if (_viewer.PathCaptureKind == PathCaptureKind.Vertices)
            {
                // A vertex gesture spans clicks, so it is NOT a drag. Clearing
                // the drag flag here is what stops pointer-moved from treating
                // the walk between vertices as a stroke.
                _viewer._isDragging = false;

                // A double-click FINISHES the path; it must not also plant the
                // duplicate vertex its first click already planted. A slow second
                // click on the last point is the same wish, and a click back on the
                // first point closes the shape.
                if (e.ClickCount >= 2 || (_vertexDips.Count >= 2 && IsSameSpot(point, _vertexDips[^1])))
                {
                    FinishVertexPath();
                }
                else if (_vertexDips.Count >= 3 && IsSameSpot(point, _vertexDips[0]))
                {
                    AppendVertex(_vertexDips[0]);
                    FinishVertexPath();
                }
                else
                {
                    AppendVertex(point);
                }

                e.Handled = true;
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
            {
                // Continuous reading view: select on the page under the pointer,
                // drawing onto that page's own overlay (#815).
                _viewer.ContinuousPart.BeginContinuousTextSelection(e);
            }
            else
            {
                // Single-page: hit-test letters instead of drawing a 2-D
                // rectangle (the view's BeginLetterSelection).
                _viewer.SinglePagePart.BeginLetterSelection(point);
            }
        }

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

        if (_selectionDragPress is { } dragPress)
        {
            if (!e.GetCurrentPoint(_viewer).Properties.IsLeftButtonPressed)
            {
                _selectionDragPress = null; // the release went elsewhere
            }
            else
            {
                e.Handled = true;
                var moved = e.GetPosition(_viewer) - dragPress.GetPosition(_viewer);
                if (Math.Abs(moved.X) + Math.Abs(moved.Y) < ViewerWheelPan.LeftPanStartDistance)
                    return;
                _selectionDragPress = null;
                _viewer.RaiseSelectionDragRequested( dragPress);
                return;
            }
        }

        // Link hover feedback (cursor + status text) is an ambient affordance
        // like the click handler above — active in any interaction mode,
        // including mid-drag would be misleading, so skip while dragging (#625).
        // This now runs on *every* pointer move (previously pointer-moved
        // did nothing at all outside a drag), so it must never throw — a
        // cosmetic hover-feedback bug must not be able to break clicking or
        // scrolling by corrupting the interaction pipeline.
        if (!_viewer._isDragging)
        {
            try
            {
                var hoveredLink = HitTestLinkForEvent(e);
                // Link wins: it already owns the status line (#625), so an
                // annotation hover is only reported when the pointer is not
                // over a link.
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
            // Continuous reading view: extend the per-page highlight (#815).
            _viewer.ContinuousPart.UpdateContinuousTextSelection(e);
        }
        else if (IsSelectingText)
        {
            // Letter-by-letter highlight as the user drags from anchor. Nothing
            // to extend, or the same letter as before: not handled, as always.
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

        if (_viewer.InteractionMode == InteractionMode.Redaction)
        {
            var endPoint = _viewer.GetPressPoint(e);
            var rect = CreateRect(_viewer._dragStart, endPoint);
            // GetPressPoint returns coordinates in the rendered page's
            // pre-zoom DIP/pixel space. Do not divide by ZoomLevel here;
            // doing so shifts the selected area before redaction conversion.
            // See issue #472.
            _viewer.RaiseRedactionDrawn( new RedactionDrawnEventArgs(_viewer.ViewerDipsRect(rect, _viewer.CurrentPage)));
            ClearTemporaryDrawings();
        }
        else if (_viewer.InteractionMode == InteractionMode.FormAuthoring)
        {
            var endPoint = _viewer.GetPressPoint(e);
            var dipRect = CreateRect(_viewer._dragStart, endPoint);
            ClearTemporaryDrawings();
            // Convert from viewer DIPs to PDF points (Y-flipped).
            if (_viewer.Document != null && dipRect.Width > 4 && dipRect.Height > 4)
            {
                var page = _viewer.ShownPage(_viewer.Document, _viewer.CurrentPage);
                var pdfRect = PdfCoordinateMapper
                    .ToContentPoints(page, _viewer.ViewerDipsRect(dipRect, _viewer.CurrentPage))
                    .ToPdfRectangle()
                    .Normalize();
                _viewer.RaiseFormFieldRectDrawn(
                    new FormFieldRectDrawnEventArgs(pdfRect, _viewer.CurrentPage));
            }
        }
        else if (_viewer.InteractionMode == InteractionMode.ShapeAnnotation)
        {
            var endPoint = _viewer.GetPressPoint(e);
            var dipRect = CreateRect(_viewer._dragStart, endPoint);
            ClearTemporaryDrawings();
            if (_viewer.Document != null && dipRect.Width > 4 && dipRect.Height > 4)
            {
                var page = _viewer.ShownPage(_viewer.Document, _viewer.CurrentPage);
                var pdfRect = PdfCoordinateMapper
                    .ToContentPoints(page, _viewer.ViewerDipsRect(dipRect, _viewer.CurrentPage))
                    .ToPdfRectangle()
                    .Normalize();
                _viewer.RaiseShapeAnnotationRectDrawn(
                    new ShapeAnnotationRectDrawnEventArgs(pdfRect, _viewer.CurrentPage));
            }
        }
        else if (_viewer.InteractionMode == InteractionMode.Crop)
        {
            var dipRect = CreateRect(_viewer._dragStart, _viewer.GetPressPoint(e));
            ClearTemporaryDrawings();
            if (_viewer.Document != null && dipRect.Width > 4 && dipRect.Height > 4)
            {
                var page = _viewer.ShownPage(_viewer.Document, _viewer.CurrentPage);
                var pdfRect = PdfCoordinateMapper
                    .ToContentPoints(page, _viewer.ViewerDipsRect(dipRect, _viewer.CurrentPage))
                    .ToPdfRectangle()
                    .Normalize();
                _viewer.RaiseCropRectDrawn( new CropRectDrawnEventArgs(pdfRect, _viewer.CurrentPage));
            }
        }
        else if (_viewer.InteractionMode == InteractionMode.PathAnnotation)
        {
            var endPoint = _viewer.GetPressPoint(e);
            ExtendFreehandStroke(endPoint);
            if (_viewer.PathCaptureKind == PathCaptureKind.Segment && _freehandDips.Count > 0 &&
                IsSameSpot(_freehandDips[0], endPoint))
            {
                // A click, not a drag: the first one starts the line and the next one ends
                // it. A second click on the start drops it.
                if (_segmentAwaitsEnd) CancelPathInProgress();
                else _segmentAwaitsEnd = true;
            }
            else
            {
                EndFreehandStroke();
            }
        }
        else if (_viewer.InteractionMode == InteractionMode.Typewriter)
        {
            var endPoint = _viewer.GetPressPoint(e);
            ClearTemporaryDrawings();
            // Click-to-place OR drag-to-size — both land here (#780). A plain
            // click (start == end) yields a default-sized box at the point;
            // a real drag yields a box sized to the gesture. The old
            // `Width > 4 && Height > 4` gate was dead: it ran on the
            // post-normalize rect, which is never sub-4, so a click already
            // slipped through — now it is an intentional, documented path.
            _viewer.SinglePagePart.CreateTypewriterTextFromPointer(_viewer._dragStart, endPoint);
        }
        else if (selectingText && IsWithinClick(e.GetPosition(_viewer) - _textSelectionPress))
        {
            // A click selects nothing. It used to take the nearest letter, however far away, and
            // an armed Highlight marked it.
            ClearTextSelectionAfterClick();
        }
        else if (selectingText && _viewer.ViewMode == PdfViewMode.Continuous)
        {
            // Continuous reading view: finalize the per-page selection (#815).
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

        e.Handled = true;
    }



    /// <summary>
    /// Link hit-test for a pointer event in whatever view mode is active
    /// (#667). Single-page mode reads the pointer relative to the overlay
    /// canvas (bitmap-native, pre-zoom — see <see cref="GetPressPoint"/>);
    /// continuous mode maps the pointer through the per-slot geometry the
    /// tile renderer already uses. Both end in the same PDF content-space
    /// rect containment, so a link behaves identically in either mode.
    /// </summary>
    internal PdfLink? HitTestLinkForEvent(PointerEventArgs e)
    {
        if (!TryMapPointerToContent(e, out var pageNumber, out var pdfX, out var pdfY))
            return null;
        var links = _viewer.PageCaches.Links(pageNumber);
        return links.Count == 0 ? null : FindLinkAt(links, pdfX, pdfY);
    }


    /// <summary>
    /// Pointer position -> (page, PDF content point), for BOTH view modes.
    ///
    /// <para>This is the one place the coordinate math lives. Link hover
    /// (#625/#667) and annotation hover (#1074) both call it, so adding a
    /// second interactive overlay cannot introduce a second, subtly different
    /// mapping — which is the drift shape #992 spent a rewrite eliminating in
    /// the content-stream parsers. Everything below is the arithmetic that was
    /// already here, moved, not changed.</para>
    /// </summary>
    internal bool TryMapPointerToContent(
        PointerEventArgs e, out int pageNumber, out double pdfX, out double pdfY) =>
        TryMapPointerToContent(ActiveHitSurface, e, out pageNumber, out pdfX, out pdfY);


    /// <summary>
    /// The funnel for one view's surface (#1842): the surface says which page is under
    /// the pointer and where, tagged with its own DIP space and scale, and this performs
    /// the one conversion to content points.
    /// </summary>
    internal bool TryMapPointerToContent(
        IPageHitSurface surface, PointerEventArgs e, out int pageNumber, out double pdfX, out double pdfY)
    {
        pageNumber = 0; pdfX = 0; pdfY = 0;
        var doc = _viewer.Document;
        if (doc == null) return false;
        if (!surface.TryMapPointToPage(e, out pageNumber, out var pagePoint)) return false;

        var point = PdfCoordinateMapper.ToContentPoints(_viewer.ShownPage(doc, pageNumber), pagePoint);
        pdfX = point.X; pdfY = point.Y;
        return true;
    }


    /// <summary>
    /// The annotation under the pointer whose <c>/Contents</c> is worth showing
    /// (#1074), or null.
    ///
    /// <para><b>Links deliberately do not participate.</b> A Link IS an
    /// annotation, but it already has its own hover affordance — Hand cursor
    /// plus the target in the status bar (#625) — and showing both would put
    /// two competing strings in one status line. Link wins; see
    /// <see cref="UpdateAnnotationHoverState"/>'s caller.</para>
    /// </summary>
    internal PdfAnnotation? HitTestAnnotationForEvent(PointerEventArgs e)
    {
        if (!TryMapPointerToContent(e, out var pageNumber, out var pdfX, out var pdfY))
            return null;

        var annots = _viewer.PageCaches.Annotations(pageNumber);
        if (annots.Count == 0) return null;

        // Topmost first: /Annots is painted in array order, so the LAST entry
        // is the one on top and therefore the one a click would reach.
        for (var i = annots.Count - 1; i >= 0; i--)
        {
            var a = annots[i];
            if (a.Subtype == PdfAnnotationSubtype.Link || a.IsThreadedReply) continue;
            if (a.Flags.HasFlag(PdfAnnotationFlags.Hidden)) continue;
            if (a.Flags.HasFlag(PdfAnnotationFlags.NoView)) continue;
            if (!IsCategoryShown(a)) continue;
            if (a.IsReadOnly) continue; // #2508: ReadOnly shows no hover text
            if (string.IsNullOrWhiteSpace(a.Contents) && string.IsNullOrWhiteSpace(a.Author))
                continue;

            if (ContainsPoint(a, pageNumber, pdfX, pdfY)) return a;
        }
        return null;
    }


    /// <summary>
    /// The topmost annotation a right-click can act on (#1815): unlike <see cref="HitTestAnnotationForEvent"/>
    /// it does not require text worth hovering, since a highlight or an ink stroke has none, but it skips
    /// what a right-click must not delete: links, popups (they go with their note), form fields and hidden
    /// annotations.
    /// </summary>
    internal PdfAnnotation? HitTestAnnotationForContextMenu(PointerEventArgs e) =>
        TryMapPointerToContent(e, out var pageNumber, out var pdfX, out var pdfY)
            ? ContextMenuAnnotationAt(pageNumber, pdfX, pdfY)
            : null;


    internal PdfAnnotation? ContextMenuAnnotationAt(int pageNumber, double pdfX, double pdfY)
    {
        var annots = _viewer.PageCaches.Annotations(pageNumber);
        for (var i = annots.Count - 1; i >= 0; i--)
        {
            var a = annots[i];
            if (a.Subtype is PdfAnnotationSubtype.Link or PdfAnnotationSubtype.Popup or PdfAnnotationSubtype.Widget) continue;
            if (a.IsThreadedReply) continue; // #2372: drawn in its thread, not on the page
            if (a.Flags.HasFlag(PdfAnnotationFlags.Hidden) || a.Flags.HasFlag(PdfAnnotationFlags.NoView)) continue;
            if (!IsCategoryShown(a)) continue;
            if (a.IsReadOnly) continue; // #2508: ReadOnly does not respond to clicks
            if (ContainsPoint(a, pageNumber, pdfX, pdfY)) return a;
        }
        return null;
    }


    /// <summary>
    /// Click-to-reopen hit test (#1788) — deliberately narrower than
    /// <see cref="HitTestAnnotationForEvent"/>: only /Text (a Popup itself
    /// carries no /Contents/T and never lands here; every other subtype has
    /// no click-to-edit affordance yet). No blank-contents/author gate either
    /// — <c>AddTextAnnotation</c> already refuses empty /Contents, so every
    /// note reaching this hit test has something to show.
    /// </summary>
    internal PdfAnnotation? HitTestStickyNoteForEvent(PointerEventArgs e, out int pageNumber)
    {
        pageNumber = 0;
        if (!TryMapPointerToContent(e, out var mappedPage, out var pdfX, out var pdfY))
            return null;
        pageNumber = mappedPage;
        return StickyNoteAt(mappedPage, pdfX, pdfY);
    }


    internal PdfAnnotation? StickyNoteAt(int pageNumber, double pdfX, double pdfY)
    {
        var annots = _viewer.PageCaches.Annotations(pageNumber);
        for (var i = annots.Count - 1; i >= 0; i--)
        {
            var a = annots[i];
            if (a.Subtype != PdfAnnotationSubtype.Text || a.IsThreadedReply) continue;
            if (a.Flags.HasFlag(PdfAnnotationFlags.Hidden)) continue;
            if (a.Flags.HasFlag(PdfAnnotationFlags.NoView)) continue;
            if (!IsCategoryShown(a)) continue;
            if (a.IsReadOnly) continue; // #2508: a ReadOnly note neither opens nor moves
            if (ContainsPoint(a, pageNumber, pdfX, pdfY)) return a;
        }
        return null;
    }


    /// <summary>
    /// Where a page-space rect currently lands in this control's own
    /// coordinate space (#1788) — for a host positioning its own overlay UI
    /// (the sticky-note popup, a text box being typed) over a page rect, in either view. Public because the
    /// coordinate conversion belongs to the ONE boundary crossing
    /// (<c>PdfCoordinateMapper</c>), per CLAUDE.md's "convert once at the
    /// boundary" rule — a host re-deriving this from render DPI and zoom
    /// itself is exactly the drift that rule exists to prevent. Null when
    /// there is no document or the page is out of range.
    /// </summary>
    public Rect? GetViewerPositionForPageRect(int pageNumber, PdfRectangle rect) =>
        ViewerPositionOf(pageNumber, rect, exact: false);


    /// <param name="exact">False gives a thin rect the smallest size a text box has, in single-page view.</param>
    internal Rect? ViewerPositionOf(int pageNumber, PdfRectangle rect, bool exact)
    {
        if (_viewer.Document == null || pageNumber < 1 || pageNumber > _viewer.Document.PageCount)
            return null;
        // #2455: in Continuous view the page sits in its scrolled slot, not where the
        // single-page part would draw it.
        if (_viewer.ViewMode == PdfViewMode.Continuous)
            return _viewer.ContinuousPart.PdfRectToViewerDips(rect, pageNumber);

        // The single-page part maps into its typewriter layer, which sits inside the zoom
        // transform: carry both corners out through it, or the rect is off by the zoom
        // (#2455; the note card was mis-sized at any zoom but 100 %).
        var layer = _viewer.SinglePagePart.TypewriterLayer;
        var local = exact
            ? _viewer.SinglePagePart.PdfRectToExactViewerDips(rect, pageNumber)
            : _viewer.SinglePagePart.PdfRectToViewerDips(rect, pageNumber);
        if (layer == null)
            return local;
        var topLeft = layer.TranslatePoint(local.TopLeft, _viewer);
        var bottomRight = layer.TranslatePoint(local.BottomRight, _viewer);
        return topLeft is { } a && bottomRight is { } b ? new Rect(a, b) : null;
    }


    /// <summary>
    /// The page under a point of this control, and where on it in PDF content points: the inverse of
    /// <see cref="GetViewerPositionForPageRect"/>, for a host that places something on the page itself
    /// (#2586). In single-page view a point beside the page maps to the page shown, beyond its edges.
    /// False when there is no page there.
    /// </summary>
    public bool TryGetPagePoint(Point point, out int pageNumber, out double pdfX, out double pdfY)
    {
        pdfX = 0;
        pdfY = 0;
        pageNumber = 0;
        if (_viewer.Document is not { } document || !ActiveHitSurface.TryMapPointToPage(point, out pageNumber, out var pagePoint))
            return false;
        var content = PdfCoordinateMapper.ToContentPoints(_viewer.ShownPage(document, pageNumber), pagePoint);
        pdfX = content.X;
        pdfY = content.Y;
        return true;
    }


    /// <summary>
    /// Click/drag threshold in viewer DIPs (#1794) — a press-and-release on a
    /// resting note within this distance is a click (enter edit in place);
    /// past it, a drag (move the note). Matches the "4-6 DIPs" a plain click
    /// with an unsteady hand still produces, without so wide a deadzone that a
    /// real short drag reads as a click.
    /// </summary>
    internal const double StickyNoteDragThreshold = 5.0;


    /// <summary>
    /// Resolve the sticky-note candidate <see cref="OnInteractionLayerPointerPressed"/>
    /// staged: a plain click re-fires the existing #1788 <see cref="StickyNoteClicked"/>
    /// behavior; a drag past <see cref="StickyNoteDragThreshold"/> fires
    /// <see cref="StickyNoteMoved"/> instead (#1794).
    /// </summary>
    /// <remarks>
    /// Maps BOTH the press and release points through <see cref="TryMapPointerToContent"/>
    /// rather than scaling a DIPs delta — that one call already carries the
    /// y-flip and zoom the "convert once at the boundary" rule exists for, so
    /// subtracting its two outputs handles both for free. If the release maps
    /// to no page, or a DIFFERENT page than the press, the move is cancelled
    /// (treated as neither a click nor a move) rather than silently
    /// relocating the note across pages or off the document entirely.
    /// </remarks>
    internal void ResolveStickyNoteDragOrClick(PdfViewerControl.StickyNoteDragCandidate candidate, PointerEventArgs e)
    {
        var releaseDips = _viewer.GetPressPoint(e);
        var movedPastThreshold =
            Math.Abs(releaseDips.X - candidate.PressDips.X) > StickyNoteDragThreshold ||
            Math.Abs(releaseDips.Y - candidate.PressDips.Y) > StickyNoteDragThreshold;

        if (!movedPastThreshold)
        {
            _viewer.RaiseStickyNoteClicked( new StickyNoteClickedEventArgs(candidate.PageNumber, candidate.IconRect));
            return;
        }

        if (!TryMapPointerToContent(e, out var releasePageNumber, out var releasePdfX, out var releasePdfY) ||
            releasePageNumber != candidate.PageNumber ||
            _viewer.Document == null)
        {
            return;
        }

        // #2455: at rest a note is its icon, so a drag moves the note: its own /Rect, kept on the
        // page, and its card by the same distance, so the card still opens beside the icon.
        var page = _viewer.Document.GetPage(candidate.PageNumber);
        var dx = releasePdfX - candidate.PressPdfX;
        var dy = releasePdfY - candidate.PressPdfY;
        var newIconRect = ClampRectToPage(Translate(candidate.IconRect, dx, dy), page);
        dx = newIconRect.Left - candidate.IconRect.Left;
        dy = newIconRect.Bottom - candidate.IconRect.Bottom;
        var newCardRect = ClampRectToPage(Translate(candidate.CardRect, dx, dy), page);

        _viewer.RaiseStickyNoteMoved( new StickyNoteMovedEventArgs(candidate.PageNumber, candidate.IconRect, newIconRect, newCardRect));
    }


    /// <summary>
    /// Keep a moved note's rect inside its page's /MediaBox by translating it
    /// (never resizing) — the drag counterpart of
    /// <c>MainWindowViewModel.ClampRectToPage</c>, which does the same for a
    /// freshly-placed note. Not shared code: the two live on opposite sides of
    /// the ViewModel/Control boundary and each is a few lines.
    /// </summary>
    internal static PdfRectangle Translate(PdfRectangle rect, double dx, double dy) =>
        new(rect.Left + dx, rect.Bottom + dy, rect.Right + dx, rect.Top + dy);


    internal static PdfRectangle ClampRectToPage(PdfRectangle rect, PdfPage page)
    {
        var box = page.MediaBox.Normalize();
        var width = rect.Right - rect.Left;
        var height = rect.Top - rect.Bottom;

        var left = Math.Clamp(rect.Left, box.Left, Math.Max(box.Left, box.Right - width));
        var bottom = Math.Clamp(rect.Bottom, box.Bottom, Math.Max(box.Bottom, box.Top - height));

        return new PdfRectangle(left, bottom, left + width, bottom + height);
    }


    /// <summary>
    /// Whether (<paramref name="x"/>, <paramref name="y"/>) on page <paramref name="pageNumber"/>
    /// is on the annotation as drawn: <see cref="PdfAnnotation.DisplayBox"/>, the box the
    /// renderer draws it in. A note is its fixed-size icon whatever its /Rect (§12.5.6.4), and
    /// NoZoom and NoRotate appearances keep their on-screen size and stay upright (#2505), so
    /// the box depends on the page's /Rotate and the zoom, exactly as the drawing does.
    /// </summary>
    internal bool ContainsPoint(PdfAnnotation a, int pageNumber, double x, double y)
    {
        var rotation = _viewer.Document is { } doc && pageNumber >= 1 && pageNumber <= doc.PageCount
            ? _viewer.ShownPage(doc, pageNumber).Rotation
            : 0;
        var r = a.DisplayBox(rotation, _viewer.ZoomLevel).Normalize();
        return x >= r.Left && x <= r.Right && y >= r.Bottom && y <= r.Top;
    }


    /// <summary>
    /// Whether the page is drawing annotations of this kind. One the user has hidden shows no
    /// hover text or lock and takes no click.
    /// </summary>
    internal bool IsCategoryShown(PdfAnnotation a) =>
        _viewer.ShowAnnotations && (a.Subtype is PdfAnnotationSubtype.Widget or PdfAnnotationSubtype.Link
            ? _viewer.ShowFieldAndLinkAnnotations
            : _viewer.ShowCommentAnnotations);


    private PdfAnnotation? _lastHoveredAnnotation;

    internal void ForgetHoveredAnnotation() => _lastHoveredAnnotation = null;


    /// <summary>
    /// Raise <see cref="AnnotationHovered"/> on genuine enter/exit, mirroring
    /// <see cref="UpdateLinkHoverState"/>'s reference-compare so it is a no-op
    /// while the pointer sits inside the same annotation.
    /// </summary>
    internal void UpdateAnnotationHoverState(PdfAnnotation? annot, int pageNumber = 0)
    {
        if (ReferenceEquals(annot, _lastHoveredAnnotation)) return;
        var previous = _lastHoveredAnnotation;
        _lastHoveredAnnotation = annot;

        _viewer.RaiseAnnotationHovered(
            new AnnotationHoveredEventArgs(annot == null ? null : DescribeAnnotation(annot)));

        // #2455: a note's icon, for a host that opens notes on hover.
        if (annot?.Subtype == PdfAnnotationSubtype.Text && pageNumber > 0)
            _viewer.RaiseStickyNoteHovered( new StickyNoteHoveredEventArgs(pageNumber, annot.Rect));
        else if (previous?.Subtype == PdfAnnotationSubtype.Text)
            _viewer.RaiseStickyNoteHovered( new StickyNoteHoveredEventArgs(0, null));
    }


    /// <summary>
    /// One line: author, then the note. Truncated, because /Contents has no
    /// length limit and a status bar does.
    /// </summary>
    internal static string? DescribeAnnotation(PdfAnnotation annot)
    {
        const int maxContents = 200;

        // #2478: a form field's /T is its internal name, not an author, and the
        // field's own tooltip already describes it; say nothing in the status bar.
        if (annot.Subtype == PdfAnnotationSubtype.Widget)
            return null;

        // Collapse newlines: a multi-line note must not break the status line.
        var contents = (annot.Contents ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (contents.Length > maxContents)
            contents = contents[..maxContents] + "…";

        // #1205: the AUTHOR is an identity claim made by the document, shown in
        // the status bar next to the note's prose. Escape it so an embedded bidi
        // control cannot make one person's comment appear to be another's. The
        // note body above stays prose and is left alone beyond newline
        // collapsing, per the issue's "preserve ordinary PDF prose" rule.
        var author = Excise.Core.Primitives.UnicodeTextSafety.EscapeForDisplay(
            (annot.Author ?? "").Trim());
        var subtype = annot.Subtype.ToString();

        if (author.Length > 0 && contents.Length > 0) return $"{subtype} — {author}: {contents}";
        if (contents.Length > 0) return $"{subtype} — {contents}";
        if (author.Length > 0) return $"{subtype} — {author}";
        return subtype;
    }


    /// <summary>Rect containment over a page's link annotations, in PDF content points.</summary>
    internal static PdfLink? FindLinkAt(IReadOnlyList<PdfLink> links, double pdfX, double pdfY)
    {
        foreach (var link in links)
        {
            var r = link.Rect;
            if (pdfX >= r.Left && pdfX <= r.Right &&
                pdfY >= r.Bottom && pdfY <= r.Top)
                return link;
        }
        return null;
    }


    /// <summary>
    /// Cursor + <see cref="LinkHovered"/> feedback for whatever link (if any)
    /// is currently under the pointer (#625). Reference-compares against the
    /// last hover target so this is a no-op while the pointer sits still or
    /// moves within the same link's rect, and only fires on genuine enter/exit.
    /// </summary>
    // Cursor instances are created LAZILY on first use, never in a static/field
    // initializer: constructing a Cursor needs Avalonia's platform cursor
    // factory, which does not exist at type-initialization time (#831 — a static
    // readonly here crashed PdfViewerControl's static ctor under the test host).
    private Cursor? _ibeamCursor;

    private Cursor? _handCursor;

    internal Cursor IbeamCursor => _ibeamCursor ??= new Cursor(StandardCursorType.Ibeam);

    internal Cursor HandCursor => _handCursor ??= new Cursor(StandardCursorType.Hand);


    /// <summary>
    /// Cursor reflects the affordance under the pointer on EVERY move: Hand
    /// over a link or a sticky note (#1797 — hovering a note gave no visual
    /// hint it was clickable), I-beam when text selection is active (#831),
    /// else the default arrow. Called every move regardless of whether the
    /// hover target CHANGED — <see cref="UpdateAnnotationHoverState"/>'s own
    /// change-gate exists for firing its STATUS event once, not for the
    /// cursor, which must keep reasserting Hand while the pointer sits still
    /// over an unchanging note. Cursor instances are cached; setting the same
    /// value is a no-op in Avalonia.
    /// </summary>
    internal void UpdateHoverCursor(PdfLink? link, PdfAnnotation? annotation, bool overText = false, bool overSelection = false)
    {
        _viewer.Cursor = link != null || annotation?.Subtype == PdfAnnotationSubtype.Text
            ? HandCursor
            : !overSelection && (_viewer.InteractionMode == InteractionMode.TextSelection || overText)
                ? IbeamCursor
                : Cursor.Default;
    }


    /// <summary>
    /// True while a drag selects text: in the text-selection tool, or with no tool active when the
    /// press landed on text (#2320).
    /// </summary>
    internal bool IsSelectingText =>
        _viewer.InteractionMode == InteractionMode.TextSelection || _ambientTextSelection;


    /// <summary>Where the press that began selecting text was.</summary>
    private Point _textSelectionPress;


    internal static bool IsWithinClick(Vector moved) => Math.Abs(moved.X) + Math.Abs(moved.Y) < ViewerWheelPan.LeftPanStartDistance;


    /// <summary>A no-tool press landed on text and is selecting it (#2320).</summary>
    private bool _ambientTextSelection;


    /// <summary>A left press on selected text that has not yet moved far enough to drag it (#2462).</summary>
    private PointerPressedEventArgs? _selectionDragPress;


    internal bool CanStartSelectionDrag =>
        _viewer.IsSelectionDragEnabled && _viewer.HasSelectionDragRequested &&
        _viewer.InteractionMode is InteractionMode.None or InteractionMode.TextSelection;


    /// <summary>
    /// Whether a press is on selected text, and so may drag it. The second press of a double-click
    /// selects again instead.
    /// </summary>
    internal bool MayDragSelection(PointerPressedEventArgs e) =>
        CanStartSelectionDrag && e.ClickCount == 1 &&
        e.GetCurrentPoint(_viewer).Properties.IsLeftButtonPressed && IsPointerOverSelection(e);


    /// <summary>Whether the pointer is on the highlight of the selected text, in either view.</summary>
    internal bool IsPointerOverSelection(PointerEventArgs e) =>
        _viewer.ViewMode == PdfViewMode.Continuous
            ? TryMapPointerToContent(e, out var pageNumber, out var pdfX, out var pdfY) &&
              _viewer.ContinuousPart.IsOverSelection(pageNumber, pdfX, pdfY)
            : _viewer.SinglePagePart.IsOverSelection(e);


    /// <summary>
    /// Whether <paramref name="point"/> is on one of a selection's glyph boxes, or in a word gap
    /// between two of them on a line.
    /// </summary>
    internal static bool IsOnHighlight(IEnumerable<Rect> glyphs, Point point)
    {
        bool before = false, after = false;
        foreach (var r in glyphs)
        {
            if (point.Y < r.Top || point.Y > r.Bottom) continue;
            if (point.X >= r.Left && point.X <= r.Right) return true;
            if (point.X > r.Right) before |= point.X - r.Right <= r.Height;
            else after |= r.Left - point.X <= r.Height;
        }
        return before && after;
    }


    /// <summary>Where a no-tool press off text went down; a release near it is a click (#2387).</summary>
    private Point? _noToolClickStart;


    /// <summary>
    /// A click off text with no tool active clears the selection, as in other readers (#2387):
    /// both views' highlights, and an empty <see cref="TextSelected"/> so the host drops its copy.
    /// </summary>
    internal void ClearTextSelectionAfterClick() => ClearTextSelection();


    /// <summary>Select nothing: both views' highlights go, and an empty <see cref="TextSelected"/> tells the host.</summary>
    public void ClearTextSelection()
    {
        _viewer.ForgetFingerSelection();
        _viewer.ClearSelectionHighlight();
        _viewer.ClearContinuousSelectionHighlight();
        _viewer.RaiseTextSelected( new TextSelectedEventArgs(string.Empty, null, System.Array.Empty<PdfRectangle>()));
    }


    /// <summary>
    /// Whether the pointer is on a line of text: inside a glyph, or between glyphs of one line
    /// (a word space), so a drag started between two words still selects (#2320). Never throws:
    /// it runs on every pointer move with no tool active. <paramref name="cachedLettersOnly"/>
    /// is for the hover cursor: it never extracts a page's letters on a pointer move, so a heavy
    /// page the pointer crosses cannot stall input; a press extracts them as the selection tool does.
    /// </summary>
    internal bool IsPointerOverText(PointerEventArgs e, bool cachedLettersOnly = false)
    {
        try
        {
            return TryMapPointerToContent(e, out var pageNumber, out var pdfX, out var pdfY) &&
                   IsOverText(pageNumber, pdfX, pdfY, cachedLettersOnly);
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            return false;
        }
    }


    internal bool IsOverText(int pageNumber, double pdfX, double pdfY, bool cachedLettersOnly)
    {
        var page = _viewer.Document!.GetPage(pageNumber);
        var letters = cachedLettersOnly ? page.CachedLettersOrNull : page.Letters;
        if (letters == null || letters.Count == 0)
            return false;
        var nearest = TextSelectionEngine.HitTest(letters, pdfX, pdfY);
        if (nearest == null)
            return false;
        var r = nearest.GlyphRectangle;
        var slack = Math.Max(1.0, r.Top - r.Bottom) * 0.5;
        return pdfY >= r.Bottom && pdfY <= r.Top &&
               pdfX >= r.Left - slack && pdfX <= r.Right + slack;
    }


    internal void UpdateLinkHoverState(PdfLink? link)
    {
        // The LinkHovered STATUS event only fires on a genuine enter/exit.
        if (ReferenceEquals(link, _viewer._lastHoveredLink))
            return;
        _viewer._lastHoveredLink = link;

        if (link == null)
        {
            _viewer.RaiseLinkHovered( new LinkHoveredEventArgs(null));
            return;
        }

        var displayText = link.Kind switch
        {
            PdfLinkKind.ExternalUri => link.Uri,
            PdfLinkKind.InternalDestination => $"Go to page {link.DestinationPage}",
            PdfLinkKind.Dangerous => "Blocked link",
            _ => null
        };
        _viewer.RaiseLinkHovered( new LinkHoveredEventArgs(displayText));
    }



    internal static Rect UnionRects(IReadOnlyList<Rect> rects)
    {
        var x1 = double.PositiveInfinity; var y1 = double.PositiveInfinity;
        var x2 = double.NegativeInfinity; var y2 = double.NegativeInfinity;
        foreach (var r in rects)
        {
            if (r.X < x1) x1 = r.X;
            if (r.Y < y1) y1 = r.Y;
            if (r.Right > x2) x2 = r.Right;
            if (r.Bottom > y2) y2 = r.Bottom;
        }
        return new Rect(x1, y1, x2 - x1, y2 - y1);
    }



    internal static Rect CreateRect(Point p1, Point p2)
    {
        var left = Math.Min(p1.X, p2.X);
        var top = Math.Min(p1.Y, p2.Y);
        var right = Math.Max(p1.X, p2.X);
        var bottom = Math.Max(p1.Y, p2.Y);

        return new Rect(left, top, right - left, bottom - top);
    }


    private Rectangle? _tempRedactionRect;


    internal void DrawTemporaryRedactionRectangle(Point start, Point end)
    {
        if (_viewer.SinglePagePart.InteractionLayer == null) return;

        var rect = CreateRect(start, end);

        if (_tempRedactionRect == null)
        {
            _tempRedactionRect = new Rectangle
            {
                Fill = new SolidColorBrush(Color.FromArgb(0x40, 0x00, 0x00, 0x00)), // Semi-transparent black
                Stroke = Brushes.Red,
                StrokeThickness = 2,
                StrokeDashArray = new AvaloniaList<double> { 5, 5 }
            };
            _viewer.SinglePagePart.InteractionLayer.Children.Add(_tempRedactionRect);
        }

        Canvas.SetLeft(_tempRedactionRect, rect.X);
        Canvas.SetTop(_tempRedactionRect, rect.Y);
        _tempRedactionRect.Width = rect.Width;
        _tempRedactionRect.Height = rect.Height;
        _tempRedactionRect.IsVisible = true;
    }


    private Rectangle? _tempTypewriterRect;


    internal void DrawTemporaryTypewriterRectangle(Point start, Point end)
    {
        if (_viewer.SinglePagePart.InteractionLayer == null)
            return;

        var rect = CreateRect(start, end);

        if (_tempTypewriterRect == null)
        {
            _tempTypewriterRect = new Rectangle
            {
                Fill = new SolidColorBrush(Color.FromArgb(0x24, 0x00, 0x7A, 0xCC)),
                Stroke = new SolidColorBrush(Color.FromArgb(0xEE, 0x00, 0x7A, 0xCC)),
                StrokeThickness = 1.5,
                StrokeDashArray = new global::Avalonia.Collections.AvaloniaList<double> { 4, 3 },
            };
            _viewer.SinglePagePart.InteractionLayer.Children.Add(_tempTypewriterRect);
        }

        Canvas.SetLeft(_tempTypewriterRect, rect.X);
        Canvas.SetTop(_tempTypewriterRect, rect.Y);
        _tempTypewriterRect.Width = rect.Width;
        _tempTypewriterRect.Height = rect.Height;
        _tempTypewriterRect.IsVisible = true;
    }


    private global::Avalonia.Controls.Shapes.Path? _tempCropShade;


    /// <summary>The page outside the crop is dimmed, so what stays reads as what stays (#2375).</summary>
    internal void DrawTemporaryCropRectangle(Point start, Point end)
    {
        if (_viewer.SinglePagePart.InteractionLayer is not { } layer)
            return;

        if (_tempCropShade == null)
        {
            _tempCropShade = new global::Avalonia.Controls.Shapes.Path
            {
                Fill = new SolidColorBrush(Color.FromArgb(0x80, 0x00, 0x00, 0x00)),
                Stroke = new SolidColorBrush(Color.FromArgb(0xEE, 0x00, 0x7A, 0xCC)),
                StrokeThickness = 1.5,
            };
            layer.Children.Add(_tempCropShade);
        }

        // The layer is an unsized Canvas inside the overlay, which has the page's size.
        var page = new Rect(_viewer.SinglePagePart.OverlayCanvas.Bounds.Size);
        _tempCropShade.Data = new GeometryGroup
        {
            FillRule = FillRule.EvenOdd,
            Children =
            {
                new RectangleGeometry(page),
                new RectangleGeometry(CreateRect(start, end).Intersect(page)),
            },
        };
        _tempCropShade.IsVisible = true;
    }


    internal void ClearTemporaryDrawings()
    {
        if (_tempCropShade != null)
        {
            _tempCropShade.IsVisible = false;
        }

        if (_tempRedactionRect != null)
        {
            _tempRedactionRect.IsVisible = false;
        }


        if (_tempTypewriterRect != null)
        {
            _tempTypewriterRect.IsVisible = false;
        }

        if (_tempFreehandPath != null)
        {
            _tempFreehandPath.IsVisible = false;
        }

        if (_tempVertexPath != null)
        {
            _tempVertexPath.IsVisible = false;
        }
    }



    #region Freehand path capture (#934 D)

    /// <summary>
    /// The stroke being drawn, in the same pre-zoom DIP space
    /// <see cref="GetPressPoint"/> returns. Converted to content points once,
    /// on release — converting per sample would multiply any mapper cost by
    /// the sample count for no benefit.
    /// </summary>
    private readonly List<Point> _freehandDips = new();

    private Polyline? _tempFreehandPath;


    /// <summary>
    /// Minimum pointer travel, in DIPs, before a sample is kept. Without this
    /// a slow drag emits a sample per compositor frame and an `/InkList` runs
    /// to thousands of near-identical points — a real file-size and
    /// render-cost problem, not a tidiness one.
    /// </summary>
    private const double FreehandMinSampleDistance = 2.0;


    /// <summary>A line's first click is down and its second has not come yet.</summary>
    internal bool SegmentAwaitsEnd => _segmentAwaitsEnd;
    private bool _segmentAwaitsEnd;


    /// <summary>The page a path drawn by clicks was begun on: the user can turn the page before finishing it.</summary>
    private int _pathPage;


    /// <summary>How far apart, in DIPs on the screen, two clicks still count as one spot.</summary>
    private const double SameSpotDistance = 5.0;


    internal bool IsSameSpot(Point a, Point b)
    {
        // Press points are before the zoom; the hand's precision is not.
        var scale = _viewer.ZoomLevel > 0 ? _viewer.ZoomLevel : 1;
        var (dx, dy) = ((a.X - b.X) * scale, (a.Y - b.Y) * scale);
        return (dx * dx) + (dy * dy) <= SameSpotDistance * SameSpotDistance;
    }


    internal void BeginFreehandStroke(Point start)
    {
        _freehandDips.Clear();
        _pathPage = _viewer.CurrentPage;
        _freehandDips.Add(start);
        DrawTemporaryFreehandPath();
    }


    internal void ExtendFreehandStroke(Point point)
    {
        if (_freehandDips.Count == 0)
        {
            _freehandDips.Add(point);
            return;
        }

        // A segment is defined by where the drag STARTED and where it ENDED;
        // the wander in between is not part of it. Keeping only two points is
        // the whole of the difference between this gesture and freehand.
        if (_viewer.PathCaptureKind == PathCaptureKind.Segment)
        {
            if (_freehandDips.Count == 1) _freehandDips.Add(point);
            else _freehandDips[1] = point;
            DrawTemporaryFreehandPath();
            return;
        }

        var last = _freehandDips[^1];
        var dx = point.X - last.X;
        var dy = point.Y - last.Y;
        if ((dx * dx) + (dy * dy) < FreehandMinSampleDistance * FreehandMinSampleDistance)
            return;

        _freehandDips.Add(point);
        DrawTemporaryFreehandPath();
    }


    internal void EndFreehandStroke()
    {
        var dips = _freehandDips.ToList();
        CancelPathInProgress();

        // A click is not a stroke. Core rejects a stroke of fewer than two
        // points outright, so filtering here is what keeps a stray click from
        // surfacing as an exception dialog.
        if (dips.Count < 2 || _viewer.Document == null)
            return;

        var pageNumber = _pathPage;
        if (pageNumber < 1 || pageNumber > _viewer.Document.PageCount)
            return;

        var page = _viewer.ShownPage(_viewer.Document, pageNumber);
        var stroke = dips.Select(d => ToContentPoint(page, d, pageNumber)).ToList();

        _viewer.RaiseAnnotationPathDrawn( new AnnotationPathDrawnEventArgs(
            new List<IReadOnlyList<(double X, double Y)>> { stroke }, pageNumber));
    }


    /// <summary>
    /// One captured pointer sample, in PDF content coordinates.
    ///
    /// A point is a zero-size rectangle, so this runs through the SAME
    /// <see cref="PdfCoordinateMapper"/> path the redaction and form-authoring
    /// drags use rather than repeating the DIP→content arithmetic. That
    /// matters most for `/Rotate 90` pages, where a second implementation is
    /// exactly where the two would drift apart. `ToContentPoints` normalizes,
    /// and a zero-size rect normalizes to itself, so Left/Bottom IS the point.
    /// </summary>
    internal (double X, double Y) ToContentPoint(PdfPage page, Point dip, int pageNumber)
    {
        var r = PdfCoordinateMapper
            .ToContentPoints(page, _viewer.ViewerDipsRect(new Rect(dip.X, dip.Y, 0, 0), pageNumber))
            .ToPdfRectangle();
        return (r.Left, r.Bottom);
    }


    internal void DrawTemporaryFreehandPath()
    {
        if (_viewer.SinglePagePart.InteractionLayer == null) return;

        if (_tempFreehandPath == null)
        {
            _tempFreehandPath = new Polyline
            {
                Stroke = Brushes.Red,
                StrokeThickness = 2,
                StrokeJoin = PenLineJoin.Round,
                StrokeLineCap = PenLineCap.Round,
                IsHitTestVisible = false,
            };
            _viewer.SinglePagePart.InteractionLayer.Children.Add(_tempFreehandPath);
        }

        _tempFreehandPath.Points = new Points(_freehandDips);
        _tempFreehandPath.IsVisible = true;
    }



    #endregion

    #region Vertex path capture (#934 F)

    /// <summary>
    /// Vertices planted so far, in the same pre-zoom DIP space as
    /// <see cref="_freehandDips"/>.
    ///
    /// THE DESIGN DECISION OF THIS ROW: this list is separate from the drag
    /// state and is cleared ONLY on finish, cancel, or a mode/kind change —
    /// never on pointer-press. Freehand and segment gestures begin and end
    /// inside one press-release pair, so they can reset on press; a vertex path
    /// spans many, and resetting on press would erase the path as the user
    /// builds it.
    /// </summary>
    private readonly List<Point> _vertexDips = new();

    private Polyline? _tempVertexPath;


    internal void AppendVertex(Point point)
    {
        if (_vertexDips.Count == 0) _pathPage = _viewer.CurrentPage;
        _vertexDips.Add(point);
        DrawTemporaryVertexPath(point);
    }


    /// <summary>Drop the most recent vertex (Backspace) — an undo for a misclick.</summary>
    internal void RemoveLastVertex()
    {
        if (_vertexDips.Count == 0) return;
        _vertexDips.RemoveAt(_vertexDips.Count - 1);
        if (_vertexDips.Count == 0) ClearTemporaryDrawings();
        else DrawTemporaryVertexPath(_vertexDips[^1]);
    }


    /// <summary>Abandon the path in progress (Escape), planting nothing.</summary>
    internal void CancelPathInProgress()
    {
        _vertexDips.Clear();
        _freehandDips.Clear();
        _segmentAwaitsEnd = false;
        _viewer._isDragging = false;
        ClearTemporaryDrawings();
    }


    /// <summary>
    /// Keep what has been clicked so far of a polygon or polyline: raises
    /// <see cref="AnnotationPathDrawn"/> as a double-click would. For a host about to change the
    /// tool or save. With fewer than <paramref name="minimumPoints"/> there is no shape yet, and
    /// the points are dropped.
    /// </summary>
    public void FinishPathInProgress(int minimumPoints = 2)
    {
        if (_vertexDips.Count == 0)
            return;
        if (_vertexDips.Count < minimumPoints) CancelPathInProgress();
        else FinishVertexPath();
    }


    /// <summary>
    /// End the path and emit it (double-click or Enter).
    ///
    /// A Polygon needs three vertices and a PolyLine two; below that there is
    /// no shape, so the path is dropped rather than sent to Core to be rejected
    /// as an exception the user sees.
    /// </summary>
    internal void FinishVertexPath()
    {
        var dips = _vertexDips.ToList();
        CancelPathInProgress();

        if (dips.Count < 2 || _viewer.Document == null)
            return;

        var pageNumber = _pathPage;
        if (pageNumber < 1 || pageNumber > _viewer.Document.PageCount)
            return;

        var page = _viewer.ShownPage(_viewer.Document, pageNumber);
        var vertices = dips.Select(d => ToContentPoint(page, d, pageNumber)).ToList();

        _viewer.RaiseAnnotationPathDrawn( new AnnotationPathDrawnEventArgs(
            new List<IReadOnlyList<(double X, double Y)>> { vertices }, pageNumber));
    }


    /// <summary>
    /// The planted vertices plus a rubber band to <paramref name="cursor"/>, so
    /// the user can see the edge they are about to commit before clicking.
    /// </summary>
    internal void DrawTemporaryVertexPath(Point cursor)
    {
        if (_viewer.SinglePagePart.InteractionLayer == null) return;

        if (_tempVertexPath == null)
        {
            _tempVertexPath = new Polyline
            {
                Stroke = Brushes.Red,
                StrokeThickness = 2,
                StrokeJoin = PenLineJoin.Round,
                StrokeLineCap = PenLineCap.Round,
                IsHitTestVisible = false,
            };
            _viewer.SinglePagePart.InteractionLayer.Children.Add(_tempVertexPath);
        }

        var points = new List<Point>(_vertexDips) { cursor };
        _tempVertexPath.Points = new Points(points);
        _tempVertexPath.IsVisible = true;
    }


    /// <summary>
    /// Keyboard terminators for the vertex gesture, and for a line waiting for its
    /// second click. Returns true when the key was consumed.
    /// </summary>
    internal bool HandlePathInProgressKey(Key key)
    {
        if (_segmentAwaitsEnd && key is (Key.Escape or Key.Back))
        {
            CancelPathInProgress();
            return true;
        }

        if (_viewer.InteractionMode != InteractionMode.PathAnnotation ||
            _viewer.PathCaptureKind != PathCaptureKind.Vertices ||
            _vertexDips.Count == 0)
        {
            return false;
        }

        switch (key)
        {
            case Key.Enter:
                FinishVertexPath();
                return true;
            case Key.Escape:
                CancelPathInProgress();
                return true;
            case Key.Back:
                RemoveLastVertex();
                return true;
            default:
                return false;
        }
    }


    #endregion

    #endregion

}
