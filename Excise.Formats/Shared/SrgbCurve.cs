namespace Excise.Formats.Shared;

/// <summary>How sRGB stores amounts of light (IEC 61966-2-1). Both sides run from 0 to 1.</summary>
internal static class SrgbCurve
{
    public static double FromLight(double light)
    {
        light = Math.Clamp(light, 0, 1);
        return light <= 0.0031308 ? light * 12.92 : 1.055 * Math.Pow(light, 1 / 2.4) - 0.055;
    }

    public static double ToLight(double stored) => stored <= 0.04045 ? stored / 12.92 : Math.Pow((stored + 0.055) / 1.055, 2.4);
}
