namespace Excise.Rendering.Transparency;

/// <summary>The bytes of a premultiplied Rgba8888 bitmap, read and written as Skia would.</summary>
internal static class PremulPixels
{
    /// <summary>
    /// Premultiplies one channel exactly as Skia's SetPixel/erase does for a
    /// premul bitmap: round(value * alpha / 255) via the SkMulDiv255Round
    /// integer identity. Internal so DeviceCmykBlendPixelContractTests can pin
    /// the equivalence against SKBitmap.SetPixel exhaustively.
    /// </summary>
    internal static byte PremulChannel(byte value, byte alpha)
    {
        var prod = (alpha * value) + 128;
        return (byte)((prod + (prod >> 8)) >> 8);
    }

    /// <summary>
    /// Byte-exact replacement for SKBitmap.SetPixel on a premultiplied
    /// Rgba8888 bitmap with no color space (see
    /// DeviceCmykBlendPixelContractTests for the exhaustive equivalence pin).
    /// </summary>
    internal static void Write(Span<byte> pixels, int offset, byte r, byte g, byte b, byte a)
    {
        pixels[offset] = PremulChannel(r, a);
        pixels[offset + 1] = PremulChannel(g, a);
        pixels[offset + 2] = PremulChannel(b, a);
        pixels[offset + 3] = a;
    }

    /// <summary>
    /// Recovers a straight (unpremultiplied) channel value from this
    /// bitmap's raw premultiplied byte, matching what <c>SKBitmap.GetPixel</c>
    /// would return closely enough for <see cref="PagePixels"/>'s
    /// approximate skip-threshold comparison (see its page sync and
    /// SyncDeviceCmykBackdropFromRootBitmapPixelContractTests for the measured
    /// agreement). Internal so that test can pin the measurement.
    /// </summary>
    internal static byte Unpremultiply(byte raw, byte alpha)
    {
        if (alpha == 0)
            return 0;
        return (byte)Math.Clamp((raw * 255 + (alpha / 2)) / alpha, 0, 255);
    }

    internal static byte ToByte(double value)
        => (byte)Math.Clamp(Math.Round(Math.Clamp(value, 0, 1) * 255), 0, 255);
}
