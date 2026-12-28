using System;
using Excise.Core.Document;

namespace Excise.Avalonia.Controls;

/// <summary>
/// The reader's own rotation (#2324): every page is shown turned, and the document is not changed. The two
/// views draw and map through <see cref="IViewerState.ShownPage"/>, so a turned page behaves exactly as one
/// whose <c>/Rotate</c> says so.
/// </summary>
internal sealed class ViewerViewRotation
{
    private readonly PdfViewerControl _viewer;

    internal ViewerViewRotation(PdfViewerControl viewer) => _viewer = viewer;

    internal int ShownRotation { get; private set; }

    internal PdfPage ShownPage(PdfDocument document, int pageNumber) =>
        document.GetPage(pageNumber).TurnedForView(ShownRotation);

    internal PdfPageRect FromDocumentPage(PdfPageRect rect) =>
        ToContentWhenTurned(rect, static (document, pageNumber, _) => document.GetPage(pageNumber));

    internal PdfPageRect ToDocumentPage(PdfPageRect rect) =>
        ToContentWhenTurned(rect, static (document, pageNumber, viewer) => viewer.ShownPage(document, pageNumber));

    /// <summary>Content points mean the same on both pages; the spaces as seen do not, once the view is turned.</summary>
    private PdfPageRect ToContentWhenTurned(PdfPageRect rect, Func<PdfDocument, int, PdfViewerControl, PdfPage> measuredOn) =>
        ShownRotation == 0 || rect.Space == PdfCoordinateSpace.ContentPoints
            || _viewer.Document is not { } document || rect.PageNumber < 1 || rect.PageNumber > document.PageCount
            ? rect
            : PdfCoordinateMapper.ToContentPoints(measuredOn(document, rect.PageNumber, _viewer), rect);

    internal void UpdateShownRotation()
    {
        var rotation = PdfViewerControl.IsEditingMode(_viewer.InteractionMode) ? 0 : _viewer.ViewRotation;
        if (rotation == ShownRotation)
            return;
        if (_viewer.ViewMode == PdfViewMode.Continuous)
            _viewer.ContinuousPart.PreserveContinuousReadingPositionOnNextRebuild();
        ShownRotation = rotation;
        if (_viewer.Document == null)
            return;

        _viewer.HideLockBadge();
        _viewer.SinglePagePart.InvalidateSinglePageLookAhead();
        _viewer.ShowPagesAgain();
        _viewer.SinglePagePart.RedrawFormFieldsLayer();
        _viewer.RedrawHiddenTextOverlays();
    }
}
