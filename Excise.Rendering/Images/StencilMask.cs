using Excise.Core.Document;
using Excise.Objects.ColorSpaces;
using Excise.Objects.Primitives;
using Excise.Rendering.Images.Decoding;
using Excise.Rendering.Skia;
using SkiaSharp;
using static Excise.Rendering.Images.ImageSizes;

namespace Excise.Rendering.Images;

/// <summary>
/// Turns the one-bit samples of a stencil (<c>/ImageMask</c>) or an explicit <c>/Mask</c> into pixels.
/// </summary>
internal static class StencilMask
{
    /// <summary>
    /// #2651: a large stencil whose data holds under half of the stated samples, the line drawn for
    /// images below (#878). A small one is still drawn: it costs little, and some real files cut a
    /// mask's blank end off.
    /// </summary>
    internal static bool IsMostlyMissingStencil(byte[] data, int width, int height)
        => (long)width * height > 16L * 1024 * 1024
           && data.LongLength * 2 < ((long)width + 7) / 8 * height;

    /// <summary>
    /// A stencil mask drawn smaller than its samples, averaged at decode to its
    /// device size (#2228) like every other raw image. Each device pixel's alpha
    /// is the fraction of its footprint that paints, so scanned text keeps its
    /// thin strokes. It also keeps the memory bound: the full-size RGBA bitmap a
    /// 100 Mpx scan would need, and the mip chain Skia would build to reduce it,
    /// are never made. The mask is read as 1-bit DeviceGray whose non-painting
    /// sample is colour-keyed out, then the coverage is filled with the current
    /// colour and alpha. Null when the draw is not a reduction, or when /Decode
    /// makes both or neither sample paint; the full-size path handles those.
    /// </summary>
    internal static SKBitmap? TryCreateReducedImageMaskBitmap(
        byte[] data,
        int width,
        int height,
        PdfDocument document, PdfStream stream,
        ImageDecodeTarget target,
        CancellationToken cancellationToken)
    {
        if (width <= 0 || height <= 0)
            return null;
        var (targetWidth, targetHeight) = (target.DeviceWidth, target.DeviceHeight);
        if (targetWidth >= width && targetHeight >= height)
            return null;
        var paintBits = ResolveImageMaskPaintBits(document, stream);
        if (paintBits.PaintWhenZero == paintBits.PaintWhenOne)
            return null;
        var clearBit = paintBits.PaintWhenZero ? 1 : 0;

        var coverage = RawSampleImageDecoder.Decode(new RawSampleImageDecodeRequest(
            WithMissingRowsClear(data, ((width + 7L) / 8) * height, clearBit), width, height, 1, PdfColorSpace.DeviceGray, 1, null, [clearBit, clearBit],
            cancellationToken, targetWidth, targetHeight));
        if (coverage == null)
            return null;

        // Premultiplied fill colour scaled by each pixel's coverage alpha.
        var fill = target.FillColor;
        var fillAlpha = Math.Clamp(target.FillAlpha, 0, 1);
        var pixels = SkiaBitmapPixelBuffer.GetWritableSpan(coverage);
        for (var i = 0; i + 3 < pixels.Length; i += 4)
        {
            var a = pixels[i + 3] * fillAlpha;
            pixels[i] = (byte)Math.Round(fill.Red * a / 255.0);
            pixels[i + 1] = (byte)Math.Round(fill.Green * a / 255.0);
            pixels[i + 2] = (byte)Math.Round(fill.Blue * a / 255.0);
            pixels[i + 3] = (byte)Math.Round(a);
        }

        coverage.NotifyPixelsChanged();
        return coverage;
    }

    /// <summary>
    /// The samples with what the data lacks added as <paramref name="clearBit"/>. Painted, the rest of a damaged
    /// scan would be a solid block, which looks like a redaction.
    /// </summary>
    private static byte[] WithMissingRowsClear(byte[] data, long length, int clearBit)
    {
        if (clearBit == 0 || data.LongLength >= length || length > Array.MaxLength)
            return data;
        var whole = new byte[length];
        data.CopyTo(whole, 0);
        whole.AsSpan(data.Length).Fill(0xFF);
        return whole;
    }

    internal static SKBitmap? CreateImageMaskBitmapFromPackedBits(
        byte[] data,
        int width,
        int height,
        PdfDocument document, PdfStream stream,
        ImageDecodeTarget target)
    {
        if (width <= 0 || height <= 0)
            return null;

        return PaintedPixels(data, width, height, document, stream,
            target.FillColor.WithAlpha((byte)Math.Clamp(target.FillAlpha * 255, 0, 255)), new SKColor(0, 0, 0, 0));
    }

    internal static SKBitmap? CreateImageMaskStencilBitmap(
        byte[] data,
        int width,
        int height,
        PdfDocument document, PdfStream stream)
    {
        if (width <= 0 || height <= 0 || IsMostlyMissingStencil(data, width, height))
            return null;

        return PaintedPixels(data, width, height, document, stream, SKColors.White, SKColors.White.WithAlpha(0));
    }

    /// <summary>A pixel per sample: <paramref name="painted"/> where the stencil paints, else <paramref name="unpainted"/>.</summary>
    private static SKBitmap? PaintedPixels(
        byte[] data, int width, int height, PdfDocument document, PdfStream stream, SKColor painted, SKColor unpainted)
    {
        var pixels = new byte[width * height * 4];
        var paintBits = ResolveImageMaskPaintBits(document, stream);
        var rowBytes = (width + 7) / 8;
        var dst = 0;

        for (int y = 0; y < height; y++)
        {
            var rowOffset = y * rowBytes;
            for (int x = 0; x < width; x++)
            {
                var byteIndex = rowOffset + (x >> 3);
                // What the data lacks isn't painted (WithMissingRowsClear).
                var paints = byteIndex < data.Length && paintBits.Paints((data[byteIndex] >> (7 - (x & 7))) & 1);
                var color = paints ? painted : unpainted;

                pixels[dst++] = color.Red;
                pixels[dst++] = color.Green;
                pixels[dst++] = color.Blue;
                pixels[dst++] = color.Alpha;
            }
        }

        return SkiaBitmapPixelBuffer.CreateFromRgbaBytes(width, height, pixels);
    }

    internal static SKBitmap? CreateExplicitImageMaskBitmap(
        PdfDocument document, PdfStream stream,
        int width,
        int height)
    {
        if (width <= 0 || height <= 0)
            return null;

        var bitsPerComponent = stream.ResolveInt(document, "BitsPerComponent", 1);
        if (bitsPerComponent != 1)
            return null;

        var data = stream.DecodedDataOrEmpty;
        if (data.Length == 0 || IsMostlyMissingStencil(data, width, height))
            return null;

        var pixels = new byte[width * height * 4];
        var dst = 0;
        // Without the required /ImageMask true it is a picture, whose white shows the image, as in a soft
        // mask. MuPDF, PDFium, Poppler and pdf.js read it so.
        var isStencil = stream.ResolveBool(document, "ImageMask");

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                var bit = ReadOneBitImageSample(data, width, x, y);
                // Explicit image /Mask streams use the same decoded stencil
                // convention to decide which source-image pixels remain
                // visible, but the result becomes alpha instead of current
                // fill color.
                var opaque = DecodeImageMaskBit(document, stream, bit) == isStencil;
                var alpha = opaque ? (byte)255 : (byte)0;

                pixels[dst++] = 255;
                pixels[dst++] = 255;
                pixels[dst++] = 255;
                pixels[dst++] = alpha;
            }
        }

        return SkiaBitmapPixelBuffer.CreateFromRgbaBytes(width, height, pixels);
    }

    internal static SKBitmap? CreateDeviceSpaceAreaResampledStencil(
        SKBitmap source,
        SKRect dest,
        SKMatrix deviceFromLocal,
        int deviceLeft,
        int deviceTop,
        int destWidth,
        int destHeight)
    {
        if (destWidth <= 0 || destHeight <= 0)
            return null;

        var pixels = new byte[destWidth * destHeight * 4];
        var sourceScaleX = source.Width / (double)dest.Width;
        var sourceScaleY = source.Height / (double)dest.Height;
        var localPixelWidth = Math.Abs(1.0 / deviceFromLocal.ScaleX);
        var localPixelHeight = Math.Abs(1.0 / deviceFromLocal.ScaleY);
        var localPixelArea = localPixelWidth * localPixelHeight;
        var dst = 0;

        for (var y = 0; y < destHeight; y++)
        {
            var localY0 = (deviceTop + y - deviceFromLocal.TransY) / deviceFromLocal.ScaleY;
            var localY1 = (deviceTop + y + 1 - deviceFromLocal.TransY) / deviceFromLocal.ScaleY;
            var localTop = Math.Min(localY0, localY1);
            var localBottom = Math.Max(localY0, localY1);
            var clippedTop = Math.Max(dest.Top, localTop);
            var clippedBottom = Math.Min(dest.Bottom, localBottom);

            for (var x = 0; x < destWidth; x++)
            {
                var localX0 = (deviceLeft + x - deviceFromLocal.TransX) / deviceFromLocal.ScaleX;
                var localX1 = (deviceLeft + x + 1 - deviceFromLocal.TransX) / deviceFromLocal.ScaleX;
                var localLeft = Math.Min(localX0, localX1);
                var localRight = Math.Max(localX0, localX1);
                var clippedLeft = Math.Max(dest.Left, localLeft);
                var clippedRight = Math.Min(dest.Right, localRight);

                byte alpha = 0;
                if (clippedRight > clippedLeft && clippedBottom > clippedTop)
                {
                    var sourceLeft = (clippedLeft - dest.Left) * sourceScaleX;
                    var sourceRight = (clippedRight - dest.Left) * sourceScaleX;
                    // PDF image space maps the first image sample row to the
                    // top of the unit-square image area. Normal image drawing
                    // applies this as a Y flip; the device-space stencil path
                    // must do the same while sampling coverage directly.
                    var sourceTop = (dest.Bottom - clippedBottom) * sourceScaleY;
                    var sourceBottom = (dest.Bottom - clippedTop) * sourceScaleY;
                    var averageAlpha = AverageAlphaOverSourceRect(
                        source,
                        sourceLeft,
                        sourceTop,
                        sourceRight,
                        sourceBottom);
                    var coveredLocalArea = (clippedRight - clippedLeft) * (clippedBottom - clippedTop);
                    var devicePixelCoverage = localPixelArea > 0
                        ? Math.Clamp(coveredLocalArea / localPixelArea, 0, 1)
                        : 0;
                    alpha = (byte)Math.Clamp(
                        (int)Math.Round(averageAlpha * devicePixelCoverage),
                        0,
                        255);
                }

                // The bitmap is declared premultiplied, so partial stencil
                // pixels must use premultiplied white rather than RGB 255.
                pixels[dst++] = alpha;
                pixels[dst++] = alpha;
                pixels[dst++] = alpha;
                pixels[dst++] = alpha;
            }
        }

        return SkiaBitmapPixelBuffer.CreateFromRgbaBytes(destWidth, destHeight, pixels);
    }

    private static double AverageAlphaOverSourceRect(
        SKBitmap source,
        double left,
        double top,
        double right,
        double bottom)
    {
        left = Math.Clamp(left, 0, source.Width);
        right = Math.Clamp(right, 0, source.Width);
        top = Math.Clamp(top, 0, source.Height);
        bottom = Math.Clamp(bottom, 0, source.Height);
        if (right <= left || bottom <= top)
            return 0;

        var firstSourceX = Math.Max(0, (int)Math.Floor(left));
        var lastSourceX = Math.Min(source.Width - 1, (int)Math.Ceiling(right) - 1);
        var firstSourceY = Math.Max(0, (int)Math.Floor(top));
        var lastSourceY = Math.Min(source.Height - 1, (int)Math.Ceiling(bottom) - 1);
        var weightedAlpha = 0.0;
        var coveredArea = 0.0;

        for (var sy = firstSourceY; sy <= lastSourceY; sy++)
        {
            var yCoverage = Math.Min(sy + 1, bottom) - Math.Max(sy, top);
            if (yCoverage <= 0)
                continue;

            for (var sx = firstSourceX; sx <= lastSourceX; sx++)
            {
                var xCoverage = Math.Min(sx + 1, right) - Math.Max(sx, left);
                if (xCoverage <= 0)
                    continue;

                var area = xCoverage * yCoverage;
                weightedAlpha += source.GetPixel(sx, sy).Alpha * area;
                coveredArea += area;
            }
        }

        return coveredArea > 0 ? weightedAlpha / coveredArea : 0;
    }

    private static bool DecodeImageMaskBit(PdfDocument document, PdfStream stream, int bit)
    {
        var decode = stream.ResolveArray(document, "Decode");
        var d0 = decode?.Count >= 1 ? decode.NumberAt(0, document) : 0.0;
        // Only [0 1] and [1 0] are allowed, so a lone number tells the other, as in Poppler and pdf.js.
        var d1 = decode?.Count >= 2 ? decode.NumberAt(1, document, 1) : 1 - d0;
        // Image masks are stencils: decoded 0 paints with the current color,
        // decoded 1 is transparent. /Decode [1 0] reverses the source-bit
        // polarity while preserving that decoded-value convention.
        return (bit == 0 ? d0 : d1) < 0.5;
    }

    /// <summary>
    /// Which source bits of a stencil mask paint. ISO 32000-2 §8.9.6.2: the
    /// filters' output samples go through /Decode (default [0 1]) and a decoded
    /// 0 paints. Nothing else takes part: /BlackIs1 (§7.4.6) only chooses which
    /// bit the CCITT FILTER writes for a black run, and CcittFaxFilterDecoder has
    /// already applied it, so reading it again here inverted every
    /// /BlackIs1 true mask without a /Decode (#2240). JBIG2Decode output is
    /// already 0 = black at the filter boundary (Jbig2Decoder), so it needs no
    /// case either. mutool, Ghostscript and pdftocairo agree on all nine
    /// /BlackIs1 x /Decode combinations (ImageMaskPolarityTests).
    /// </summary>
    private static ImageMaskPaintBits ResolveImageMaskPaintBits(PdfDocument document, PdfStream stream)
        => new(DecodeImageMaskBit(document, stream, 0), DecodeImageMaskBit(document, stream, 1));

    private readonly record struct ImageMaskPaintBits(bool PaintWhenZero, bool PaintWhenOne)
    {
        public bool Paints(int bit) => bit == 0 ? PaintWhenZero : PaintWhenOne;
    }

    internal static int ReadOneBitImageSample(byte[] data, int width, int x, int y)
    {
        var rowStrideBits = ((width + 7) / 8) * 8;
        var bitIndex = (long)y * rowStrideBits + x;
        var byteIndex = bitIndex / 8;
        if (byteIndex < 0 || byteIndex >= data.LongLength)
            return 0;

        var bitInByte = 7 - (int)(bitIndex % 8);
        return (data[byteIndex] >> bitInByte) & 1;
    }
}
