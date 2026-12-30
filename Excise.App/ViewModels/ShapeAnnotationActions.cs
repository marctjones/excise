using Excise.App.Services;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Objects.Encryption;
using Excise.Objects.Primitives;

namespace Excise.App.ViewModels;

/// <summary>
/// Square and Circle from a dragged rectangle, and the staged rectangle those
/// commands (and the other drag families) consume.
/// </summary>
internal sealed class ShapeAnnotationActions
{
    private readonly AnnotationCommandSupport _support;

    public ShapeAnnotationActions(AnnotationCommandSupport support) => _support = support;

    /// <summary>
    /// The rect <see cref="AnnotationActions.OnShapeAnnotationRectDrawnAsync"/> just staged for
    /// whichever Add*FromDrag method it is about to call — set immediately
    /// before that call and cleared immediately after, so it is never stale
    /// state a later, unrelated call could accidentally pick up.
    /// </summary>
    private (int PageNumber, PdfRectangle Rect)? _currentShapeAnnotationArea;

    /// <summary>
    /// Square and Circle from the drag rectangle (#912's second row).
    ///
    /// Core has been able to author both since the annotation-authoring work
    /// landed, and `AnnotationWorkflowService` already exposed them — only the
    /// command wiring was missing, exactly as with the text-markup row.
    ///
    /// The gesture is the REDACTION BOX drag, reused. That is deliberate: it is
    /// the one rectangle gesture the app already implements, so no new input
    /// handling is involved. A user draws a box and chooses what it becomes.
    ///
    /// The viewer mirror is mandatory here for the same reason as the text
    /// markup — see AddTextMarkupFromSelectionAsync. Without it the shape lands
    /// in the saved file and never appears on screen.
    /// </summary>
    private async Task AddShapeFromDragAsync(
        string name,
        Func<int, PdfRectangle, AnnotationRectRequest> request)
    {
        if (!_support.Documents.IsDocumentLoaded)
            return;

        // #642: /P bit 6 gates adding or modifying annotations.
        if (!_support.Host.EnsureDocumentPermission(DocumentAction.Annotate, UiText.Format(Strings.AddingAAnnotation, name)))
        {
            return;
        }

        if (!TryGetCurrentShapeContentRect(out var pageNumber, out var contentRect))
        {
            _support.Toasts.ShowInfo(UiText.Format(Strings.DragABoxOnThePageBeforeAdding, name));
            return;
        }

        await _support.CommitRectAnnotationAsync(
            request(pageNumber, contentRect),
            name);
    }

    public Task AddSquareAnnotationFromDragAsync() =>
        AddShapeFromDragAsync(Strings.Square, (page, rect) => new SquareRequest(page, rect, "Square"));

    public Task AddCircleAnnotationFromDragAsync() =>
        AddShapeFromDragAsync(Strings.Circle, (page, rect) => new CircleRequest(page, rect, "Circle"));

    /// <summary>
    /// Shape annotations (#912) come from a DRAG. Until #1792's follow-up this
    /// read <c>CurrentRedactionPageArea</c> — the SAME rect the
    /// redaction tool's own drag gesture stages, reachable only via a
    /// genuinely-enabled Redaction Mode, which also marks that area as a
    /// pending redaction and clears the rect as a side effect. There was no
    /// gesture that left a shape annotation both reachable and safe.
    /// <see cref="InteractionMode.ShapeAnnotation"/> now gives these five
    /// types their own drag, already converted to PDF content coordinates by
    /// the viewer (mirroring FormFieldRectDrawn) — no second conversion here.
    /// </summary>
    public bool TryGetCurrentShapeContentRect(out int pageNumber, out PdfRectangle contentRect)
    {
        pageNumber = 0;
        contentRect = default;

        if (_currentShapeAnnotationArea is not { } area)
            return false;

        pageNumber = area.PageNumber;
        contentRect = area.Rect;
        return true;
    }

    public void StageShapeAnnotationArea(int pageNumber, PdfRectangle rect)
        => _currentShapeAnnotationArea = (pageNumber, rect);

    public void ClearShapeAnnotationArea() => _currentShapeAnnotationArea = null;

    /// <summary>
    /// Test seam: stages the rect an Add*FromDrag method consumes, the same
    /// conversion <see cref="AnnotationActions.OnShapeAnnotationRectDrawnAsync"/> gets from a
    /// real drag — without ALSO dispatching to whichever Add* command
    /// <see cref="ShapeAnnotationKind"/> the caller passes, so a test that
    /// wants to call a specific Add*Command directly still can. Takes a
    /// viewer-DIPs <see cref="PdfPageRect"/> (the shape a real drag gesture
    /// naturally produces) rather than an already-converted PdfRectangle, so
    /// a test fixture reads like "the user dragged this region."
    /// </summary>
    public void StageShapeAnnotationRectForTests(PdfPageRect viewerArea)
    {
        if (_support.TryGetContentRect(viewerArea, out var pageNumber, out var contentRect))
            _currentShapeAnnotationArea = (pageNumber, contentRect);
    }
}
