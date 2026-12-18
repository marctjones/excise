using System;
using SkiaSharp;

namespace Excise.Rendering.Tests.Differential.Conformance.Pdf20;

/// <summary>
/// The conformance suite's comparison (#1709): two renders agree when every
/// 10x10-pixel cell has nearly the same mean colour. Cells absorb what the
/// suite must not judge (anti-aliasing, a substituted font's outline, the
/// registered Skia rasterisation differences) and keep what it must (a missing
/// fill, a wrong colour, a cap or clip that is not there).
///
/// <para>The distance is the largest per-channel difference between the two
/// means of any one cell, 0 to 255. One number per pair, so a case can state
/// both of its thresholds in the same unit: agree below
/// <see cref="MatchTolerance"/>, and its control must differ by at least
/// <see cref="ControlMargin"/>, twice as far, so a renderer that ignored the
/// variant could not land inside the tolerance.</para>
/// </summary>
internal static class CellGrid
{
    public const int Cell = 10;
    public const int MatchTolerance = 32;
    public const int ControlMargin = 2 * MatchTolerance;

    public static int Distance(SKBitmap a, SKBitmap b)
    {
        if (a.Width != b.Width || a.Height != b.Height)
            throw new ArgumentException($"render sizes differ: {a.Width}x{a.Height} vs {b.Width}x{b.Height}");
        int worst = 0;
        for (int cy = 0; cy + Cell <= a.Height; cy += Cell)
            for (int cx = 0; cx + Cell <= a.Width; cx += Cell)
            {
                var ma = Mean(a, cx, cy);
                var mb = Mean(b, cx, cy);
                worst = Math.Max(worst, (int)Math.Round(Math.Max(
                    Math.Abs(ma.R - mb.R), Math.Max(Math.Abs(ma.G - mb.G), Math.Abs(ma.B - mb.B)))));
            }
        return worst;
    }

    /// <summary>Mean colour of one cell, composited over white.</summary>
    private static (double R, double G, double B) Mean(SKBitmap bmp, int x0, int y0)
    {
        double r = 0, g = 0, b = 0;
        for (int y = y0; y < y0 + Cell; y++)
            for (int x = x0; x < x0 + Cell; x++)
            {
                var c = bmp.GetPixel(x, y);
                double a = c.Alpha / 255.0;
                r += c.Red * a + 255 * (1 - a);
                g += c.Green * a + 255 * (1 - a);
                b += c.Blue * a + 255 * (1 - a);
            }
        const double n = Cell * Cell;
        return (r / n, g / n, b / n);
    }
}
