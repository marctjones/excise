using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Excise.Avalonia.Controls;

/// <summary>
/// The colors of text that was read from under a box: a solid fill that stands out from the page, and text that is
/// easy to read on it. Green, or blue where the page itself is green.
/// </summary>
/// <param name="Edge">Drawn around the fill where the page is about as light as the fill; otherwise null.</param>
internal sealed record ReadTextColors(IImmutableSolidColorBrush Fill, IImmutableSolidColorBrush Text, IPen? Edge)
{
    private const double EnoughContrast = 3;

    private static readonly (Color Dark, Color Light) Greens = (Color.FromRgb(0x12, 0x70, 0x2F), Color.FromRgb(0x4A, 0xDE, 0x80));
    private static readonly (Color Dark, Color Light) Blues = (Color.FromRgb(0x1D, 0x4E, 0xD8), Color.FromRgb(0x93, 0xC5, 0xFD));

    /// <summary>For a box with this color around it.</summary>
    internal static ReadTextColors On(Color page)
    {
        var (dark, light) = IsGreen(page) ? Blues : Greens;
        var isDark = Contrast(dark, page) >= Contrast(light, page);
        var fill = isDark ? dark : light;
        var text = isDark ? Brushes.White : Brushes.Black;
        return new ReadTextColors(new ImmutableSolidColorBrush(fill), text,
            Contrast(fill, page) < EnoughContrast ? new ImmutablePen(text, 1.5) : null);
    }

    /// <summary>The commonest color just outside a box, or white where the page isn't drawn yet.</summary>
    /// <param name="drawn">The drawn part of the page.</param>
    /// <param name="area">Where that part is, in the box's coordinates.</param>
    internal static Color Around(WriteableBitmap? drawn, Rect area, Rect box)
    {
        if (drawn == null || area.Width <= 0 || area.Height <= 0 || drawn.Format != PixelFormat.Bgra8888)
            return Colors.White;
        using var pixels = drawn.Lock();
        // Colors a shade apart count as one: a photo or a shading has no two pixels alike.
        return PointsAround(box).Select(p => At(pixels, (p.X - area.X) / area.Width, (p.Y - area.Y) / area.Height))
            .OfType<Color>().GroupBy(c => (c.R >> 5, c.G >> 5, c.B >> 5))
            .OrderByDescending(same => same.Count()).Select(same => (Color?)same.First()).FirstOrDefault() ?? Colors.White;
    }

    internal static double Contrast(Color a, Color b)
    {
        var (la, lb) = (Luminance(a), Luminance(b));
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static IEnumerable<Point> PointsAround(Rect box)
    {
        const int along = 12;
        var ring = box.Inflate(4);
        for (var i = 0; i <= along; i++)
        {
            var (x, y) = (ring.X + ring.Width * i / along, ring.Y + ring.Height * i / along);
            yield return new Point(x, ring.Top);
            yield return new Point(x, ring.Bottom);
            yield return new Point(ring.Left, y);
            yield return new Point(ring.Right, y);
        }
    }

    private static unsafe Color? At(ILockedFramebuffer pixels, double x, double y)
    {
        if (x is < 0 or >= 1 || y is < 0 or >= 1)
            return null;
        var pixel = (byte*)pixels.Address + (long)(int)(y * pixels.Size.Height) * pixels.RowBytes + (int)(x * pixels.Size.Width) * 4;
        // A cell that isn't drawn yet is empty.
        return pixel[3] == 255 ? Color.FromRgb(pixel[2], pixel[1], pixel[0]) : null;
    }

    private static bool IsGreen(Color color)
    {
        var hsv = color.ToHsv();
        return hsv.H is > 70 and < 180 && hsv.S > 0.15 && hsv.V > 0.15;
    }

    private static double Luminance(Color color)
    {
        return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);

        static double Linear(byte channel)
        {
            var c = channel / 255.0;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
    }
}
