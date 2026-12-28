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
        var point = _viewer.GetPressPoint(e);
        _start = point;
        _running = true;

        if (_viewer.InteractionMode == InteractionMode.PathAnnotation)
        {
            if (_viewer.PathCaptureKind == PathCaptureKind.Vertices)
            {
                // A vertex gesture spans clicks, so it is NOT a drag.
                _running = false;
                _paths.PressVertex(point, e.ClickCount);
            }
            else
            {
                _paths.Press(point);
            }
        }
        else if (SelectsText)
        {
            _textPress = e.GetPosition(_viewer);
            if (_viewer.ViewMode == PdfViewMode.Continuous)
                _viewer.ContinuousPart.BeginContinuousTextSelection(e);
            else
                _viewer.SinglePagePart.BeginLetterSelection(point);
        }

        e.Handled = true;
    }

    internal void Move(PointerEventArgs e)
    {
        if (_paths.MoveBetweenClicks(e, _running))
            return;

        if (!_running || (_viewer.InteractionMode == InteractionMode.None && !_selectsWithNoTool))
            return;

        var currentPoint = _viewer.GetPressPoint(e);

        if (_viewer.InteractionMode == InteractionMode.Redaction ||
            _viewer.InteractionMode == InteractionMode.FormAuthoring ||
            _viewer.InteractionMode == InteractionMode.ShapeAnnotation)
        {
            _drawing.DrawTemporaryRedactionRectangle(_start, currentPoint);
        }
        else if (_viewer.InteractionMode == InteractionMode.Crop)
        {
            _drawing.DrawTemporaryCropRectangle(_start, currentPoint);
        }
        else if (_viewer.InteractionMode == InteractionMode.Typewriter)
        {
            _drawing.DrawTemporaryTypewriterRectangle(_start, currentPoint);
        }
        else if (_viewer.InteractionMode == InteractionMode.PathAnnotation)
        {
            _paths.Drag(currentPoint);
        }
        else if (SelectsText && _viewer.ViewMode == PdfViewMode.Continuous)
        {
            _viewer.ContinuousPart.UpdateContinuousTextSelection(e);
        }
        else if (SelectsText)
        {
            if (!_viewer.SinglePagePart.ExtendLetterSelection(currentPoint)) return;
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
            var endPoint = _viewer.GetPressPoint(e);
            var rect = ViewerPointerMapping.CreateRect(_start, endPoint);
            // GetPressPoint returns coordinates in the rendered page's
            // pre-zoom DIP/pixel space. Do not divide by ZoomLevel here.
            _viewer.RaiseRedactionDrawn(new RedactionDrawnEventArgs(_viewer.ViewerDipsRect(rect, _viewer.CurrentPage)));
            _drawing.ClearTemporaryDrawings();
        }
        else if (_viewer.InteractionMode is InteractionMode.FormAuthoring or InteractionMode.ShapeAnnotation or InteractionMode.Crop)
        {
            FinishRectDrag(e);
        }
        else if (_viewer.InteractionMode == InteractionMode.PathAnnotation)
        {
            _paths.Release(_viewer.GetPressPoint(e));
        }
        else if (_viewer.InteractionMode == InteractionMode.Typewriter)
        {
            var endPoint = _viewer.GetPressPoint(e);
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
        var dipRect = ViewerPointerMapping.CreateRect(_start, _viewer.GetPressPoint(e));
        _drawing.ClearTemporaryDrawings();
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
}
