using Excise.Objects.ColorSpaces;
using SkiaSharp;

namespace Excise.Rendering.Skia;

/// <summary>The device colors of PDF (ISO 32000-2 §8.6.4) as Skia's.</summary>
internal static class SkiaColors
{
    internal static SKColor GrayToColor(double gray)
    {
        var g = (byte)Math.Clamp(gray * 255, 0, 255);
        return new SKColor(g, g, g);
    }

    internal static SKColor RgbToColor(double r, double g, double b)
    {
        return new SKColor(
            (byte)Math.Clamp(r * 255, 0, 255),
            (byte)Math.Clamp(g * 255, 0, 255),
            (byte)Math.Clamp(b * 255, 0, 255));
    }

    internal static SKColor CmykToColor(double c, double m, double y, double k)
    {
        var (r, g, b) = PdfColorSpace.ConvertDeviceCmykToRgb(c, m, y, k);
        return RgbToColor(r, g, b);
    }
}
