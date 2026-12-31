using Excise.Rendering.Canvas;
using System.Runtime.InteropServices;
using Excise.Rendering.Images;
using Excise.Rendering.Skia;
using SkiaSharp;
using static Excise.Rendering.Skia.PremulPixels;

namespace Excise.Rendering.Transparency;

/// <summary>
/// Overprint on a page that keeps no CMYK copy of its colors, where the inks underneath have to be
/// estimated from the bitmap's RGB, and the spot inks painted on it remembered (#634, #2271).
/// </summary>
internal sealed class RgbPageOverprint(
    PageCanvas canvas, PagePixels pixels, CmykConverter colors, ImagePainter images)
{
    private SpotInkPlane? _spots;

    /// <summary>
    /// Paints a path whose zero components leave the inks underneath as they are. The
    /// backdrop's colorants are estimated by inverting the DeviceCMYK→RGB preview
    /// conversion. The estimate is exact whenever the backdrop pixel was
    /// itself painted from DeviceCMYK with some component zero (the common
    /// prepress overprint pairing); for mixed backdrops the residual error is
    /// bounded by the black-generation ambiguity of the round trip. A real
    /// colour-managed CMYK page buffer is the remaining #634 work.
    /// </summary>
    public void PaintPath(SKPath path, DeviceCmykColor source, float alpha, StrokeSettings? stroke)
    {
        var bitmap = pixels.Bitmap!;
        var matrix = canvas.TotalMatrix;
        var region = pixels.WithinClip(pixels.PixelsAround(PathCoverage.DeviceBounds(path, matrix, stroke)));
        if (PagePixels.HasNoPixels(region))
            return;

        var mask = pixels.Coverage.Rasterize(path, matrix, region, stroke);
        canvas.Flush();
        var maskRowBytes = mask.RowBytes;
        var maskPixels = mask.GetPixelSpan();
        var rowBytes = bitmap.RowBytes;
        var bytes = pixels.Bytes;

        // #2273: a clip that is not a pixel rectangle is Skia's to apply, so the ink
        // goes to a bitmap drawn through the canvas instead of straight to the page.
        using var clippedInk = canvas.IsClipRect
            ? null
            : new SKBitmap(region.Width, region.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        clippedInk?.Erase(SKColors.Transparent);
        var inkPixels = clippedInk == null ? default : SkiaBitmapPixelBuffer.GetWritableSpan(clippedInk);
        for (var y = region.Top; y < region.Bottom; y++)
        {
            for (var x = region.Left; x < region.Right; x++)
            {
                var maskAlpha = maskPixels[((y - region.Top) * maskRowBytes) + ((x - region.Left) * 4) + 3];
                var effectiveAlpha = Math.Clamp(alpha * (maskAlpha / 255.0), 0, 1);
                if (effectiveAlpha <= 0)
                    continue;

                var offset = (y * rowBytes) + (x * 4);
                var (r, g, b) = colors.ToRgb(
                    CmykBlending.MergeOverprintZeroComponents(pixels.EstimateInk(bytes, offset), source));
                if (clippedInk != null)
                {
                    Write(
                        inkPixels,
                        ((y - region.Top) * clippedInk.RowBytes) + ((x - region.Left) * 4),
                        ToByte(r),
                        ToByte(g),
                        ToByte(b),
                        ToByte(effectiveAlpha));
                    continue;
                }

                var outAlpha = effectiveAlpha + (bytes[offset + 3] / 255.0 * (1 - effectiveAlpha));
                if (outAlpha <= 1e-9)
                    continue;

                // Source-over in unpremultiplied space; the destination's
                // premultiplied channels already carry its alpha.
                var outR = ((r * effectiveAlpha) + (bytes[offset] / 255.0 * (1 - effectiveAlpha))) / outAlpha;
                var outG = ((g * effectiveAlpha) + (bytes[offset + 1] / 255.0 * (1 - effectiveAlpha))) / outAlpha;
                var outB = ((b * effectiveAlpha) + (bytes[offset + 2] / 255.0 * (1 - effectiveAlpha))) / outAlpha;
                Write(bytes, offset, ToByte(outR), ToByte(outG), ToByte(outB), ToByte(outAlpha));
            }
        }

        if (clippedInk == null)
        {
            bitmap.NotifyPixelsChanged();
            return;
        }

        clippedInk.NotifyPixelsChanged();
        canvas.Save();
        canvas.SetMatrix(SKMatrix.Identity);
        images.DrawBitmapShared(clippedInk, SKRect.Create(region.Left, region.Top, region.Width, region.Height));
        canvas.Restore();
    }

    #region Spot inks

    /// <summary>A paint that records a spot ink, or paints process inks over a recorded one.</summary>
    internal sealed class SpotPaint
    {
        public required SKRectI Region { get; init; }
        public required SKMatrix Matrix { get; init; }
        public required StrokeSettings? Stroke { get; init; }

        /// <summary>Record: the paint's process share. Recompose: its process colour.</summary>
        public required DeviceCmykColor Process { get; init; }

        // Record: the spot share, and the pixel the paint draws at full coverage.
        public DeviceCmykColor Spot { get; init; }
        public uint ExpectedPixel { get; init; }

        // Recompose: which process colourants the paint marks, and the valid records under
        // it, read before it drew. Null for a paint that records.
        public List<(int X, int Y, uint Before, DeviceCmykColor Process, DeviceCmykColor Spot)>? Records { get; init; }
        public bool[] Marked { get; init; } = [];
        public float Alpha { get; init; } = 1;
    }

    /// <summary>The page's pixels can be read, and in the order the records are stamped with.</summary>
    public bool CanKeepSpots => pixels.Bitmap?.ColorType == SKColorType.Rgba8888;

    public bool HasSpots => _spots != null;

    /// <summary>Takes on a paint in a space that names a spot ink. Null when it can mark no pixel.</summary>
    public SpotPaint? BeginRecording(
        SKPath path, StrokeSettings? stroke, DeviceCmykColor process, DeviceCmykColor spot, SKColor shown)
    {
        var matrix = canvas.TotalMatrix;
        var region = pixels.PixelsAround(PathCoverage.DeviceBounds(path, matrix, stroke));
        return PagePixels.HasNoPixels(region)
            ? null
            : new SpotPaint
            {
                Region = region,
                Matrix = matrix,
                Stroke = stroke,
                Process = process,
                Spot = spot,
                ExpectedPixel = MemoryMarshal.Read<uint>([shown.Red, shown.Green, shown.Blue, 255]),
            };
    }

    /// <summary>Takes on an overprinting paint in process inks. Null when no spot ink lies under it.</summary>
    public SpotPaint? BeginOverSpots(
        SKPath path, StrokeSettings? stroke, DeviceCmykColor process, bool[] marked, float alpha)
    {
        var matrix = canvas.TotalMatrix;
        var region = pixels.PixelsAround(PathCoverage.DeviceBounds(path, matrix, stroke));
        if (_spots?.AnyTileIn(region.Left, region.Top, region.Right, region.Bottom) != true)
            return null;

        canvas.Flush();
        var bytes = pixels.Bytes;
        var rowBytes = pixels.Bitmap!.RowBytes;
        var records = new List<(int, int, uint, DeviceCmykColor, DeviceCmykColor)>();
        for (var y = region.Top; y < region.Bottom; y++)
        {
            for (var x = region.Left; x < region.Right; x++)
            {
                var before = MemoryMarshal.Read<uint>(bytes[((y * rowBytes) + (x * 4))..]);
                if (_spots.TryGet(x, y, before, out var recorded, out var spot))
                    records.Add((x, y, before, recorded, spot));
            }
        }

        return records.Count == 0
            ? null
            : new SpotPaint
            {
                Region = region,
                Matrix = matrix,
                Stroke = stroke,
                Process = process,
                Records = records,
                Marked = marked,
                Alpha = alpha,
            };
    }

    /// <summary>Completes a paint that one of the Begin methods took on, once it has been drawn.</summary>
    public void End(SKPath path, SpotPaint? paint)
    {
        if (paint == null)
            return;

        canvas.Flush();
        var mask = pixels.Coverage.Rasterize(path, paint.Matrix, paint.Region, paint.Stroke);
        if (paint.Records == null)
            Record(paint, mask);
        else
            Recompose(paint, paint.Records, mask);
    }

    private void Record(SpotPaint paint, SKBitmap mask)
    {
        var bitmap = pixels.Bitmap!;
        var bytes = pixels.Bytes;
        var maskPixels = mask.GetPixelSpan();
        var region = paint.Region;
        _spots ??= new SpotInkPlane(bitmap.Width, bitmap.Height);
        for (var y = region.Top; y < region.Bottom; y++)
        {
            for (var x = region.Left; x < region.Right; x++)
            {
                if (maskPixels[((y - region.Top) * mask.RowBytes) + ((x - region.Left) * 4) + 3] != 255)
                    continue;

                // The pixel holds exactly the paint's colour only where the paint
                // reached it: a clipped-out pixel is not recorded.
                var current = MemoryMarshal.Read<uint>(bytes[((y * bitmap.RowBytes) + (x * 4))..]);
                if (current == paint.ExpectedPixel)
                    _spots.Set(x, y, current, paint.Process, paint.Spot);
            }
        }
    }

    private void Recompose(
        SpotPaint paint, List<(int X, int Y, uint Before, DeviceCmykColor Process, DeviceCmykColor Spot)> records, SKBitmap mask)
    {
        var bitmap = pixels.Bitmap!;
        var bytes = pixels.Bytes;
        var maskPixels = mask.GetPixelSpan();
        var changed = false;
        foreach (var (x, y, before, recordedProcess, spot) in records)
        {
            var offset = (y * bitmap.RowBytes) + (x * 4);
            if (MemoryMarshal.Read<uint>(bytes[offset..]) == before)
                continue; // the paint did not reach this pixel (clip, or outside the shape)

            var coverage = maskPixels[((y - paint.Region.Top) * mask.RowBytes) + ((x - paint.Region.Left) * 4) + 3] / 255.0;
            var effective = Math.Clamp(paint.Alpha * coverage, 0, 1);
            if (effective <= 0)
            {
                _spots!.Clear(x, y);
                continue;
            }

            var process = new DeviceCmykColor(
                paint.Marked[0] ? paint.Process.C : recordedProcess.C,
                paint.Marked[1] ? paint.Process.M : recordedProcess.M,
                paint.Marked[2] ? paint.Process.Y : recordedProcess.Y,
                paint.Marked[3] ? paint.Process.K : recordedProcess.K);

            // A record's stamp is opaque, so its bytes are the unpremultiplied colour.
            var br = (before & 0xFF) / 255.0;
            var bg = ((before >> 8) & 0xFF) / 255.0;
            var bb = ((before >> 16) & 0xFF) / 255.0;

            // Unchanged process colourants leave the pixel exactly as it was: the
            // overprint is invisible there (GWG030's X). Converting the same colour
            // again could differ from the original paint's conversion by a level.
            var (r, g, b) = SpotInkPlane.Quantise(process) == recordedProcess
                ? (br, bg, bb)
                : colors.ToRgb(CmykBlending.CombineInks(process, spot));

            r = (r * effective) + (br * (1 - effective));
            g = (g * effective) + (bg * (1 - effective));
            b = (b * effective) + (bb * (1 - effective));
            Write(bytes, offset, ToByte(r), ToByte(g), ToByte(b), 255);
            changed = true;

            if (effective >= 1)
                _spots!.Set(x, y, MemoryMarshal.Read<uint>(bytes[offset..]), process, spot);
            else
                _spots!.Clear(x, y);
        }

        if (changed)
            bitmap.NotifyPixelsChanged();
    }

    #endregion
}
