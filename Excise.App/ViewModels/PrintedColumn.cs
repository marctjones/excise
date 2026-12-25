using System;
using Excise.Core.Document;
using Excise.Rendering;

namespace Excise.App.ViewModels;

/// <summary>
/// How far to the left and the right a page has anything on it (#2695), from the middle of the page, in DIPs at
/// 100 %. From the middle because that is where pages of different widths line up.
/// </summary>
internal readonly record struct PrintedColumn(double Left, double Right)
{
    /// <summary>Of the page's width. Without it a page with one short line would be blown up to fill the screen.</summary>
    private const double NarrowestShare = 0.5;

    private const int Dpi = 36;

    /// <summary>Paler than this is white to the eye.</summary>
    private const byte White = 250;

    public double Width => Right - Left;

    public PrintedColumn Union(PrintedColumn other) => new(Math.Min(Left, other.Left), Math.Max(Right, other.Right));

    /// <summary>
    /// Looks at a small picture of the page, so that whatever shows counts: text, scans, lines, notes and form
    /// fields, empty ones too. Null when the page is blank. Takes as long as drawing a thumbnail; any thread.
    /// </summary>
    public static PrintedColumn? Measure(PdfPage page)
    {
        using var picture = new SkiaRenderer().RenderPage(page, new RenderOptions { Dpi = Dpi, HighlightFormFields = true });
        int left = picture.Width, right = -1;
        var pixels = picture.GetPixelSpan();
        for (var y = 0; y < picture.Height; y++)
        {
            var row = pixels.Slice(y * picture.RowBytes, picture.Width * picture.BytesPerPixel);
            for (var x = 0; x < left; x++)
            {
                if (IsPrinted(row, x, picture.BytesPerPixel))
                    left = x;
            }
            for (var x = picture.Width - 1; x > right; x--)
            {
                if (IsPrinted(row, x, picture.BytesPerPixel))
                    right = x;
            }
        }
        if (right < 0)
            return null;

        // One pixel more on each side, for what falls between two.
        var width = page.VisualWidth * 96 / 72;
        var pixel = width / picture.Width;
        var from = Math.Max(0, (left - 1) * pixel);
        var to = Math.Min(width, (right + 2) * pixel);
        if (width * NarrowestShare - (to - from) is > 0 and var missing)
        {
            from = Math.Clamp(from - (missing / 2), 0, width * (1 - NarrowestShare));
            to = from + (width * NarrowestShare);
        }
        return new PrintedColumn(from - (width / 2), to - (width / 2));
    }

    /// <summary>For a page that cannot be measured.</summary>
    public static PrintedColumn WholeWidth(PdfPage page) => new(-page.VisualWidth * 48 / 72, page.VisualWidth * 48 / 72);

    private static bool IsPrinted(ReadOnlySpan<byte> row, int x, int bytesPerPixel) =>
        row.Slice(x * bytesPerPixel, bytesPerPixel).IndexOfAnyInRange((byte)0, (byte)(White - 1)) >= 0;
}
