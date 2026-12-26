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
    private readonly Dictionary<Key, SKBitmap> _kept = [];
    private readonly LinkedList<Key> _oldestFirst = [];
    private long _keptPixels;

    /// <param name="scale">Pixels to a unit of the page's own space.</param>
    private readonly record struct Key(int Page, double Scale, int Turn, SKRectI Area);

    /// <summary>How many times a page or block was drawn. For tests.</summary>
    internal int Draws { get; private set; }

    /// <summary>
    /// The pixels of <paramref name="wanted"/>, in pixels of the whole page: red, green, blue, alpha, row by row
    /// from the top. White outside the page.
    /// </summary>
    public byte[] Draw(PdfPage page, double scale, SKRectI wanted, CancellationToken cancellationToken, int turn = 0)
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
                Copy(Get(page, scale, turn, block, cancellationToken), block, pixels, wanted);
            }
        }
        return pixels;
    }

    /// <summary>Let go of everything drawn.</summary>
    public void Clear()
    {
        foreach (var bitmap in _kept.Values)
            bitmap.Dispose();
        _kept.Clear();
        _oldestFirst.Clear();
        _keptPixels = 0;
    }

    public void Dispose() => Clear();

    private SKBitmap Get(PdfPage page, double scale, int turn, SKRectI area, CancellationToken cancellationToken)
    {
        var key = new Key(page.PageNumber, scale, turn, area);
        if (_kept.TryGetValue(key, out var bitmap))
        {
            _oldestFirst.Remove(key);
            _oldestFirst.AddLast(key);
            return bitmap;
        }

        // Before drawing, so that the old drawings and the new one are never held together.
        var size = (long)area.Width * area.Height;
        while (_keptPixels + size > maxKeptPixels && _oldestFirst.First is { } oldest)
        {
            _oldestFirst.RemoveFirst();
            _kept.Remove(oldest.Value, out var dropped);
            dropped?.Dispose();
            _keptPixels -= (long)oldest.Value.Area.Width * oldest.Value.Area.Height;
        }

        bitmap = _renderer.RenderPage(page, new RenderOptions { Scale = scale, PixelRect = area, Turn = turn }, cancellationToken);
        Draws++;
        _kept.Add(key, bitmap);
        _oldestFirst.AddLast(key);
        _keptPixels += size;
        return bitmap;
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
