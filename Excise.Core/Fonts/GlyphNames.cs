using System.Text;
using Excise.Core.Text;

namespace Excise.Core.Fonts;

/// <summary>Glyph name to Unicode, shared by the decoder and the effective-encoding resolver.</summary>
internal static class GlyphNames
{
    /// <summary>
    /// Converts a PostScript glyph name to Unicode, trying the algorithmic
    /// <c>uniXXXX</c> / <c>uXXXX[XX[XX]]</c> convention first (covers most
    /// modern subset fonts without needing any table), then the Adobe Glyph
    /// List subset in <see cref="AdobeGlyphList"/>. Returns null if neither
    /// recognizes the name.
    /// </summary>
    public static string? ToUnicode(string glyphName)
    {
        var fromUniConvention = TryDecodeUniName(glyphName);
        if (fromUniConvention != null)
            return fromUniConvention;

        return AdobeGlyphList.ToUnicode(glyphName);
    }

    /// <summary>
    /// "uniXXXX" (one or more 4-hex-digit groups, e.g. "uniFB01" or a
    /// multi-character "uni00410042") or "uXXXX"/"uXXXXX"/"uXXXXXX" (a single
    /// 4-6 hex digit codepoint) per the Adobe Glyph List naming convention.
    /// </summary>
    private static string? TryDecodeUniName(string glyphName)
    {
        if (glyphName.StartsWith("uni", StringComparison.Ordinal))
        {
            var hex = glyphName.Substring(3);
            if (hex.Length == 0 || hex.Length % 4 != 0 || !IsAllHex(hex))
                return null;

            var sb = new StringBuilder();
            for (int i = 0; i < hex.Length; i += 4)
            {
                if (!int.TryParse(hex.AsSpan(i, 4), System.Globalization.NumberStyles.HexNumber,
                        System.Globalization.CultureInfo.InvariantCulture, out var codePoint))
                    return null;
                sb.Append((char)codePoint);
            }
            return sb.ToString();
        }

        if (glyphName.Length >= 1 && glyphName[0] == 'u' && glyphName.Length != 1)
        {
            var hex = glyphName.Substring(1);
            if (hex.Length is < 4 or > 6 || !IsAllHex(hex))
                return null;

            if (!int.TryParse(hex, System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out var codePoint))
                return null;
            if (codePoint is < 0 or > 0x10FFFF or (>= 0xD800 and <= 0xDFFF))
                return null;

            return char.ConvertFromUtf32(codePoint);
        }

        return null;
    }

    private static bool IsAllHex(string s)
    {
        foreach (var c in s)
        {
            if (!Uri.IsHexDigit(c))
                return false;
        }
        return true;
    }
}
