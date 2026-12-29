using Excise.Core.Document;
using Excise.Rendering;
using SkiaSharp;

namespace Excise.Pages;

/// <summary>
/// Draws parts of pages, and keeps what it drew. A tile is cut from the drawing of the whole page at its scale,
/// so the tiles beside it are quick and fit without a seam. A page too large for that is drawn in blocks.
/// </summary>
internal sealed class DrawnPages(long maxKeptPixels, long maxWholePagePixels, int blockSide) : IDisposable
{
    private const int BytesPerPixel = 4;

    private readonly SkiaRenderer _renderer = new();
    private readonly Dictionary<Key, Drawing> _kept = [];
    private readonly LinkedList<Key> _oldestFirst = [];
    private long _keptPixels;

    /// <param name="scale">Pixels to a unit of the page's own space.</param>
    private readonly record struct Key(int Page, double Scale, int Turn, SKRectI Area);

    /// <param name="MissingFonts">Fonts the drawing needs and nobody has, by the names the PDF gives them.</param>
    private readonly record struct Drawing(SKBitmap Bitmap, IReadOnlyCollection<string> MissingFonts);

    /// <summary>How many times a page or block was drawn. For tests.</summary>
    internal int Draws { get; private set; }

    /// <summary>
    /// The pixels of <paramref name="wanted"/>, in pixels of the whole page: red, green, blue, alpha, row by row
    /// from the top. White outside the page.
    /// </summary>
    /// <param name="missingFonts">Gets the names of the fonts whose text is not drawn, for want of a font that has it.
    /// They are those of the whole page, or of the blocks that were needed.</param>
    public byte[] Draw(PdfPage page, double scale, SKRectI wanted, CancellationToken cancellationToken, int turn = 0,
        ISet<string>? missingFonts = null)
    {
        bool quarter = turn is 90 or 270;
        var width = PixelCount((quarter ? page.VisualHeight : page.VisualWidth) * scale);
        var height = PixelCount((quarter ? page.VisualWidth : page.VisualHeight) * scale);
        var (blockWidth, blockHeight) = (long)width * height <= maxWholePagePixels
            ? (width, height)
            : (blockSide, blockSide);

        var pixels = GC.AllocateUninitializedArray<byte>(checked(wanted.Width * wanted.Height * BytesPerPixel));
        pixels.AsSpan().Fill(0xFF);
        var onPage = SKRectI.Intersect(wanted, new SKRectI(0, 0, width, height));
        if (onPage.Width <= 0 || onPage.Height <= 0)
            return pixels;

        for (var top = onPage.Top / blockHeight * blockHeight; top < onPage.Bottom; top += blockHeight)
        {
            for (var left = onPage.Left / blockWidth * blockWidth; left < onPage.Right; left += blockWidth)
            {
                var block = new SKRectI(left, top, Math.Min(left + blockWidth, width), Math.Min(top + blockHeight, height));
                var drawing = Get(page, scale, turn, block, cancellationToken);
                Copy(drawing.Bitmap, block, pixels, wanted);
                missingFonts?.UnionWith(drawing.MissingFonts);
            }
        }
        return pixels;
    }

    /// <summary>Let go of everything drawn.</summary>
    public void Clear()
    {
        foreach (var drawing in _kept.Values)
            drawing.Bitmap.Dispose();
        _kept.Clear();
        _oldestFirst.Clear();
        _keptPixels = 0;
    }

    /// <summary>Let go of the drawings of one page, which no longer looks like them.</summary>
    /// <param name="page">Its number, from 1.</param>
    public void Forget(int page)
    {
        foreach (var key in _kept.Keys.Where(key => key.Page == page).ToList())
        {
            _kept.Remove(key, out var drawing);
            drawing.Bitmap.Dispose();
            _oldestFirst.Remove(key);
            _keptPixels -= (long)key.Area.Width * key.Area.Height;
        }
    }

    public void Dispose() => Clear();

    private Drawing Get(PdfPage page, double scale, int turn, SKRectI area, CancellationToken cancellationToken)
    {
        var key = new Key(page.PageNumber, scale, turn, area);
        if (_kept.TryGetValue(key, out var drawing))
        {
            _oldestFirst.Remove(key);
            _oldestFirst.AddLast(key);
            return drawing;
        }

        // Before drawing, so that the old drawings and the new one are never held together.
        var size = (long)area.Width * area.Height;
        while (_keptPixels + size > maxKeptPixels && _oldestFirst.First is { } oldest)
        {
            _oldestFirst.RemoveFirst();
            _kept.Remove(oldest.Value, out var dropped);
            dropped.Bitmap?.Dispose();
            _keptPixels -= (long)oldest.Value.Area.Width * oldest.Value.Area.Height;
        }

        var missingFonts = new HashSet<string>();
        var options = new RenderOptions { Scale = scale, PixelRect = area, Turn = turn, MissingFontSink = missingFonts };
        drawing = new Drawing(_renderer.RenderPage(page, options, cancellationToken), missingFonts);
        Draws++;
        _kept.Add(key, drawing);
        _oldestFirst.AddLast(key);
        _keptPixels += size;
        return drawing;
    }

    private static void Copy(SKBitmap drawn, SKRectI drawnArea, byte[] pixels, SKRectI wanted)
    {
        var shared = SKRectI.Intersect(drawnArea, wanted);
        var from = drawn.GetPixelSpan();
        for (var y = shared.Top; y < shared.Bottom; y++)
        {
            from.Slice((y - drawnArea.Top) * drawn.RowBytes + (shared.Left - drawnArea.Left) * BytesPerPixel, shared.Width * BytesPerPixel)
                .CopyTo(pixels.AsSpan(((y - wanted.Top) * wanted.Width + shared.Left - wanted.Left) * BytesPerPixel));
        }
    }

    /// <summary>Half of what an int holds, so that adding a block to a position cannot overflow.</summary>
    private static int PixelCount(double size) => size <= int.MaxValue / 2
        ? Math.Max(1, (int)Math.Ceiling(size))
        : throw new RenderResourceLimitException($"The page would be {size:0} pixels on one side.");
}
