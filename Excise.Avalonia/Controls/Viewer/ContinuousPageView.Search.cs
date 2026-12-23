using System;
using System.Collections.Generic;
using Avalonia;
using Excise.Core.Document;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Search-match highlights and scrolling a match into view in the continuous view (#2523).
/// </summary>
/// <remarks>
/// The continuous view is the default, and it drew no search highlights at all: only the
/// single-page view had a highlight layer. Each realized page slot now carries its matches,
/// positioned through the same <see cref="PageRectToSlot"/> transform the selection highlight
/// and the form inputs use, and built lazily, so a search with thousands of matches only builds
/// rectangles for the pages on screen.
/// </remarks>
internal sealed partial class ContinuousPageView
{
    private Func<int, IReadOnlyList<PdfPageRect>>? _searchHighlights;
    private IReadOnlyList<PdfPageRect> _currentSearchHighlight = [];
    private int _searchHighlightsVersion;

    /// <summary>
    /// Replace the search highlights: <paramref name="pageHighlights"/> gives one page's match
    /// rectangles (1-based page number), <paramref name="current"/> is drawn stronger.
    /// </summary>
    internal void SetSearchHighlights(Func<int, IReadOnlyList<PdfPageRect>>? pageHighlights, IReadOnlyList<PdfPageRect> current)
    {
        _searchHighlights = pageHighlights;
        _currentSearchHighlight = current;
        _searchHighlightsVersion++;
        if (_continuousSlots == null)
            return;

        foreach (var slot in _continuousSlots)
        {
            if (slot.SearchRects.Count > 0)
                slot.SearchRects = Array.Empty<PdfSearchHighlight>();
            slot.SearchRectsVersion = -1;
        }
        foreach (var slot in RealizedSlots())
            SyncContinuousSlotSearchHighlights(slot);
    }

    /// <summary>Build (or keep) one realized slot's search highlights at the current zoom.</summary>
    private void SyncContinuousSlotSearchHighlights(PdfPageSlot slot)
    {
        if (slot.SearchRectsVersion == _searchHighlightsVersion && slot.SearchRectsZoom.Equals(ZoomLevel))
            return;

        if (slot.SearchRects.Count > 0)
            slot.SearchRects = Array.Empty<PdfSearchHighlight>();
        slot.SearchRectsVersion = _searchHighlightsVersion;
        slot.SearchRectsZoom = ZoomLevel;

        if (_searchHighlights is not { } provider || Document is not { } doc || ZoomLevel <= 0 ||
            slot.PageNumber < 1 || slot.PageNumber > doc.PageCount)
            return;

        IReadOnlyList<PdfPageRect> areas;
        PdfPage page;
        try
        {
            areas = provider(slot.PageNumber);
            if (areas.Count == 0)
                return;
            page = _state.ShownPage(doc, slot.PageNumber);
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            return;
        }

        // Built whole and published once (#2516): adding to a bound collection one match at a
        // time laid out one control per match.
        var rects = new PdfSearchHighlight[areas.Count];
        for (var i = 0; i < rects.Length; i++)
        {
            var area = areas[i];
            var r = PageRectToSlot(page, area);
            rects[i] = new PdfSearchHighlight(
                r.X, r.Y, r.Width, r.Height, isCurrent: _currentSearchHighlight.Contains(area));
        }
        slot.SearchRects = rects;
    }

    /// <summary>
    /// Scroll so <paramref name="area"/> is on screen, about a third of the way down, unless it
    /// already is. Find Next within one page used to leave the view where it was (#2523).
    /// </summary>
    /// <param name="coveredTop">The covered part of the view's top: not on screen, and scrolled clear of.</param>
    internal void RevealAreaContinuous(PdfPageRect area, double coveredTop = 0)
    {
        var scroller = ContinuousScrollViewer;
        if (Document is not { } doc || scroller == null || _continuousSlots == null ||
            area.PageNumber < 1 || area.PageNumber > _continuousSlots.Count || area.PageNumber > doc.PageCount)
        {
            ScrollToPageContinuous(area.PageNumber);
            return;
        }

        var slot = _continuousSlots[area.PageNumber - 1];
        Rect r;
        try { r = PageRectToSlot(_state.ShownPage(doc, area.PageNumber), area); }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex)) { ScrollToPageContinuous(area.PageNumber); return; }

        var viewport = scroller.Viewport;
        var offset = scroller.Offset;
        var settled = !_slotLayoutAwaitingMeasure && _pendingContinuousPage is null && viewport.Height > 0;

        // Horizontally only when zoomed in past the window: the page is otherwise centred.
        var left = SlotLeftInItems(slot) + r.X;
        if (settled && viewport.Width > 0 && (left < offset.X || left + r.Width > offset.X + viewport.Width))
            scroller.Offset = new Vector(Math.Max(0, left - (viewport.Width / 3)), offset.Y);

        var top = slot.TopDip + r.Y;
        if (settled && top >= offset.Y + coveredTop && top + r.Height <= offset.Y + viewport.Height)
            return;

        var targetTop = Math.Max(0, top - Math.Max(viewport.Height / 3, coveredTop));
        var fraction = slot.DisplayHeight > 0 ? (targetTop - slot.TopDip) / slot.DisplayHeight : 0;
        ScrollToPageContinuous(area.PageNumber, fraction);
    }
}

/// <summary>
/// One search-match highlight in a continuous-view page's local DIP space (#2523). Immutable;
/// bound by the DataTemplate to a Rectangle on the page's Canvas overlay.
/// </summary>
internal sealed class PdfSearchHighlight
{
    public PdfSearchHighlight(double x, double y, double width, double height, bool isCurrent)
    {
        X = x;
        Y = y;
        Width = width;
        Height = height;
        IsCurrent = isCurrent;
    }

    public double X { get; }
    public double Y { get; }
    public double Width { get; }
    public double Height { get; }

    /// <summary>The match Find Next is on, drawn stronger than the rest.</summary>
    public bool IsCurrent { get; }
}
