using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Text;

namespace Excise.Avalonia.Controls;

/// <summary>What a drag draws while it runs, for every tool: rubber bands, the crop shade and unfinished paths.</summary>
internal sealed class ViewerModeDrawing
{
    private readonly PdfViewerControl _viewer;
    internal ViewerModeDrawing(PdfViewerControl viewer) => _viewer = viewer;



    /// <summary>Show a shape on a page, in the layer the view on screen has for that page's tools.</summary>
    private bool ShowOn(int page, Control shape)
    {
        if (_viewer.Pointer.Mapping.ActiveHitSurface.LayerOn(page, PageLayer.Tool) is not { } layer)
            return false;
        if (!ReferenceEquals(shape.Parent, layer))
        {
            (shape.Parent as Canvas)?.Children.Remove(shape);
            layer.Children.Add(shape);
        }
        shape.IsVisible = true;
        return true;
    }



    private void ShowRectangle(int page, Rectangle shape, Point start, Point end)
    {
        if (!ShowOn(page, shape))
            return;
        var rect = ViewerPointerMapping.CreateRect(start, end);
        Canvas.SetLeft(shape, rect.X);
        Canvas.SetTop(shape, rect.Y);
        shape.Width = rect.Width;
        shape.Height = rect.Height;
    }



    private Rectangle? _tempRedactionRect;



    internal void DrawTemporaryRedactionRectangle(int page, Point start, Point end) =>
        ShowRectangle(page, _tempRedactionRect ??= new Rectangle
        {
            Fill = new SolidColorBrush(Color.FromArgb(0x40, 0x00, 0x00, 0x00)), // Semi-transparent black
            Stroke = Brushes.Red,
            StrokeThickness = 2,
            StrokeDashArray = new AvaloniaList<double> { 5, 5 },
        }, start, end);



    private Rectangle? _tempTypewriterRect;



    internal void DrawTemporaryTypewriterRectangle(int page, Point start, Point end) =>
        ShowRectangle(page, _tempTypewriterRect ??= new Rectangle
        {
            Fill = new SolidColorBrush(Color.FromArgb(0x24, 0x00, 0x7A, 0xCC)),
            Stroke = new SolidColorBrush(Color.FromArgb(0xEE, 0x00, 0x7A, 0xCC)),
            StrokeThickness = 1.5,
            StrokeDashArray = new AvaloniaList<double> { 4, 3 },
        }, start, end);



    private global::Avalonia.Controls.Shapes.Path? _tempCropShade;



    /// <summary>The page outside the crop is dimmed, so what stays reads as what stays (#2375).</summary>
    internal void DrawTemporaryCropRectangle(int page, Point start, Point end)
    {
        _tempCropShade ??= new global::Avalonia.Controls.Shapes.Path
        {
            Fill = new SolidColorBrush(Color.FromArgb(0x80, 0x00, 0x00, 0x00)),
            Stroke = new SolidColorBrush(Color.FromArgb(0xEE, 0x00, 0x7A, 0xCC)),
            StrokeThickness = 1.5,
        };
        if (_viewer.Document is not { } document || !ShowOn(page, _tempCropShade))
            return;

        var shown = _viewer.ShownPage(document, page);
        var whole = new Rect(PdfViewerControl.SinglePageLayoutSize(
            shown.VisualWidth, shown.VisualHeight, PdfViewerControl.EffectiveSinglePageRenderDpi(shown)));
        _tempCropShade.Data = new GeometryGroup
        {
            FillRule = FillRule.EvenOdd,
            Children =
            {
                new RectangleGeometry(whole),
                new RectangleGeometry(ViewerPointerMapping.CreateRect(start, end).Intersect(whole)),
            },
        };
    }



    private Polyline? _tempFreehandPath;



    internal void DrawFreehandPath(int page, IReadOnlyList<Point> points) => DrawPath(page, ref _tempFreehandPath, points);



    private Polyline? _tempVertexPath;



    internal void DrawVertexPath(int page, IReadOnlyList<Point> points) => DrawPath(page, ref _tempVertexPath, points);



    private void DrawPath(int page, ref Polyline? path, IReadOnlyList<Point> points)
    {
        path ??= new Polyline
        {
            Stroke = Brushes.Red,
            StrokeThickness = 2,
            StrokeJoin = PenLineJoin.Round,
            StrokeLineCap = PenLineCap.Round,
        };
        if (ShowOn(page, path))
            path.Points = new Points(points);
    }



    internal void ClearTemporaryDrawings()
    {
        foreach (var shape in new Control?[] { _tempCropShade, _tempRedactionRect, _tempTypewriterRect, _tempFreehandPath, _tempVertexPath })
        {
            if (shape != null)
                shape.IsVisible = false;
        }
    }
}
