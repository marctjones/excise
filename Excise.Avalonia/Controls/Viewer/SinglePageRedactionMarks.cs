using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Excise.Core.Document;
using static Excise.Avalonia.Controls.PdfViewerControl;

namespace Excise.Avalonia.Controls;

/// <summary>Pending and applied redaction overlays on the single-page view.</summary>
internal sealed class SinglePageRedactionMarks
{
    private readonly SinglePageView _view;

    internal SinglePageRedactionMarks(SinglePageView view) => _view = view;

    internal void AddPendingRedaction(PdfPageRect area)
    {
        var redactionLayer = _view.PendingRedactionsLayer;
        if (redactionLayer == null) return;

        var viewerArea = ToAvaloniaRect(_view.ToViewerDips(area));
        var rect = new Rectangle
        {
            Fill = Brushes.Transparent,
            Stroke = Brushes.Red,
            StrokeThickness = 2,
            StrokeDashArray = new AvaloniaList<double> { 5, 3 },
            Width = viewerArea.Width,
            Height = viewerArea.Height
        };

        Canvas.SetLeft(rect, viewerArea.X);
        Canvas.SetTop(rect, viewerArea.Y);
        redactionLayer.Children.Add(rect);
    }

    internal void ClearPendingRedactions()
    {
        var redactionLayer = _view.PendingRedactionsLayer;
        redactionLayer?.Children.Clear();
    }

    internal void AddAppliedRedaction(PdfPageRect area)
    {
        var appliedLayer = _view.AppliedRedactionsLayer;
        if (appliedLayer == null) return;

        var viewerArea = ToAvaloniaRect(_view.ToViewerDips(area));
        var rect = new Rectangle
        {
            Fill = Brushes.Black,
            Stroke = Brushes.Black,
            StrokeThickness = 1,
            Width = viewerArea.Width,
            Height = viewerArea.Height
        };

        Canvas.SetLeft(rect, viewerArea.X);
        Canvas.SetTop(rect, viewerArea.Y);
        appliedLayer.Children.Add(rect);
    }

    internal void ClearAppliedRedactions()
    {
        var appliedLayer = _view.AppliedRedactionsLayer;
        appliedLayer?.Children.Clear();
    }
}
