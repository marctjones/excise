using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Excise.Core.Document;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Pointer routing on the viewer (#2814): who gets a press, a move or a release, and in what order.
/// It keeps no state of a gesture; each kind of press has one owner, which keeps its own.
/// </summary>
internal sealed class ViewerPointerInteraction
{
    private readonly PdfViewerControl _viewer;

    internal ViewerPointerMapping Mapping { get; }
    internal ViewerLinkPointer Links { get; }
    internal ViewerAnnotationPointer Annotations { get; }
    internal ViewerHoverCursor Hover { get; }
    internal ViewerSelectionPointer Selection { get; }
    internal ViewerNoteDrag Notes { get; }
    internal ViewerToolDrag Tool { get; }

    internal ViewerPointerInteraction(PdfViewerControl viewer)
    {
        _viewer = viewer;
        Mapping = new ViewerPointerMapping(viewer);
        Links = new ViewerLinkPointer(viewer, Mapping);
        Annotations = new ViewerAnnotationPointer(viewer, Mapping);
        Hover = new ViewerHoverCursor(viewer);
        Selection = new ViewerSelectionPointer(viewer, Mapping);
        Notes = new ViewerNoteDrag(viewer, Mapping, Annotations);
        Tool = new ViewerToolDrag(viewer, Selection);
    }

    internal void OnInteractionLayerPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (Mapping.IsOwnOverlayEvent(e) && !Notes.TookPressFromField)
            return;

        // A finger scrolls; a tap and a long press come as gestures of their own (#2680).
        if (_viewer.IsFingerReading(e) || _viewer.OnlyScrolls)
            return;

        // Middle-button is reserved for pan (#827, handled in the dedicated pan
        // handlers). Never let it start a redaction/selection drag.
        if (e.GetCurrentPoint(_viewer).Properties.IsMiddleButtonPressed)
            return;

        if (TryHandleRightPress(e) || TryPressMarkNote(e) || TryHandleLinkPress(e) || Notes.TryPress(e))
            return;

        if (Selection.TryBeginDrag(e))
            return;

        if (_viewer.BeginAnnotationDrag(e))
        {
            e.Handled = true;
            return;
        }

        if (_viewer.InteractionMode == InteractionMode.None)
        {
            PressWithNoTool(e);
            return;
        }

        if (_viewer.InteractionMode == InteractionMode.StickyNote)
        {
            // A click, not a drag: one point is the whole gesture, so there is
            // no drag-state to arm (contrast Redaction/FormAuthoring, which the tool's drag has).
            if (Mapping.TryMapPointerToContent(e, out var placePageNumber, out var placePdfX, out var placePdfY))
            {
                _viewer.RaiseStickyNotePlacementRequested(new StickyNotePlacementRequestedEventArgs(placePageNumber, placePdfX, placePdfY));
            }
            e.Handled = true;
            return;
        }

        Tool.Press(e);
    }

    private bool TryHandleRightPress(PointerPressedEventArgs e)
    {
        // Right-press opens the context menu (#1659); it must not begin a new
        // selection, which would clear the very selection the menu acts on.
        if (!e.GetCurrentPoint(_viewer).Properties.IsRightButtonPressed)
            return false;
        // #1817: remember which page the menu was opened on.
        var onPage = Mapping.TryMapPointerToContent(e, out var menuPage, out var menuX, out var menuY);
        _viewer.ContextMenuPageNumber = onPage ? menuPage : 0;
        _viewer.ContextMenuPagePoint = onPage ? new Point(menuX, menuY) : null;
        _viewer.ContextMenuAnnotation = Annotations.HitTestAnnotationForContextMenu(e);   // #1815
        _viewer.SelectForContextMenu(e);
        return true;
    }

    private bool TryHandleLinkPress(PointerPressedEventArgs e)
    {
        // First chance: internal-link click in any mode (including None).
        var linkHit = Links.HitTestLinkForEvent(e);
        if (linkHit == null)
            return false;
        Links.ActivateLink(linkHit);   // the same path a screen reader's Invoke takes (#2406)
        e.Handled = true;
        return true;
    }

    /// <summary>The host's note under the pointer; none while a tool is in use, which draws over them.</summary>
    internal PageMarkNote? MarkNoteAt(PointerEventArgs e) =>
        _viewer.InteractionMode is InteractionMode.None or InteractionMode.TextSelection
        && _viewer.ContinuousPart.TryMapPointToPage(e, out var page, out var point)
            ? _viewer.ContinuousPart.MarkNotes.At(page, new Point(point.X, point.Y))
            : null;

    private bool TryPressMarkNote(PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(_viewer).Properties.IsLeftButtonPressed || MarkNoteAt(e) is not { Kind: PageMarkNoteKind.Tag } note)
            return false;
        _viewer.RaiseMarkNotePressed(note);
        e.Handled = true;
        return true;
    }

    private void PressWithNoTool(PointerPressedEventArgs e)
    {
        // #2320: with no tool active, a left press on text selects it, as in
        // every other reader; anywhere else the press pans (OnPanPointerPressed).
        if (!e.GetCurrentPoint(_viewer).Properties.IsLeftButtonPressed)
            return;
        if (Selection.IsPointerOverText(e))
            Tool.PressOnText(e);
        else
            Selection.PressOffText(e);
    }

    /// <summary>
    /// Clear hover feedback when the pointer leaves the viewer. See the
    /// registration site for why this must be registered Direct.
    /// </summary>
    internal void OnViewerPointerExited(object? sender, PointerEventArgs e)
    {
        Links.UpdateLinkHoverState(null);
        Annotations.UpdateAnnotationHoverState(null);
        Hover.UpdateHoverCursor(null, null);
        ShowToolTip(null);
        if (!_viewer.LockBadge.IsPointerOver)
            _viewer.HideLockBadge();
    }

    internal void OnInteractionLayerPointerMoved(object? sender, PointerEventArgs e)
    {
        if (Mapping.IsOwnOverlayEvent(e))
            return;

        // The pan gesture owns the cursor while it runs.
        if (_viewer.IsPanning)
            return;

        // A finger has no hover and no cursor (#2680).
        if (_viewer.IsFingerReading(e))
            return;

        // Scrollbars are chrome, not page: a normal arrow, no hover feedback.
        // Without this they inherit the I-beam set for text selection.
        if (!Tool.IsRunning && PdfViewerControl.IsFromScrollBar(e))
        {
            Links.UpdateLinkHoverState(null);
            Annotations.UpdateAnnotationHoverState(null);
            _viewer.Cursor = Cursor.Default;
            return;
        }

        // #1794: nothing to draw while a note is pressed. Just claim the event so hover
        // feedback and every mode-specific drag below stay quiet while the
        // gesture is in flight, same as the tool's own drag does for them.
        if (Notes.IsPressed)
        {
            e.Handled = true;
            return;
        }

        if (_viewer.ContinueAnnotationDrag(e))
        {
            e.Handled = true;
            return;
        }

        if (Selection.TryContinueDrag(e))
            return;

        if (!Tool.IsRunning)
            UpdateIdleHover(e);

        Tool.Move(e);
    }

    private void UpdateIdleHover(PointerEventArgs e)
    {
        try
        {
            var hoveredLink = Links.HitTestLinkForEvent(e);
            var hoveredAnnotation = hoveredLink != null ? null : Annotations.HitTestAnnotationForEvent(e);
            Links.UpdateLinkHoverState(hoveredLink);
            Annotations.UpdateAnnotationHoverState(hoveredAnnotation,
                hoveredAnnotation != null && Mapping.TryMapPointerToContent(e, out var hoveredPage, out _, out _) ? hoveredPage : 0);
            Hover.UpdateHoverCursor(hoveredLink, hoveredAnnotation,
                overText: _viewer.InteractionMode == InteractionMode.None && Selection.IsPointerOverText(e, cachedLettersOnly: true),
                overSelection: Selection.CanStartSelectionDrag && Selection.IsPointerOverSelection(e));
            if (hoveredLink == null && hoveredAnnotation?.Subtype != PdfAnnotationSubtype.Text && _viewer.IsOverMovableAnnotation(e))
                _viewer.Cursor = _viewer.MoveCursor;
            var note = MarkNoteAt(e);
            if (note is { Kind: PageMarkNoteKind.Tag })
                _viewer.Cursor = Hover.HandCursor;
            ShowToolTip(note?.ToolTip);
            _viewer.UpdateLockBadge(e);
        }
#pragma warning disable CA1031 // UI boundary: a pointer handler must not throw into the input system; hover state resets
        catch
        {
            Links.UpdateLinkHoverState(null);
            Annotations.UpdateAnnotationHoverState(null);
            Hover.UpdateHoverCursor(null, null);
        }
#pragma warning restore CA1031
    }

    private string? _toolTip;

    /// <summary>The viewer has one tool tip, for the note under the pointer. A host's own is left alone.</summary>
    private void ShowToolTip(string? text)
    {
        if (text == _toolTip)
            return;
        _toolTip = text;
        ToolTip.SetTip(_viewer, text);
    }

    internal void OnInteractionLayerPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        // #1794: resolve the click-vs-drag candidate staged on press. This is
        // its own gesture, independent of the tool's drag
        // below (a sticky-note press is ambient — see TryPress's
        // comment) so it is decided and cleared BEFORE that flow's own guard,
        // and before the overlay check: a note over a form field (#2524) is
        // released over the field's input.
        if (Notes.TryRelease(e))
            return;

        if (_viewer.EndAnnotationDrag(e))
        {
            e.Handled = true;
            return;
        }

        if (Mapping.IsOwnOverlayEvent(e))
            return;

        if (Selection.TryEndDrag(e))
            return;

        Selection.ReleaseOffText(e);
        Tool.Release(e);
    }
}
