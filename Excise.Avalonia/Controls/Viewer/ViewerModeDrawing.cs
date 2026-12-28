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

/// <summary>Rubber-band drawings for redaction, form authoring, crop and typewriter.</summary>
internal sealed class ViewerModeDrawing
{
    private readonly PdfViewerControl _viewer;
    private readonly ViewerPointerInteraction _pointer;
    internal ViewerModeDrawing(PdfViewerControl viewer, ViewerPointerInteraction pointer)
    {
        _viewer = viewer;
        _pointer = pointer;
    }



    internal Rectangle? _tempRedactionRect;



    internal void DrawTemporaryRedactionRectangle(Point start, Point end)
    {
        if (_viewer.SinglePagePart.InteractionLayer == null) return;

        var rect = ViewerPointerInteraction.CreateRect(start, end);

        if (_tempRedactionRect == null)
        {
            _tempRedactionRect = new Rectangle
            {
                Fill = new SolidColorBrush(Color.FromArgb(0x40, 0x00, 0x00, 0x00)), // Semi-transparent black
                Stroke = Brushes.Red,
                StrokeThickness = 2,
                StrokeDashArray = new AvaloniaList<double> { 5, 5 }
            };
            _viewer.SinglePagePart.InteractionLayer.Children.Add(_tempRedactionRect);
        }

        Canvas.SetLeft(_tempRedactionRect, rect.X);
        Canvas.SetTop(_tempRedactionRect, rect.Y);
        _tempRedactionRect.Width = rect.Width;
        _tempRedactionRect.Height = rect.Height;
        _tempRedactionRect.IsVisible = true;
    }



    internal Rectangle? _tempTypewriterRect;



    internal void DrawTemporaryTypewriterRectangle(Point start, Point end)
    {
        if (_viewer.SinglePagePart.InteractionLayer == null)
            return;

        var rect = ViewerPointerInteraction.CreateRect(start, end);

        if (_tempTypewriterRect == null)
        {
            _tempTypewriterRect = new Rectangle
            {
                Fill = new SolidColorBrush(Color.FromArgb(0x24, 0x00, 0x7A, 0xCC)),
                Stroke = new SolidColorBrush(Color.FromArgb(0xEE, 0x00, 0x7A, 0xCC)),
                StrokeThickness = 1.5,
                StrokeDashArray = new global::Avalonia.Collections.AvaloniaList<double> { 4, 3 },
            };
            _viewer.SinglePagePart.InteractionLayer.Children.Add(_tempTypewriterRect);
        }

        Canvas.SetLeft(_tempTypewriterRect, rect.X);
        Canvas.SetTop(_tempTypewriterRect, rect.Y);
        _tempTypewriterRect.Width = rect.Width;
        _tempTypewriterRect.Height = rect.Height;
        _tempTypewriterRect.IsVisible = true;
    }



    internal global::Avalonia.Controls.Shapes.Path? _tempCropShade;



    /// <summary>The page outside the crop is dimmed, so what stays reads as what stays (#2375).</summary>
    internal void DrawTemporaryCropRectangle(Point start, Point end)
    {
        if (_viewer.SinglePagePart.InteractionLayer is not { } layer)
            return;

        if (_tempCropShade == null)
        {
            _tempCropShade = new global::Avalonia.Controls.Shapes.Path
            {
                Fill = new SolidColorBrush(Color.FromArgb(0x80, 0x00, 0x00, 0x00)),
                Stroke = new SolidColorBrush(Color.FromArgb(0xEE, 0x00, 0x7A, 0xCC)),
                StrokeThickness = 1.5,
            };
            layer.Children.Add(_tempCropShade);
        }

        // The layer is an unsized Canvas inside the overlay, which has the page's size.
        var page = new Rect(_viewer.SinglePagePart.OverlayCanvas.Bounds.Size);
        _tempCropShade.Data = new GeometryGroup
        {
            FillRule = FillRule.EvenOdd,
            Children =
            {
                new RectangleGeometry(page),
                new RectangleGeometry(ViewerPointerInteraction.CreateRect(start, end).Intersect(page)),
            },
        };
        _tempCropShade.IsVisible = true;
    }



    internal void ClearTemporaryDrawings()
    {
        if (_tempCropShade != null)
        {
            _tempCropShade.IsVisible = false;
        }

        if (_tempRedactionRect != null)
        {
            _tempRedactionRect.IsVisible = false;
        }


        if (_tempTypewriterRect != null)
        {
            _tempTypewriterRect.IsVisible = false;
        }

        if (_pointer._tempFreehandPath != null)
        {
            _pointer._tempFreehandPath.IsVisible = false;
        }

        if (_pointer._tempVertexPath != null)
        {
            _pointer._tempVertexPath.IsVisible = false;
        }
    }
}
