using Excise.Objects;
using Excise.Rendering.Resources;
using Excise.Rendering.Skia;
using SkiaSharp;
using static Excise.Rendering.Images.ImageSizes;

namespace Excise.Rendering.Images;

/// <summary>Puts a mask's alpha onto a picture's pixels.</summary>
internal static class SoftMaskedImage
{
    /// <param name="matte">#2268: the soft mask's <c>/Matte</c> colour as RGB. The
    /// image samples were preblended with it (§11.6.5.3), so each pixel is
    /// un-premultiplied, <c>c = m + (c' − m)/α</c>, with α the mask value. This runs
    /// after the image's colour conversion: exact for DeviceRGB and DeviceGray, an
    /// approximation for a non-linear space such as DeviceCMYK.</param>
    internal static SKBitmap? CreateSoftMaskedImageBitmap(
        SKBitmap source, SoftMaskAlpha mask, (byte R, byte G, byte B)? matte = null)
    {
        if (source.Width <= 0 || source.Height <= 0 || mask.Width <= 0 || mask.Height <= 0)
            return null;

        // Compose at the finer of the two grids on each axis. §8.9.5 maps the
        // image and its /SMask onto the unit square independently, at their
        // own resolutions; composing at the mask's grid alone resampled a
        // 64x64 image to the 2x2 grid of its mask (Isartor 6-4-t01-fail-b,
        // #2172). Where the mask grid is at least as fine, this is the mask
        // grid exactly as before (MapTargetToSource(x, n, n) == x).
        var width = Math.Max(mask.Width, source.Width);
        var height = Math.Max(mask.Height, source.Height);
        var result = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        try
        {
            var pixels = SkiaBitmapPixelBuffer.GetWritableSpan(result);
            var sourcePixels = source.GetPixelSpan();
            if (sourcePixels.IsEmpty || pixels.IsEmpty)
            {
                result.Dispose();
                return null;
            }

            var dst = 0;
            var sourceInfo = source.Info;
            var sourceRowBytes = source.RowBytes;
            // #2357: the column maps are the same for every row.
            var sourceColumns = CreateTargetToSourceMap(width, sourceInfo.Width);
            var maskColumns = CreateTargetToSourceMap(width, mask.Width);
            if (matte == null && TryComposeStraightRgbaWithSoftMask(
                    sourceInfo, sourcePixels, sourceRowBytes, sourceColumns, maskColumns, mask, width, height, pixels))
            {
                return result;
            }

            for (int y = 0; y < height; y++)
            {
                var sourceY = MapTargetToSource(y, height, sourceInfo.Height);
                var sourceRow = sourceY * sourceRowBytes;
                var maskRow = MapTargetToSource(y, height, mask.Height) * mask.Width;
                for (int x = 0; x < width; x++)
                {
                    var sourceX = sourceColumns[x];
                    var sourceColor = ReadStraightImagePixel(source, sourceInfo, sourcePixels, sourceRow, sourceX, sourceY);
                    var maskIndex = maskRow + maskColumns[x];
                    var maskAlpha = maskIndex < mask.Data.Length ? mask.Data[maskIndex] : (byte)0;
                    var alpha = (byte)((sourceColor.Alpha * maskAlpha + 127) / 255);
                    if (matte is { } m && maskAlpha is > 0 and < 255)
                    {
                        pixels[dst++] = Unmatte(sourceColor.Red, m.R, maskAlpha);
                        pixels[dst++] = Unmatte(sourceColor.Green, m.G, maskAlpha);
                        pixels[dst++] = Unmatte(sourceColor.Blue, m.B, maskAlpha);
                    }
                    else
                    {
                        pixels[dst++] = sourceColor.Red;
                        pixels[dst++] = sourceColor.Green;
                        pixels[dst++] = sourceColor.Blue;
                    }

                    pixels[dst++] = alpha;
                }
            }

            return result;
        }
        catch (Exception __ex) when (ExceptionPolicy.IsRecoverable(__ex))
        {
            result.Dispose();
            return null;
        }
    }

    /// <summary>
    /// #2357: <see cref="CreateSoftMaskedImageBitmap"/>'s loop for the codec formats that need
    /// no conversion (RGBA or BGRA, opaque or unpremultiplied) and no <c>/Matte</c>: the same
    /// bytes, without a <see cref="SKColor"/> per pixel. Premultiplied sources take the general
    /// loop, which un-premultiplies.
    /// </summary>
    private static bool TryComposeStraightRgbaWithSoftMask(
        SKImageInfo sourceInfo,
        ReadOnlySpan<byte> sourcePixels,
        int sourceRowBytes,
        int[] sourceColumns,
        int[] maskColumns,
        SoftMaskAlpha mask,
        int width,
        int height,
        Span<byte> pixels)
    {
        if (sourceInfo.ColorType is not (SKColorType.Rgba8888 or SKColorType.Bgra8888) ||
            sourceInfo.AlphaType is not (SKAlphaType.Opaque or SKAlphaType.Unpremul))
        {
            return false;
        }

        var redOffset = sourceInfo.ColorType == SKColorType.Rgba8888 ? 0 : 2;
        var blueOffset = 2 - redOffset;
        var opaque = sourceInfo.AlphaType == SKAlphaType.Opaque;
        var maskData = mask.Data;
        var dst = 0;
        for (var y = 0; y < height; y++)
        {
            var sourceRow = MapTargetToSource(y, height, sourceInfo.Height) * sourceRowBytes;
            var maskRow = MapTargetToSource(y, height, mask.Height) * mask.Width;
            for (var x = 0; x < width; x++)
            {
                var offset = sourceRow + (sourceColumns[x] * 4);
                var maskIndex = maskRow + maskColumns[x];
                var maskAlpha = maskIndex < maskData.Length ? maskData[maskIndex] : 0;
                var sourceAlpha = opaque ? 255 : sourcePixels[offset + 3];
                pixels[dst] = sourcePixels[offset + redOffset];
                pixels[dst + 1] = sourcePixels[offset + 1];
                pixels[dst + 2] = sourcePixels[offset + blueOffset];
                pixels[dst + 3] = (byte)(((sourceAlpha * maskAlpha) + 127) / 255);
                dst += 4;
            }
        }

        return true;
    }

    // #2268: c = m + (c' - m) / alpha, rounded and clamped to a byte.
    private static byte Unmatte(byte preblended, byte matte, byte alpha)
        => (byte)Math.Clamp(
            (int)Math.Round(matte + ((preblended - matte) * 255.0 / alpha)),
            0,
            255);

    // Read the common codec formats directly without SKBitmap.Pixels' whole-image
    // managed copy or per-pixel SKImageInfo/colour-space native references (#1821).
    internal static SKColor ReadStraightImagePixel(
        SKBitmap bitmap, SKImageInfo info, ReadOnlySpan<byte> pixels, int row, int x, int y)
    {
        if (info.ColorType is not (SKColorType.Rgba8888 or SKColorType.Bgra8888))
            return bitmap.GetPixel(x, y);

        var offset = row + x * 4;
        var redOffset = info.ColorType == SKColorType.Rgba8888 ? 0 : 2;
        var alpha = info.AlphaType == SKAlphaType.Opaque ? (byte)255 : pixels[offset + 3];
        var red = pixels[offset + redOffset];
        var green = pixels[offset + 1];
        var blue = pixels[offset + 2 - redOffset];
        if (info.AlphaType == SKAlphaType.Premul && alpha != 255)
        {
            red = PremulPixels.Unpremultiply(red, alpha);
            green = PremulPixels.Unpremultiply(green, alpha);
            blue = PremulPixels.Unpremultiply(blue, alpha);
        }
        return new SKColor(red, green, blue, alpha);
    }

    internal static SKBitmap? CreateImageBitmapWithAlphaMask(SKBitmap source, SKBitmap mask)
    {
        if (source.Width <= 0 || source.Height <= 0 || mask.Width <= 0 || mask.Height <= 0)
            return null;

        var pixels = new byte[checked(source.Width * source.Height * 4)];
        var dst = 0;
        for (var y = 0; y < source.Height; y++)
        {
            var maskY = MapTargetToSource(y, source.Height, mask.Height);
            for (var x = 0; x < source.Width; x++)
            {
                var sourceColor = source.GetPixel(x, y);
                var maskX = MapTargetToSource(x, source.Width, mask.Width);
                var maskAlpha = mask.GetPixel(maskX, maskY).Alpha;
                var alpha = (byte)((sourceColor.Alpha * maskAlpha + 127) / 255);
                pixels[dst++] = sourceColor.Red;
                pixels[dst++] = sourceColor.Green;
                pixels[dst++] = sourceColor.Blue;
                pixels[dst++] = alpha;
            }
        }

        return SkiaBitmapPixelBuffer.CreateFromRgbaBytes(source.Width, source.Height, pixels, SKAlphaType.Unpremul);
    }

    /// <summary>Overwrites the alpha of <paramref name="bitmap"/> with the mask's.</summary>
    internal static void ApplySoftMask(SKBitmap bitmap, SoftMaskAlpha maskData)
    {
        for (int y = 0; y < bitmap.Height; y++)
        {
            var maskY = Math.Clamp((int)((long)y * maskData.Height / bitmap.Height), 0, maskData.Height - 1);
            for (int x = 0; x < bitmap.Width; x++)
            {
                var maskX = Math.Clamp((int)((long)x * maskData.Width / bitmap.Width), 0, maskData.Width - 1);
                var alphaIndex = maskY * maskData.Width + maskX;
                if (alphaIndex >= maskData.Data.Length)
                    continue;

                var color = bitmap.GetPixel(x, y);
                bitmap.SetPixel(x, y, color.WithAlpha(maskData.Data[alphaIndex]));
            }
        }
    }
}
