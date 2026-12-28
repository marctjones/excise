using System;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using static Excise.Avalonia.Controls.PdfViewerControl;

namespace Excise.Avalonia.Controls;

/// <summary>Hidden-text reveal overlays on the single-page view.</summary>
internal sealed class SinglePageHiddenTextOverlays
{
    private readonly SinglePageView _view;

    internal SinglePageHiddenTextOverlays(SinglePageView view) => _view = view;

    internal void RedrawHiddenTextOverlays()
    {
        var layer = _view.HiddenTextRevealLayer;
        if (layer == null) return;
        layer.Children.Clear();

        var highlights = _view.HiddenTextHighlights;
        if (highlights == null) return;

        foreach (var h in highlights)
        {
            var bounds = ToAvaloniaRect(_view.ToViewerDips(h.Bounds));
            var fill = Color.FromArgb(230, 255, 255, 0);  // yellow
            var stroke = Color.FromArgb(255, 220, 20, 20);
            var ink = Color.FromArgb(255, 180, 0, 0);

            var bg = new Rectangle
            {
                Width = Math.Max(bounds.Width, 8),
                Height = Math.Max(bounds.Height, 8),
                Fill = new SolidColorBrush(fill),
                Stroke = new SolidColorBrush(stroke),
                StrokeThickness = 2,
            };
            Canvas.SetLeft(bg, bounds.X);
            Canvas.SetTop(bg, bounds.Y);
            layer.Children.Add(bg);

            var label = new TextBlock
            {
                Text = h.Text,
                Foreground = new SolidColorBrush(ink),
                FontWeight = FontWeight.Bold,
                FontSize = Math.Max(10, bounds.Height * 0.75),
                TextWrapping = TextWrapping.NoWrap,
            };
            Canvas.SetLeft(label, bounds.X + 2);
            Canvas.SetTop(label, bounds.Y);
            layer.Children.Add(label);
        }
    }
}
