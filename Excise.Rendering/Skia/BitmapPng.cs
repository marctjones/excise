using System;
using System.IO;
using Excise.Objects.Pictures;
using SkiaSharp;

namespace Excise.Rendering.Skia;

/// <summary>Writes a Skia bitmap as a PNG file, without Skia's encoder.</summary>
internal static class BitmapPng
{
    public static byte[] ToArray(SKBitmap bitmap)
    {
        using var file = new MemoryStream();
        Write(bitmap, file);
        return file.ToArray();
    }

    /// <exception cref="InvalidOperationException">The bitmap has no pixels.</exception>
    public static void Write(SKBitmap bitmap, Stream output)
    {
        if (bitmap.ColorType is not (SKColorType.Rgba8888 or SKColorType.Bgra8888))
        {
            using var copy = bitmap.Copy(SKColorType.Rgba8888) ?? throw new InvalidOperationException("The bitmap can't be read.");
            Write(copy, output);
            return;
        }
        using var pixels = bitmap.PeekPixels() ?? throw new InvalidOperationException("The bitmap has no pixels.");
        var isBgra = bitmap.ColorType == SKColorType.Bgra8888;
        var isPremultiplied = bitmap.AlphaType == SKAlphaType.Premul;
        var isOpaque = bitmap.AlphaType == SKAlphaType.Opaque || IsOpaque(pixels);
        PngWriter.Write(output, bitmap.Width, bitmap.Height, !isOpaque, (y, row) =>
        {
            var from = Row(pixels, y);
            if (isOpaque)
                CopyOpaque(from, row, isBgra);
            else
                Copy(from, row, isBgra, isPremultiplied);
        });
    }

    private static ReadOnlySpan<byte> Row(SKPixmap pixels, int y) =>
        pixels.GetPixelSpan().Slice(y * pixels.RowBytes, pixels.Width * 4);

    private static bool IsOpaque(SKPixmap pixels)
    {
        for (var y = 0; y < pixels.Height; y++)
        {
            var row = Row(pixels, y);
            for (var i = 3; i < row.Length; i += 4)
            {
                if (row[i] != 255)
                    return false;
            }
        }
        return true;
    }

    private static void CopyOpaque(ReadOnlySpan<byte> from, Span<byte> to, bool isBgra)
    {
        int red = isBgra ? 2 : 0, blue = 2 - red;
        for (int i = 0, o = 0; i + 3 < from.Length && o + 2 < to.Length; i += 4, o += 3)
            (to[o], to[o + 1], to[o + 2]) = (from[i + red], from[i + 1], from[i + blue]);
    }

    /// <summary>A PNG stores colours that aren't multiplied by their opacity, and Skia mostly keeps them multiplied.</summary>
    private static void Copy(ReadOnlySpan<byte> from, Span<byte> to, bool isBgra, bool isPremultiplied)
    {
        int red = isBgra ? 2 : 0, blue = 2 - red;
        for (var i = 0; i + 3 < from.Length; i += 4)
        {
            var a = from[i + 3];
            var isPlain = !isPremultiplied || a is 0 or 255;
            // In the same steps as Skia, so that the last bit is the same too.
            var inverse = isPlain ? 0 : 1f / (a * (1 / 255f));
            byte Straight(byte value) => isPlain ? value : (byte)Math.Min(255, value * (1 / 255f) * inverse * 255f + 0.5f);
            (to[i], to[i + 1], to[i + 2], to[i + 3]) = (Straight(from[i + red]), Straight(from[i + 1]), Straight(from[i + blue]), a);
        }
    }
}
