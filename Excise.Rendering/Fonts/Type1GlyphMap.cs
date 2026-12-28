using System.Text;
using Excise.Core.Fonts;
using Excise.Core.Primitives;
using Excise.Core.Text;
using SkiaSharp;

namespace Excise.Rendering.Fonts;

/// <summary>
/// Byte code → glyph id for a raw Type 1 program (<c>/FontFile</c>), from the
/// glyph names of its <c>/CharStrings</c>.
/// </summary>
internal static class Type1GlyphMap
{
    /// <summary>
    /// The map the font needs, or null when drawing by Unicode is right.
    ///
    /// A raw Type 1 program whose PDF encoding names glyphs is otherwise
    /// drawn by Unicode through the typeface, and the native backend builds
    /// that typeface's character map from the PROGRAM's built-in /Encoding.
    /// When that built-in array is not in Unicode order (issue14462: code 73
    /// is /period, so U+0049 'I' draws a full stop), every code lands on the
    /// wrong glyph although the PDF's names are right. Use the name →
    /// CharStrings map then, and only then: a font the Unicode route
    /// already draws correctly keeps its draw path unchanged. This is the
    /// rendering-side glyph lookup only; what Core decodes is untouched.
    /// See issue #2180.
    ///
    /// Built after the typeface loads: the name → GID map needs the
    /// backend's glyph order, which only the loaded typeface reveals.
    /// </summary>
    internal static ushort[]? TryBuild(
        byte[] fontBytes, PdfDictionary fontDict, FontEncodingMaps encoding, SKTypeface typeface)
    {
        if (UsesBuiltInEncoding(fontDict, encoding.CodeToGlyphName))
            return TryBuildType1ByteToGlyph(fontBytes, encoding.CodeToGlyphName, typeface);
        return FontEncodingMaps.HasAnyGlyphNames(encoding.CodeToGlyphName)
            ? Type1NameMapIfUnicodeRouteMisdraws(fontBytes, encoding.CodeToGlyphName!, encoding.CodeToUnicode, typeface)
            : null;
    }

    private static bool UsesBuiltInEncoding(
        PdfDictionary fontDict,
        string?[]? pdfCodeToGlyphName)
    {
        if (FontEncodingMaps.HasAnyGlyphNames(pdfCodeToGlyphName))
            return false;

        var encodingName = fontDict.GetNameOrNull("Encoding");
        return encodingName != null &&
               encodingName is not "WinAnsiEncoding" and not "MacRomanEncoding" and not "StandardEncoding";
    }

    /// <summary>
    /// The PDF-name → CharStrings byte map for a raw Type 1 program, returned
    /// only when drawing by Unicode would select a different glyph for at
    /// least one code the map resolves (#2180). Null when the two routes agree,
    /// so fonts that already render correctly are not moved to another path.
    /// </summary>
    // internal (not private): Type1BuiltInEncodingGlyphLookupTests (#2180).
    internal static ushort[]? Type1NameMapIfUnicodeRouteMisdraws(
        byte[] fontBytes, string?[] codeToGlyphName, char[]? codeToUnicode, SKTypeface typeface)
    {
        var map = TryBuildType1ByteToGlyph(fontBytes, codeToGlyphName, typeface);
        if (map == null) return null;

        using var probe = new SKFont(typeface, 12f);
        for (int code = 0; code < map.Length; code++)
        {
            if (map[code] == 0) continue;
            var ch = codeToUnicode?[code] ?? '\0';
            // A name with no Unicode value cannot be drawn by Unicode at all.
            if (ch == '\0' || probe.GetGlyph(ch) != map[code])
                return map;
        }

        return null;
    }

    private static ushort[]? TryBuildType1ByteToGlyph(byte[] fontBytes, string?[]? pdfCodeToGlyphName, SKTypeface typeface)
    {
        try
        {
            var fontEncoding = ParseType1Encoding(fontBytes);
            var charStringNames = ParseType1CharStringNames(fontBytes);
            if (charStringNames.Count == 0)
                return null;

            charStringNames = BackendType1GlyphOrder(charStringNames, typeface);

            var glyphNameToId = new Dictionary<string, ushort>(StringComparer.Ordinal);
            for (int i = 0; i < charStringNames.Count && i <= ushort.MaxValue; i++)
            {
                if (!glyphNameToId.ContainsKey(charStringNames[i]))
                    glyphNameToId[charStringNames[i]] = (ushort)i;
            }

            var sourceNames = FontEncodingMaps.HasAnyGlyphNames(pdfCodeToGlyphName)
                ? pdfCodeToGlyphName
                : fontEncoding;
            if (!FontEncodingMaps.HasAnyGlyphNames(sourceNames))
                return null;

            var map = new ushort[256];
            var mapped = 0;
            for (int code = 0; code < map.Length; code++)
            {
                var glyphName = sourceNames?[code];
                if (string.IsNullOrEmpty(glyphName))
                    continue;

                if (glyphNameToId.TryGetValue(glyphName, out var glyphId))
                {
                    map[code] = glyphId;
                    if (glyphId != 0)
                        mapped++;
                }
            }

            return mapped > 0 ? map : null;
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            return null;
        }
    }

    /// <summary>
    /// The CharStrings names in the order the font backend numbers the glyphs.
    /// Every backend makes .notdef glyph 0, but not the same way: FreeType
    /// swaps it with the first entry, the macOS backend moves it to the front
    /// and shifts the entries before it up by one. URW and pdfTeX programs put
    /// .notdef last, so the raw order is wrong on both (#2180). The order the
    /// typeface's own Unicode lookups agree with most is taken. When .notdef is
    /// already first the raw order is kept. On a tie (a symbol subset such as
    /// TeX's CMSY, whose names have no Unicode cmap entry, scores 0 for every
    /// order) the raw order is never right, since every backend puts .notdef
    /// at 0, so the platform backend's own rule decides: CoreText rotates,
    /// FreeType swaps (#2205).
    /// </summary>
    private static List<string> BackendType1GlyphOrder(List<string> names, SKTypeface typeface)
    {
        var notdef = names.IndexOf(".notdef");
        if (notdef <= 0) return names;

        var swapped = new List<string>(names);
        (swapped[0], swapped[notdef]) = (swapped[notdef], swapped[0]);
        var rotated = new List<string>(names.Count) { ".notdef" };
        for (int i = 0; i < names.Count; i++)
            if (i != notdef) rotated.Add(names[i]);

        using var probe = new SKFont(typeface, 12f);
        int Agreements(List<string> order)
        {
            var agreements = 0;
            for (int gid = 1; gid < order.Count && gid <= ushort.MaxValue; gid++)
                if (AdobeGlyphList.TryGet(order[gid], out var ch) && ch != '\0' && probe.GetGlyph(ch) == gid)
                    agreements++;
            return agreements;
        }

        var rawScore = Agreements(names);
        var swappedScore = Agreements(swapped);
        var rotatedScore = Agreements(rotated);
        if (rawScore > swappedScore && rawScore > rotatedScore)
            return names;
        if (swappedScore != rotatedScore)
            return swappedScore > rotatedScore ? swapped : rotated;
        return OperatingSystem.IsMacOS() || OperatingSystem.IsIOS() ? rotated : swapped;
    }

    // One parser with extraction (#2200).
    private static string?[]? ParseType1Encoding(byte[] fontBytes) => Type1BuiltInEncoding.Parse(fontBytes);

    private static List<string> ParseType1CharStringNames(byte[] fontBytes)
    {
        var decrypted = DecryptType1Eexec(fontBytes);
        if (decrypted == null || decrypted.Length == 0)
            return new List<string>();

        var text = Encoding.Latin1.GetString(decrypted);
        var charStrings = text.IndexOf("/CharStrings", StringComparison.Ordinal);
        if (charStrings < 0)
            return new List<string>();

        var names = new List<string>();
        var index = charStrings + "/CharStrings".Length;
        while ((index = text.IndexOf('/', index)) >= 0)
        {
            index++;
            if (index >= text.Length)
                break;

            var start = index;
            while (index < text.Length && IsPdfNameChar(text[index]))
                index++;
            if (index == start)
                continue;

            var glyphName = text[start..index];
            var p = index;
            SkipAsciiWhite(text, ref p);
            if (!TryReadInt(text, ref p, out _))
                continue;

            SkipAsciiWhite(text, ref p);
            if (!StartsType1CharStringOperator(text, p))
                continue;

            names.Add(glyphName);
        }

        return names;
    }

    private static byte[]? DecryptType1Eexec(byte[] fontBytes) => Type1Eexec.DecryptPrivate(fontBytes);

    private static bool StartsType1CharStringOperator(string text, int index)
    {
        if (index >= text.Length)
            return false;
        if (text[index] == '-')
            return true;
        if (index + 2 <= text.Length && text.AsSpan(index, 2).SequenceEqual("RD"))
            return true;
        return false;
    }

    private static void SkipAsciiWhite(string text, ref int index)
    {
        while (index < text.Length && char.IsWhiteSpace(text[index]))
            index++;
    }

    private static bool TryReadInt(string text, ref int index, out int value)
    {
        value = 0;
        var start = index;
        var sign = 1;
        if (index < text.Length && text[index] == '-')
        {
            sign = -1;
            index++;
        }

        var parsed = false;
        while (index < text.Length && char.IsDigit(text[index]))
        {
            parsed = true;
            value = checked(value * 10 + (text[index] - '0'));
            index++;
        }

        if (!parsed)
        {
            index = start;
            return false;
        }

        value *= sign;
        return true;
    }

    private static bool IsPdfNameChar(char c)
        => !char.IsWhiteSpace(c) && c is not '/' and not '[' and not ']' and not '<' and not '>' and not '(' and not ')';
}
