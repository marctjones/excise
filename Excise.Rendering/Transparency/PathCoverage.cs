using Excise.Rendering.Canvas;
using Excise.Rendering.Skia;
using SkiaSharp;

namespace Excise.Rendering.Transparency;

/// <summary>How much of each pixel a path covers, in a bitmap kept from one paint to the next.</summary>
internal sealed class PathCoverage(bool antiAlias) : IDisposable
{
    // Largest coverage mask (width * height, in pixels) requested on the current
    // thread. #1924: a stroke (or a dashed fill) used to always request a
    // page-sized mask regardless of the painted geometry's actual
    // extent; this tracks what's actually requested so a test can assert the
    // request stays bounded to the geometry instead of the whole page.
    // Thread-static so parallel test collections cannot interfere with each
    // other's counts; reset by whoever begins measuring (see
    // DeviceCmykOverprintMaskSizeTests).
    [ThreadStatic]
    internal static long PeakPixels;

    private SKBitmap? _mask;
    private bool _disposed;

    /// <summary>
    /// Rasterizes path coverage into a reusable alpha mask for the
    /// per-pixel paint loops, whose pixel (0, 0) is the window's corner.
    /// The mask is bounded to the path's device-space
    /// bounds (the only pixels those loops ever read), not the full page.
    /// The mask canvas gets the same total matrix post-translated by the
    /// integer offset (-left, -top); an integer pixel translation leaves
    /// Skia's antialiased fill coverage of every in-window pixel
    /// byte-identical to a full-page mask. The mask itself ignores the canvas
    /// clip; the paint loops apply it (#2273): they shrink the window to the
    /// clip's bounds, and take a clip that is not a pixel rectangle from the canvas.
    ///
    /// All paint styles use the caller's bounded read window (#1924),
    /// including the complete stroke outline for strokes (#1932). A larger mask
    /// (a stroke or a dashed fill used to get a page-sized one, 10+ MB on a
    /// US-Letter page, to cover even a hairline rule) changes nothing that is read.
    /// </summary>
    public SKBitmap Rasterize(SKPath path, SKMatrix matrix, SKRectI window, StrokeSettings? stroke)
    {
        PeakPixels = Math.Max(PeakPixels, (long)window.Width * window.Height);
        var mask = GetMask(window.Width, window.Height);
        matrix.TransX -= window.Left;
        matrix.TransY -= window.Top;
        using var canvas = new SKCanvas(mask);
        using var paint = stroke?.CreatePaint() ?? new SKPaint();
        paint.Color = SKColors.White;
        paint.IsAntialias = antiAlias;

        // Clear only the pixels the paint loops read. The draw itself
        // stays unclipped: the geometry passed in is already bounded to
        // paint bounds (+-1px) by the caller, so it is always strictly
        // inside that window/cull rect -- a dash path effect's cull-line
        // optimisation only rewrites endpoints that fall OUTSIDE the
        // cull rect, which never happens here, so dash segmentation is
        // unaffected by the mask's size. Stale pixels the path may
        // repaint outside the window are never read.
        canvas.Save();
        canvas.ClipRect(
            SKRect.Create(0, 0, window.Width, window.Height),
            SKClipOperation.Intersect,
            antialias: false);
        canvas.Clear(SKColors.Transparent);
        canvas.Restore();
        canvas.SetMatrix(matrix);
        canvas.DrawPath(path, paint);
        return mask;
    }

    /// <summary>The device rectangle that a fill, or a stroke when given, of the path can mark.</summary>
    public static SKRect DeviceBounds(SKPath path, SKMatrix matrix, StrokeSettings? strokeOrFill)
    {
        if (strokeOrFill is not { Width: > 0 } stroke)
            return matrix.MapRect(path.Bounds);

        // #1932: raw path bounds omit stroke width, end caps and miter tips.
        // Bound the painted stroke before transforming it, so nonuniform scale
        // and shear also carry the complete outline into device space. Include
        // the dash effect so caps at interior dash endpoints are included too.
        using var paint = stroke.CreatePaint();
        using var outline = new SKPath();
        if (paint.GetFillPath(path, outline))
            return matrix.MapRect(SKRect.Union(path.Bounds, outline.Bounds));

        // Degenerate stroke conversion: retain a conservative geometric bound.
        var bounds = path.Bounds;
        var outset = stroke.Width * Math.Max(2, stroke.MiterLimit) / 2;
        bounds.Inflate(outset, outset);
        return matrix.MapRect(bounds);
    }

    /// <summary>
    /// Scales a coverage mask whose origin is the region's corner
    /// by the canvas clip's own coverage (#2273). Skia does not hand the clip back, so the
    /// window is emptied, filled white through the clip, read, and put back. Only for a canvas
    /// drawing straight onto the bitmap (<see cref="PagePixels.WritesDirectly"/>): inside
    /// a layer the fill would land in the layer.
    /// </summary>
    public static void MultiplyByClip(SKBitmap mask, SKRectI region, PageCanvas canvas, SKBitmap bitmap) =>
        MultiplyByClip(SkiaBitmapPixelBuffer.GetWritableSpan(mask)[3..], mask.RowBytes, 4, region, canvas, bitmap);

    /// <summary>The same for a plane of one coverage byte per pixel of the region.</summary>
    public static void MultiplyByClip(byte[] plane, SKRectI region, PageCanvas canvas, SKBitmap bitmap) =>
        MultiplyByClip(plane, region.Width, 1, region, canvas, bitmap);

    private static void MultiplyByClip(
        Span<byte> coverage, int coverageRowBytes, int coverageStep, SKRectI region, PageCanvas canvas, SKBitmap bitmap)
    {
        canvas.Flush();
        var bitmapRowBytes = bitmap.RowBytes;
        var rowBytes = region.Width * 4;
        var saved = new byte[rowBytes * region.Height];
        var pixels = SkiaBitmapPixelBuffer.GetWritableSpan(bitmap);
        for (var y = region.Top; y < region.Bottom; y++)
        {
            var row = pixels.Slice((y * bitmapRowBytes) + (region.Left * 4), rowBytes);
            row.CopyTo(saved.AsSpan((y - region.Top) * rowBytes));
            row.Clear();
        }

        canvas.Save();
        canvas.SetMatrix(SKMatrix.Identity);
        using (var white = new SKPaint { Color = SKColors.White, BlendMode = SKBlendMode.Src })
            canvas.DrawRect(new SKRect(region.Left, region.Top, region.Right, region.Bottom), white);
        canvas.Restore();
        canvas.Flush();

        for (var y = region.Top; y < region.Bottom; y++)
        {
            var row = pixels.Slice((y * bitmapRowBytes) + (region.Left * 4), rowBytes);
            var coverageRow = coverage[((y - region.Top) * coverageRowBytes)..];
            for (var x = 0; x < region.Width; x++)
            {
                ref var value = ref coverageRow[x * coverageStep];
                value = PremulPixels.PremulChannel(value, row[(x * 4) + 3]);
            }

            saved.AsSpan((y - region.Top) * rowBytes, rowBytes).CopyTo(row);
        }
    }

    /// <summary>A bitmap of at least this size, the last one when it is large enough.</summary>
    internal SKBitmap GetMask(int width, int height)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);

        var existing = _mask;
        if (existing != null && existing.Width >= width && existing.Height >= height)
            return existing;

        var newWidth = Math.Max(width, existing?.Width ?? 0);
        var newHeight = Math.Max(height, existing?.Height ?? 0);
        existing?.Dispose();
        _mask = new SKBitmap(newWidth, newHeight, SKColorType.Rgba8888, SKAlphaType.Premul);
        return _mask;
    }

    public void Dispose()
    {
        _mask?.Dispose();
        _mask = null;
        _disposed = true;
    }
}
