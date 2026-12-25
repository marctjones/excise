using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using AwesomeAssertions;
using Excise.App.Tests.Utilities;
using Excise.Avalonia.Controls;
using SkiaSharp;
using Xunit;

namespace Excise.App.Tests.Controls;

/// <summary>
/// #2516 replaced one Rectangle per search match with one drawn layer. The highlights must
/// look exactly as the Rectangles did: same fill, same edge inside the box, current match
/// stronger. The reference is drawn with the Rectangle controls the views used before.
/// </summary>
public class SearchHighlightLayerPixelTests
{
    private const int Size = 120;

    private static readonly PdfSearchHighlight[] Highlights =
    {
        new(10, 10, 40, 16, isCurrent: false),
        new(30, 20, 40, 16, isCurrent: false), // overlaps the first
        new(20.5, 60.25, 50.5, 18.5, isCurrent: true), // fractional, as page mapping gives
        new(80, 90, 1.5, 1.5, isCurrent: false), // thinner than its edge
    };

    [FixedAvaloniaFact]
    public void Layer_DrawsTheSamePixels_AsTheRectanglesItReplaced()
    {
        var reference = new Canvas { Width = Size, Height = Size, Background = Brushes.White };
        foreach (var h in Highlights)
        {
            var r = new Rectangle
            {
                Fill = new SolidColorBrush(h.IsCurrent ? Color.FromArgb(0x90, 0xFF, 0x98, 0x00) : Color.FromArgb(0x60, 0xFF, 0xFF, 0x00)),
                Stroke = new SolidColorBrush(h.IsCurrent ? Color.FromArgb(0xFF, 0xE6, 0x51, 0x00) : Color.FromArgb(0xFF, 0xFF, 0x98, 0x00)),
                StrokeThickness = h.IsCurrent ? 2 : 1,
                Width = h.Width,
                Height = h.Height,
            };
            Canvas.SetLeft(r, h.X);
            Canvas.SetTop(r, h.Y);
            reference.Children.Add(r);
        }

        var layer = new SearchHighlightLayer { Width = Size, Height = Size, Highlights = Highlights };
        var drawn = new Panel { Width = Size, Height = Size, Background = Brushes.White };
        drawn.Children.Add(layer);

        using var expected = Render(reference);
        using var actual = Render(drawn);
        int differing = 0, inked = 0;
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
            {
                var e = expected.GetPixel(x, y);
                var a = actual.GetPixel(x, y);
                if (e != SKColors.White) inked++;
                if (System.Math.Abs(e.Red - a.Red) > 2 || System.Math.Abs(e.Green - a.Green) > 2 ||
                    System.Math.Abs(e.Blue - a.Blue) > 2)
                    differing++;
            }

        inked.Should().BeGreaterThan(2000, "fixture: the Rectangles drew the highlights");
        differing.Should().Be(0, "the layer draws each highlight as its Rectangle did");
    }

    [FixedAvaloniaFact]
    public void ACurrentMatchOnTwoLines_IsDrawnStrongerOnBoth()
    {
        var layer = new SearchHighlightLayer
        {
            Width = Size,
            Height = Size,
            Highlights = [new(60, 10, 40, 16, isCurrent: true), new(10, 40, 40, 16, isCurrent: true)],
        };
        var panel = new Panel { Width = Size, Height = Size, Background = Brushes.White };
        panel.Children.Add(layer);
        using var bitmap = Render(panel);
        bitmap.GetPixel(80, 18).Should().NotBe(SKColors.White);
        bitmap.GetPixel(30, 48).Should().Be(bitmap.GetPixel(80, 18), "#2612: only the last line used to be drawn");
    }

    [FixedAvaloniaFact]
    public void ACurrentMatchInSmallText_HasAThinnerEdge()
    {
        var layer = new SearchHighlightLayer { Width = Size, Height = Size, Highlights = [new(10, 10, 40, 8, isCurrent: true)] };
        var panel = new Panel { Width = Size, Height = Size, Background = Brushes.White };
        panel.Children.Add(layer);
        using var bitmap = Render(panel);
        bitmap.GetPixel(30, 10).Should().NotBe(bitmap.GetPixel(30, 14), "it has an edge");
        bitmap.GetPixel(30, 11).Should().Be(bitmap.GetPixel(30, 14), "and the full one would cover half the word (#2692)");
    }

    [FixedAvaloniaFact]
    public void WithoutLayoutRounding_TheLayerDrawsAtTheExactPosition()
    {
        var at = new[] { new PdfSearchHighlight(10.5, 10.5, 20, 20, isCurrent: false) };
        var layer = new SearchHighlightLayer { Width = Size, Height = Size, Highlights = at, UseLayoutRounding = false };
        var panel = new Panel { Width = Size, Height = Size, Background = Brushes.White };
        panel.Children.Add(layer);
        using var bitmap = Render(panel);
        // The left edge straddles pixels 10 and 11, so both carry part of it; rounded, one would.
        var a = bitmap.GetPixel(10, 20);
        var b = bitmap.GetPixel(11, 20);
        a.Should().NotBe(SKColors.White);
        b.Should().NotBe(a, "an unrounded half-pixel edge is spread over two pixels");
    }

    private static SKBitmap Render(Control control)
    {
        control.Measure(new Size(Size, Size));
        control.Arrange(new Rect(0, 0, Size, Size));
        using var rt = new RenderTargetBitmap(new PixelSize(Size, Size));
        rt.Render(control);
        using var ms = new MemoryStream();
        rt.Save(ms, PngBitmapEncoderOptions.Default);
        ms.Position = 0;
        return SKBitmap.Decode(ms);
    }
}
