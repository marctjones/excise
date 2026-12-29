using System;
using System.Collections.Generic;
using global::Avalonia;
using Excise.Core.Document;

namespace Excise.Avalonia.Controls;

/// <summary>What a host draws over the pages, and the state of drawing them that the viewer publishes.</summary>
public partial class PdfViewerControl
{
    // The page view is the only writer of the viewer's loading state (SinglePageTurn).
    internal void SetLoading(bool value) => IsLoading = value;

    /// <summary>Show an error over the pages, or with null take it away.</summary>
    internal void SetError(string? message)
    {
        HasError = message != null;
        ErrorMessage = message;
    }

    // ── public overlay API ────────────────────────────────────────────────────

    /// <summary>
    /// Add a search highlight rectangle at the specified coordinates.
    /// </summary>
    public void AddSearchHighlight(PdfPageRect area, bool isCurrent = false) => ContinuousPart.AddSearchHighlight(area, isCurrent);

    /// <summary>
    /// The search highlights (#2523): <paramref name="pageHighlights"/> gives one page's match rectangles
    /// (1-based page number) and is asked only for the pages on screen; <paramref name="current"/> is drawn
    /// stronger.
    /// </summary>
    public void SetSearchHighlights(Func<int, IReadOnlyList<PdfPageRect>>? pageHighlights, PdfPageRect? current) =>
        SetSearchHighlights(pageHighlights, current is { } area ? [area] : []);

    /// <summary>As above, for a current match with a rectangle on each line it runs over (#2612).</summary>
    public void SetSearchHighlights(
        Func<int, IReadOnlyList<PdfPageRect>>? pageHighlights, IReadOnlyList<PdfPageRect> current) =>
        ContinuousPart.SetSearchHighlights(pageHighlights, current);

    /// <summary>
    /// Highlights given as a list, beside those of <see cref="SetSearchHighlights(Func{int, IReadOnlyList{PdfPageRect}}, PdfPageRect?)"/>,
    /// which does the same for every page; <paramref name="current"/> is drawn stronger.
    /// </summary>
    public void SetCurrentPageSearchHighlights(IReadOnlyList<PdfPageRect> areas, PdfPageRect? current) =>
        SetCurrentPageSearchHighlights(areas, current is { } area ? [area] : []);

    /// <summary>As above, for a current match with a rectangle on each line it runs over (#2612).</summary>
    public void SetCurrentPageSearchHighlights(IReadOnlyList<PdfPageRect> areas, IReadOnlyList<PdfPageRect> current) =>
        ContinuousPart.SetAddedSearchHighlights(areas, current);

    /// <summary>Scroll <paramref name="area"/> into view (#2523).</summary>
    /// <param name="coveredTop">How much of the viewer's top, in DIPs, something else is drawn over (#2553).</param>
    public void RevealPageArea(PdfPageRect area, double coveredTop = 0) =>
        ContinuousPart.RevealAreaContinuous(area, coveredTop);

    /// <summary>
    /// Go to a place that a link or a bookmark names (<see cref="PdfLink.DestinationTop"/>,
    /// <see cref="PdfOutlineItem.DestinationTop"/>): it comes to the top of the view, as far as the page scrolls.
    /// </summary>
    /// <param name="pageNumber">The 1-based page. Set <see cref="CurrentPage"/> to it first.</param>
    /// <param name="left">The place in the page's own units; null when the file does not say.</param>
    /// <param name="top">The place in the page's own units, counted up; null when the file does not say.</param>
    public void GoToPlace(int pageNumber, double? left, double? top) =>
        ContinuousPart.GoToPlace(pageNumber, left, top);

    /// <summary>
    /// Clear the highlights of <see cref="AddSearchHighlight"/> and
    /// <see cref="SetCurrentPageSearchHighlights(IReadOnlyList{PdfPageRect}, PdfPageRect?)"/>.
    /// </summary>
    public void ClearSearchHighlights() => ContinuousPart.SetAddedSearchHighlights([], []);

    /// <summary>
    /// The areas marked for redaction (#2568): <paramref name="pageMarks"/> gives one page's (1-based page
    /// number) and is asked only for the pages on screen; null for none.
    /// </summary>
    public void SetRedactionMarks(Func<int, IReadOnlyList<PdfPageRect>>? pageMarks) =>
        ContinuousPart.SetRedactionMarks(pageMarks);

    /// <summary>
    /// Notes at boxes or gaps of the pages: <paramref name="pageNotes"/> gives one page's (1-based page number) and
    /// is asked only for the pages on screen; null for none. They are only shown, never written into the document.
    /// </summary>
    public void SetMarkNotes(Func<int, IReadOnlyList<PageMarkNote>>? pageNotes) => ContinuousPart.MarkNotes.Set(pageNotes);

    /// <summary>The tag of a <see cref="PageMarkNoteKind.Tag"/> was clicked or tapped.</summary>
    public event EventHandler<PageMarkNote>? MarkNotePressed;

    internal void RaiseMarkNotePressed(PageMarkNote note) => MarkNotePressed?.Invoke(this, note);

    /// <summary>
    /// Add a pending redaction overlay at the specified coordinates, beside those of <see cref="SetRedactionMarks"/>.
    /// </summary>
    public void AddPendingRedaction(PdfPageRect area) => ContinuousPart.AddRedactionMark(area);

    /// <summary>
    /// Clear the overlays of <see cref="AddPendingRedaction"/>.
    /// </summary>
    public void ClearPendingRedactions() => ContinuousPart.ClearAddedRedactionMarks();

    /// <summary>
    /// Add an applied redaction overlay (black rectangle) at the specified coordinates.
    /// </summary>
    public void AddAppliedRedaction(PdfPageRect area) => PageBoxes.AddApplied(area);

    /// <summary>
    /// Clear all applied redaction overlays.
    /// </summary>
    public void ClearAppliedRedactions() => PageBoxes.ClearApplied();

    /// <summary>Clear any in-progress text selection (e.g. switching pages).</summary>
    public void ClearSelectionHighlight() => ContinuousPart.DropSelection();

    /// <summary>Draw what lies over the pages again: they are others now.</summary>
    internal void RedrawPageOverlays()
    {
        TypewriterBoxes.Redraw();
        PageBoxes.Redraw();
    }

    internal void DiscardEmptyPendingTypewriterText(Guid? except = null) =>
        TypewriterBoxes.DiscardEmpty(except);

    /// <summary>A rectangle a tool drew on a page, from <see cref="ContinuousPageView.ToolPointOn"/>'s points.</summary>
    internal PdfPageRect ToolRect(Rect rect, int pageNumber) =>
        PdfPageRect.ViewerDips(pageNumber, rect.X, rect.Y, rect.Width, rect.Height,
            EffectiveSinglePageRenderDpi(ShownPage(Document!, pageNumber)));

    /// <summary>The inverse of <see cref="ToolRect"/>, for a rectangle of the document's page in any space.</summary>
    internal Rect PageRectToOverlay(PdfPageRect rect)
    {
        var page = ShownPage(Document!, rect.PageNumber);
        return ToAvaloniaRect(PdfCoordinateMapper.ToViewerDips(page, ((IViewerState)this).FromDocumentPage(rect), EffectiveSinglePageRenderDpi(page)));
    }

    /// <summary>A tool was pressed on <paramref name="pageNumber"/>: that is the current page now, and the view stays.</summary>
    internal void NamePage(int pageNumber) => _documentReactions.FollowScroll(pageNumber);

    internal bool PageFollowsScroll => _documentReactions.PageFollowsScroll;
}
