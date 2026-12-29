using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Excise.Core.Document;

namespace Excise.Avalonia.Controls;

/// <summary>The boxes drawn over a page that take no input: applied redactions, and text found hidden.</summary>
internal sealed class ViewerPageBoxes
{
    private readonly PdfViewerControl _viewer;
    private readonly List<PdfPageRect> _applied = new();
    private readonly HashSet<Canvas> _drawnOn = new();

    internal ViewerPageBoxes(PdfViewerControl viewer) => _viewer = viewer;

    internal void AddApplied(PdfPageRect area)
    {
        _applied.Add(area);
        DrawApplied(area);
    }

    internal void ClearApplied()
    {
        _applied.Clear();
        Redraw();
    }

    internal void Redraw()
    {
        foreach (var layer in _drawnOn)
            layer.Children.Clear();
        _drawnOn.Clear();
        if (_viewer.Document == null)
            return;
        foreach (var area in _applied)
            DrawApplied(area);
        foreach (var hidden in _viewer.HiddenTextHighlights ?? [])
            DrawHiddenText(hidden);
    }

    private void DrawApplied(PdfPageRect area)
    {
        if (LayerFor(area, PageLayer.AppliedRedactions) is not { } layer)
            return;
        var at = _viewer.PageRectToOverlay(area);
        Place(layer, at.Position, new Rectangle
        {
            Fill = Brushes.Black,
            Stroke = Brushes.Black,
            StrokeThickness = 1,
            Width = at.Width,
            Height = at.Height,
        });
    }

    private void DrawHiddenText(HiddenTextHighlight hidden)
    {
        if (LayerFor(hidden.Bounds, PageLayer.HiddenText) is not { } layer)
            return;
        var at = _viewer.PageRectToOverlay(hidden.Bounds);
        Place(layer, at.Position, new Rectangle
        {
            Width = Math.Max(at.Width, 8),
            Height = Math.Max(at.Height, 8),
            Fill = new SolidColorBrush(Color.FromArgb(230, 255, 255, 0)),
            Stroke = new SolidColorBrush(Color.FromArgb(255, 220, 20, 20)),
            StrokeThickness = 2,
        });
        Place(layer, at.Position + new Point(2, 0), new TextBlock
        {
            Text = hidden.Text,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 180, 0, 0)),
            FontWeight = FontWeight.Bold,
            FontSize = Math.Max(10, at.Height * 0.75),
            TextWrapping = TextWrapping.NoWrap,
        });
    }

    private Canvas? LayerFor(PdfPageRect area, PageLayer layer)
    {
        if (_viewer.Document is not { } document || area.PageNumber < 1 || area.PageNumber > document.PageCount
            || _viewer.Pointer.Mapping.ActiveHitSurface.LayerOn(area.PageNumber, layer) is not { } canvas)
            return null;
        _drawnOn.Add(canvas);
        return canvas;
    }

    private static void Place(Canvas layer, Point at, Control box)
    {
        Canvas.SetLeft(box, at.X);
        Canvas.SetTop(box, at.Y);
        layer.Children.Add(box);
    }
}
