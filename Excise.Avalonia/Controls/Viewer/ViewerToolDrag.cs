using Avalonia;
using Avalonia.Input;
using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Avalonia.Controls;

/// <summary>
/// The drag of the tool in hand, or of text with no tool: the one owner of whether it runs, where it
/// began and whether it selects text. Drags of what is on the page already have owners of their own:
/// a note (<see cref="ViewerNoteDrag"/>), an annotation (<see cref="ViewerAnnotationSelection"/>),
/// selected text (<see cref="ViewerSelectionPointer"/>) and the page itself (<see cref="ViewerWheelPan"/>).
/// </summary>
internal sealed class ViewerToolDrag
{
    private readonly PdfViewerControl _viewer;
    private readonly ViewerSelectionPointer _selection;
    private readonly ViewerModeDrawing _drawing;
    private readonly ViewerPathDrawing _paths;

    private bool _running;

    /// <summary>The page the drag began on. It stays on that page wherever the pointer goes.</summary>
    private int _page;

    /// <summary>Where the drag began, in the page's DIPs before the zoom.</summary>
    private Point _start;

    /// <summary>Where the press that began selecting text was, in the viewer's coordinates.</summary>
    private Point _textPress;

    /// <summary>A no-tool press landed on text and is selecting it (#2320).</summary>
    private bool _selectsWithNoTool;

    internal ViewerToolDrag(PdfViewerControl viewer, ViewerSelectionPointer selection)
    {
        _viewer = viewer;
        _selection = selection;
        _drawing = new ViewerModeDrawing(viewer);
        _paths = new ViewerPathDrawing(viewer, _drawing);
    }

    /// <summary>True from a press the tool took to its release, or until <see cref="Cancel"/>.</summary>
    internal bool IsRunning => _running;

    /// <summary>
    /// True while a drag selects text: in the text-selection tool, or with no tool active when the
    /// press landed on text (#2320).
    /// </summary>
    private bool SelectsText =>
        _viewer.InteractionMode == InteractionMode.TextSelection || _selectsWithNoTool;

    /// <summary>With no tool active, a press on text: it selects, as in every other reader (#2320).</summary>
    internal void PressOnText(PointerPressedEventArgs e)
    {
        _selectsWithNoTool = true;
        Press(e);
    }

    internal void Press(PointerPressedEventArgs e)
    {
        if (SelectsText)
        {
            PressText(e);
            return;
        }

        var page = Surface.ToolPageAt(e);
        if (page == 0)
            return;
        // A path being clicked out on another page ends there.
        if (_paths.PageAwaitingClick is var waiting and not 0 && waiting != page)
            OnPageTurned();
        // The tools of the app work on the current page.
        _viewer.NamePage(page);
        _page = page;
        var point = Surface.ToolPointOn(e, page);
        _start = point;
        _running = true;

        if (_viewer.InteractionMode == InteractionMode.PathAnnotation)
        {
            if (_viewer.PathCaptureKind == PathCaptureKind.Vertices)
            {
                // A vertex gesture spans clicks, so it is NOT a drag.
                _running = false;
                _paths.PressVertex(point, page, e.ClickCount);
            }
            else
            {
                _paths.Press(point, page);
            }
        }

        e.Handled = true;
    }

    private void PressText(PointerPressedEventArgs e)
    {
        _running = true;
        _textPress = e.GetPosition(_viewer);
        if (_viewer.ViewMode == PdfViewMode.Continuous)
            _viewer.ContinuousPart.BeginContinuousTextSelection(e);
        else
            _viewer.SinglePagePart.BeginLetterSelection(_viewer.GetPressPoint(e));
        e.Handled = true;
    }

    private IPageHitSurface Surface => _viewer.Pointer.Mapping.ActiveHitSurface;

    internal void Move(PointerEventArgs e)
    {
        if (_paths.MoveBetweenClicks(e, _running))
            return;

        if (!_running || (_viewer.InteractionMode == InteractionMode.None && !_selectsWithNoTool))
            return;

        if (SelectsText)
        {
            if (_viewer.ViewMode == PdfViewMode.Continuous)
                _viewer.ContinuousPart.UpdateContinuousTextSelection(e);
            else if (!_viewer.SinglePagePart.ExtendLetterSelection(_viewer.GetPressPoint(e)))
                return;
            e.Handled = true;
            return;
        }

        var currentPoint = Surface.ToolPointOn(e, _page);
        switch (_viewer.InteractionMode)
        {
            case InteractionMode.Redaction or InteractionMode.FormAuthoring or InteractionMode.ShapeAnnotation:
                _drawing.DrawTemporaryRedactionRectangle(_page, _start, currentPoint);
                break;
            case InteractionMode.Crop:
                _drawing.DrawTemporaryCropRectangle(_page, _start, currentPoint);
                break;
            case InteractionMode.Typewriter:
                _drawing.DrawTemporaryTypewriterRectangle(_page, _start, currentPoint);
                break;
            case InteractionMode.PathAnnotation:
                _paths.Drag(currentPoint);
                break;
        }

        e.Handled = true;
    }

    internal void Release(PointerReleasedEventArgs e)
    {
        if (!_running)
            return;

        _running = false;
        var selectingText = SelectsText;
        _selectsWithNoTool = false;
        Finish(e, selectingText);
        e.Handled = true;
    }

    /// <summary>
    /// The document, the tool or the kind of path changed under the drag: stop it, and drop a path being
    /// clicked out. Its release then does nothing.
    /// </summary>
    internal void Cancel()
    {
        _running = false;
        _selectsWithNoTool = false; // or the next tool's first drag would select text as well
        _paths.CancelPathInProgress();
    }

    /// <summary>
    /// The page is being turned: a path being clicked out ends on the page it was drawn on, and a line
    /// that has only its first click is dropped.
    /// </summary>
    internal void OnPageTurned()
    {
        _paths.FinishPathInProgress();
        if (_paths.SegmentAwaitsEnd) Cancel();
    }

    /// <summary>See <see cref="ViewerPathDrawing.FinishPathInProgress"/>.</summary>
    internal void FinishPathInProgress(int minimumPoints) => _paths.FinishPathInProgress(minimumPoints);

    /// <summary>
    /// Keyboard terminators for a path being clicked out. Returns true when the key was consumed.
    /// </summary>
    internal bool HandlePathInProgressKey(Key key)
    {
        if (!_paths.HandlePathInProgressKey(key))
            return false;
        // Escape on a line's second click, before its release, ends that drag too.
        _running = false;
        return true;
    }

    private void Finish(PointerReleasedEventArgs e, bool selectingText)
    {
        if (_viewer.InteractionMode == InteractionMode.Redaction)
        {
            var rect = ViewerPointerMapping.CreateRect(_start, Surface.ToolPointOn(e, _page));
            if (_viewer.Document != null)
                _viewer.RaiseRedactionDrawn(new RedactionDrawnEventArgs(_viewer.ToolRect(rect, _page)));
            _drawing.ClearTemporaryDrawings();
        }
        else if (_viewer.InteractionMode is InteractionMode.FormAuthoring or InteractionMode.ShapeAnnotation or InteractionMode.Crop)
        {
            FinishRectDrag(e);
        }
        else if (_viewer.InteractionMode == InteractionMode.PathAnnotation)
        {
            _paths.Release(Surface.ToolPointOn(e, _page));
        }
        else if (_viewer.InteractionMode == InteractionMode.Typewriter)
        {
            var endPoint = Surface.ToolPointOn(e, _page);
            _drawing.ClearTemporaryDrawings();
            _viewer.SinglePagePart.CreateTypewriterTextFromPointer(_start, endPoint);
        }
        else if (selectingText && ViewerSelectionPointer.IsWithinClick(e.GetPosition(_viewer) - _textPress))
        {
            _selection.ClearTextSelectionAfterClick();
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
            _drawing.ClearTemporaryDrawings();
        }
    }

    private void FinishRectDrag(PointerReleasedEventArgs e)
    {
        var dipRect = ViewerPointerMapping.CreateRect(_start, Surface.ToolPointOn(e, _page));
        _drawing.ClearTemporaryDrawings();
        if (_viewer.Document == null || dipRect.Width <= 4 || dipRect.Height <= 4)
            return;
        var page = _viewer.ShownPage(_viewer.Document, _page);
        var pdfRect = PdfCoordinateMapper
            .ToContentPoints(page, _viewer.ToolRect(dipRect, _page))
            .ToPdfRectangle()
            .Normalize();
        if (_viewer.InteractionMode == InteractionMode.FormAuthoring)
            _viewer.RaiseFormFieldRectDrawn(new FormFieldRectDrawnEventArgs(pdfRect, _page));
        else if (_viewer.InteractionMode == InteractionMode.ShapeAnnotation)
            _viewer.RaiseShapeAnnotationRectDrawn(new ShapeAnnotationRectDrawnEventArgs(pdfRect, _page));
        else
            _viewer.RaiseCropRectDrawn(new CropRectDrawnEventArgs(pdfRect, _page));
    }
}
