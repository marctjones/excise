using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Excise.Core.Document;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Search-match highlights and scrolling a match into view in the continuous view (#2523, #2814).
/// </summary>
internal sealed class ContinuousSearchHighlights
{
    private readonly ContinuousPageView _view;

    internal ContinuousSearchHighlights(ContinuousPageView view) => _view = view;

    private Func<int, IReadOnlyList<PdfPageRect>>? _searchHighlights;
    private IReadOnlyList<PdfPageRect> _currentSearchHighlight = [];
    private int _searchHighlightsVersion;

    // What the host added by itself, beside the matches it is asked for.
    private readonly List<PdfPageRect> _added = [];
    private readonly List<PdfPageRect> _addedCurrent = [];

    /// <summary>Replace the highlights the host gives by themselves.</summary>
    internal void SetAdded(IEnumerable<PdfPageRect> areas, IEnumerable<PdfPageRect> current)
    {
        _added.Clear();
        _addedCurrent.Clear();
        _added.AddRange(areas);
        _addedCurrent.AddRange(current);
        Changed();
    }

    internal void Add(PdfPageRect area, bool isCurrent)
    {
        _added.Add(area);
        if (isCurrent)
            _addedCurrent.Add(area);
        Changed();
    }

    /// <summary>
    /// Replace the search highlights: <paramref name="pageHighlights"/> gives one page's match
    /// rectangles (1-based page number), <paramref name="current"/> is drawn stronger.
    /// </summary>
    internal void SetSearchHighlights(Func<int, IReadOnlyList<PdfPageRect>>? pageHighlights, IReadOnlyList<PdfPageRect> current)
    {
        _searchHighlights = pageHighlights;
        _currentSearchHighlight = current;
        Changed();
    }

    private void Changed()
    {
        _searchHighlightsVersion++;
        if (_view.Slots == null)
            return;

        foreach (var slot in _view.Slots)
        {
            if (slot.SearchRects.Count > 0)
                slot.SearchRects = Array.Empty<PdfSearchHighlight>();
            slot.SearchRectsVersion = -1;
        }
        foreach (var slot in _view.RealizedSlots())
            SyncContinuousSlotSearchHighlights(slot);
    }

    /// <summary>Build (or keep) one realized slot's search highlights at the current zoom.</summary>
    internal void SyncContinuousSlotSearchHighlights(PdfPageSlot slot)
    {
        if (slot.SearchRectsVersion == _searchHighlightsVersion && slot.SearchRectsZoom.Equals(_view.ZoomLevel))
            return;

        if (slot.SearchRects.Count > 0)
            slot.SearchRects = Array.Empty<PdfSearchHighlight>();
        slot.SearchRectsVersion = _searchHighlightsVersion;
        slot.SearchRectsZoom = _view.ZoomLevel;

        if ((_searchHighlights == null && _added.Count == 0) || _view.Document is not { } doc || _view.ZoomLevel <= 0 ||
            slot.PageNumber < 1 || slot.PageNumber > doc.PageCount)
            return;

        IReadOnlyList<PdfPageRect> areas;
        PdfPage page;
        try
        {
            areas = [.. (_searchHighlights?.Invoke(slot.PageNumber) ?? []).Union(_added.Where(a => a.PageNumber == slot.PageNumber))];
            if (areas.Count == 0)
                return;
            page = _view.State.ShownPage(doc, slot.PageNumber);
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            return;
        }

        // Built whole and published once (#2516): adding to a bound collection one match at a
        // time laid out one control per match.
        var rects = new PdfSearchHighlight[areas.Count];
        for (var i = 0; i < rects.Length; i++)
        {
            var area = areas[i];
            var r = _view.PageRectToSlot(page, area);
            rects[i] = new PdfSearchHighlight(
                r.X, r.Y, r.Width, r.Height, isCurrent: _currentSearchHighlight.Contains(area) || _addedCurrent.Contains(area));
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
        var scroller = _view.ContinuousScrollViewer;
        if (_view.Document is not { } doc || scroller == null || _view.Slots == null ||
            area.PageNumber < 1 || area.PageNumber > _view.Slots.Count || area.PageNumber > doc.PageCount)
        {
            _view.ScrollToPageContinuous(area.PageNumber);
            return;
        }

        var slot = _view.Slots[area.PageNumber - 1];
        Rect r;
        try { r = _view.PageRectToSlot(_view.State.ShownPage(doc, area.PageNumber), area); }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex)) { _view.ScrollToPageContinuous(area.PageNumber); return; }

        var viewport = scroller.Viewport;
        var offset = scroller.Offset;
        var settled = !_view.SlotLayoutAwaitingMeasure && _view.PendingContinuousPage is null && viewport.Height > 0;

        // Horizontally only when zoomed in past the window: the page is otherwise centred.
        var left = _view.SlotLeftInItems(slot) + r.X;
        if (settled && viewport.Width > 0 && (left < offset.X || left + r.Width > offset.X + viewport.Width))
            _view.Position.ScrollSideways(Math.Max(0, left - (viewport.Width / 3)));

        var top = slot.TopDip + r.Y;
        if (settled && (_view.ShownAlone == null || _view.IsSlotRealized(slot)) && top >= offset.Y + coveredTop && top + r.Height <= offset.Y + viewport.Height)
            return;

        var targetTop = Math.Max(0, top - Math.Max(viewport.Height / 3, coveredTop));
        var fraction = slot.DisplayHeight > 0 ? (targetTop - slot.TopDip) / slot.DisplayHeight : 0;
        _view.ScrollToPageContinuous(area.PageNumber, fraction);
    }
}
