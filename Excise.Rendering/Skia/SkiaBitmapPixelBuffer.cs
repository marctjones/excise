using System.Runtime.InteropServices;
using Excise.Objects;
using SkiaSharp;

namespace Excise.Rendering.Skia;
internal static class SkiaBitmapPixelBuffer
{
    public static unsafe Span<byte> GetWritableSpan(SKBitmap bitmap)
    {
        var pointer = bitmap.GetPixels();
        return pointer == IntPtr.Zero
            ? Span<byte>.Empty
            : new Span<byte>((void*)pointer, bitmap.RowBytes * bitmap.Height);
    }

    internal static SKBitmap? CreateFromRgbaBytes(
        int width,
        int height,
        byte[] pixels,
        SKAlphaType alphaType = SKAlphaType.Premul)
    {
        var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, alphaType);
        try
        {
            var destination = bitmap.GetPixels();
            if (destination == IntPtr.Zero)
            {
                bitmap.Dispose();
                return null;
            }

            Marshal.Copy(pixels, 0, destination, pixels.Length);
            return bitmap;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            bitmap.Dispose();
            return null;
        }
    }
}
