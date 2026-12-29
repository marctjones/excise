using System.Globalization;
using Excise.Formats.Shared;

namespace Excise.Formats.Xps;

/// <summary>A colour as DeviceRGB, each part from 0 to 1, and its opacity.</summary>
internal readonly record struct XpsColor(double R, double G, double B, double Alpha)
{
    /// <summary>Reads #RGB hex, sc# and ContextColor; null when it is none of them.</summary>
    public static XpsColor? Read(string? text)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text))
            return null;
        if (text.StartsWith("sc#", StringComparison.OrdinalIgnoreCase))
            return FromScRgb(text[3..]);
        if (text[0] == '#')
            return FromHex(text[1..]);
        if (text.StartsWith("ContextColor ", StringComparison.Ordinal))
            return FromContext(text);
        return null;
    }

    private static XpsColor? FromHex(string hex)
    {
        if (hex.Length is not (6 or 8) || !uint.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value))
            return null;
        var alpha = hex.Length == 8 ? value >> 24 : 255;
        return new XpsColor((value >> 16 & 255) / 255.0, (value >> 8 & 255) / 255.0, (value & 255) / 255.0, alpha / 255.0);
    }

    private static XpsColor? FromScRgb(string text)
    {
        var numbers = MarkupNumbers.List(text, 3) is { } rgb ? [1, .. rgb] : MarkupNumbers.List(text, 4);
        return numbers is [var a, var r, var g, var b]
            ? new XpsColor(ToGamma(r), ToGamma(g), ToGamma(b), Math.Clamp(a, 0, 1))
            : null;
    }

    /// <summary>
    /// "ContextColor profile.icc alpha,c1,c2..": a colour in an ICC profile's own space. The profile is not
    /// applied: three channels are read as RGB, four as CMYK and one as gray.
    /// </summary>
    private static XpsColor? FromContext(string text)
    {
        var parts = text.Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var numbers = parts.Skip(2).Select(p => Math.Clamp(MarkupNumbers.Read(p) ?? 0, 0, 1)).ToArray();
        if (numbers.Length < 2)
            return null;
        var (alpha, c) = (numbers[0], numbers[1..]);
        // The markup always has at least three channels and fills the unused ones with 0.
        return c.Length switch
        {
            3 => new XpsColor(c[0], c[1], c[2], alpha),
            4 => new XpsColor((1 - c[0]) * (1 - c[3]), (1 - c[1]) * (1 - c[3]), (1 - c[2]) * (1 - c[3]), alpha),
            1 => new XpsColor(c[0], c[0], c[0], alpha),
            // Inks without a known colour: the more ink, the darker.
            _ => new XpsColor(1 - c.Max(), 1 - c.Max(), 1 - c.Max(), alpha),
        };
    }

    public XpsColor WithOpacity(double opacity) => this with { Alpha = Alpha * opacity };

    /// <summary>Between two colours, mixed as they are or, for scRGB interpolation, as light.</summary>
    public static XpsColor Mix(XpsColor from, XpsColor to, double t, bool linear)
    {
        double Part(double a, double b) => linear
            ? ToGamma(ToLinear(a) + (ToLinear(b) - ToLinear(a)) * t)
            : a + (b - a) * t;
        return new XpsColor(Part(from.R, to.R), Part(from.G, to.G), Part(from.B, to.B), from.Alpha + (to.Alpha - from.Alpha) * t);
    }

    /// <summary>What sRGB stores for an amount of light, both from 0 to 1.</summary>
    internal static double ToGamma(double linear)
    {
        linear = Math.Clamp(linear, 0, 1);
        return linear <= 0.0031308 ? linear * 12.92 : 1.055 * Math.Pow(linear, 1 / 2.4) - 0.055;
    }

    private static double ToLinear(double gamma) => gamma <= 0.04045 ? gamma / 12.92 : Math.Pow((gamma + 0.055) / 1.055, 2.4);
}
