using System;
using System.Collections.Generic;
using Avalonia;
using Excise.Core.Document;
using static Excise.Avalonia.Controls.PdfViewerControl;

namespace Excise.Avalonia.Controls;

/// <summary>Search-match highlights and scrolling a match into view on the single-page view.</summary>
internal sealed class SinglePageSearchHighlights
{
    private readonly SinglePageView _view;

    internal SinglePageSearchHighlights(SinglePageView view) => _view = view;

    internal void AddSearchHighlight(PdfPageRect area, bool isCurrent = false)
    {
        var searchLayer = _view.SearchHighlightsLayer;
        if (searchLayer == null) return;

        var existing = searchLayer.Highlights;
        var rects = new PdfSearchHighlight[existing.Count + 1];
        for (var i = 0; i < existing.Count; i++)
            rects[i] = existing[i];
        rects[^1] = ToSearchHighlight(area, isCurrent);
        searchLayer.Highlights = rects;
    }

    internal void SetSearchHighlights(IReadOnlyList<PdfPageRect> areas, IReadOnlyList<PdfPageRect> current)
    {
        var searchLayer = _view.SearchHighlightsLayer;
        if (searchLayer == null) return;
        if (areas.Count == 0)
        {
            searchLayer.Highlights = Array.Empty<PdfSearchHighlight>();
            return;
        }

        var rects = new PdfSearchHighlight[areas.Count];
        for (var i = 0; i < rects.Length; i++)
            rects[i] = ToSearchHighlight(areas[i], current.Contains(areas[i]));
        searchLayer.Highlights = rects;
    }

    private PdfSearchHighlight ToSearchHighlight(PdfPageRect area, bool isCurrent)
    {
        var r = ToAvaloniaRect(_view.ToViewerDips(area));
        return new PdfSearchHighlight(r.X, r.Y, r.Width, r.Height, isCurrent);
    }

    internal void RevealArea(PdfPageRect area, double coveredTop = 0)
    {
        var scroller = _view.PdfScrollViewer;
        var layer = _view.SearchHighlightsLayer;
        if (scroller == null || layer == null || area.PageNumber != _view.CurrentPage) return;

        var r = ToAvaloniaRect(_view.ToViewerDips(area));
        if (layer.TranslatePoint(new Point(r.X, r.Y), scroller) is not { } inViewport) return;
        var viewport = scroller.Viewport;
        if (viewport.Width <= 0 || viewport.Height <= 0) return;

        var offset = scroller.Offset;
        var x = offset.X;
        var y = offset.Y;
        if (inViewport.X < 0 || inViewport.X + r.Width > viewport.Width)
            x = Math.Max(0, offset.X + inViewport.X - (viewport.Width / 3));
        if (inViewport.Y < coveredTop || inViewport.Y + r.Height > viewport.Height)
            y = Math.Max(0, offset.Y + inViewport.Y - Math.Max(viewport.Height / 3, coveredTop));
        if (x != offset.X || y != offset.Y)
            scroller.Offset = new Vector(x, y);
    }

    internal void ClearSearchHighlights()
    {
        if (_view.SearchHighlightsLayer is { } searchLayer)
            searchLayer.Highlights = Array.Empty<PdfSearchHighlight>();
    }
}
