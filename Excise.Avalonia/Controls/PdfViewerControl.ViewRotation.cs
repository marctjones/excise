using System;
using global::Avalonia;
using Excise.Core.Document;

namespace Excise.Avalonia.Controls;

/// <summary>
/// The reader's own rotation (#2324): every page is shown turned, and the document is not changed. The two
/// views draw and map through <see cref="IViewerState.ShownPage"/>, so a turned page behaves exactly as one
/// whose <c>/Rotate</c> says so.
/// </summary>
public partial class PdfViewerControl
{
    public static readonly StyledProperty<int> ViewRotationProperty =
        AvaloniaProperty.Register<PdfViewerControl, int>(nameof(ViewRotation), validate: degrees => degrees is 0 or 90 or 180 or 270);

    /// <summary>
    /// Degrees clockwise to show every page turned: 0, 90, 180 or 270. Redaction, form design and typing on
    /// the page show it as the file has it, because what they place is saved that way up.
    /// </summary>
    public int ViewRotation
    {
        get => GetValue(ViewRotationProperty);
        set => SetValue(ViewRotationProperty, value);
    }

    private int _shownRotation;

    PdfPage IViewerState.ShownPage(PdfDocument document, int pageNumber) => ShownPage(document, pageNumber);

    internal PdfPage ShownPage(PdfDocument document, int pageNumber) =>
        document.GetPage(pageNumber).TurnedForView(_shownRotation);

    PdfPageRect IViewerState.FromDocumentPage(PdfPageRect rect) =>
        ToContentWhenTurned(rect, static (document, pageNumber, _) => document.GetPage(pageNumber));

    PdfPageRect IViewerState.ToDocumentPage(PdfPageRect rect) =>
        ToContentWhenTurned(rect, static (document, pageNumber, viewer) => viewer.ShownPage(document, pageNumber));

    /// <summary>Content points mean the same on both pages; the spaces as seen do not, once the view is turned.</summary>
    private PdfPageRect ToContentWhenTurned(PdfPageRect rect, Func<PdfDocument, int, PdfViewerControl, PdfPage> measuredOn) =>
        _shownRotation == 0 || rect.Space == PdfCoordinateSpace.ContentPoints
            || Document is not { } document || rect.PageNumber < 1 || rect.PageNumber > document.PageCount
            ? rect
            : PdfCoordinateMapper.ToContentPoints(measuredOn(document, rect.PageNumber, this), rect);

    private void UpdateShownRotation()
    {
        var rotation = IsEditingMode(InteractionMode) ? 0 : ViewRotation;
        if (rotation == _shownRotation)
            return;
        if (ViewMode == PdfViewMode.Continuous)
            ContinuousPart.PreserveContinuousReadingPositionOnNextRebuild();
        _shownRotation = rotation;
        if (Document == null)
            return;

        HideLockBadge();
        SinglePagePart.InvalidateSinglePageLookAhead();
        ShowPagesAgain();
        SinglePagePart.RedrawFormFieldsLayer();
        RedrawHiddenTextOverlays();
    }
}
