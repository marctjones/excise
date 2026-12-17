namespace Excise.Core.Fonts;

/// <summary>
/// The advance w0 of a simple font that has no <c>/Widths</c> and no embedded
/// program advance for the code: the last rungs of the walker's width chain,
/// shared with the renderer so the ink is placed where the selection and
/// redaction boxes are (#2216; one walk, #992).
/// </summary>
internal static class SimpleFontWidths
{
    /// <summary>
    /// <c>/MissingWidth</c> when the descriptor gives one; else, for a
    /// standard-14 face, the AFM width of the glyph the font's effective
    /// encoding names (.notdef's when it names none, #2208, #2210); else 600.
    /// </summary>
    public static double WithoutWidthsArray(string? baseFont, double missingWidth, SimpleFontEncoding? encoding, int code)
    {
        if (missingWidth > 0)
            return missingWidth;
        if (baseFont == null)
            return 600;
        return StandardFontMetrics.GetWidth(baseFont, GlyphNameFor(encoding, code, baseFont));
    }

    /// <summary>True when <paramref name="baseFont"/> is one of the 14, so <see cref="WithoutWidthsArray"/> is authoritative.</summary>
    public static bool HasStandardMetrics(string? baseFont)
        => StandardFontMetrics.TryGetWidthByGlyphName(baseFont, "space", out _);

    private static string? GlyphNameFor(SimpleFontEncoding? encoding, int code, string baseFont)
    {
        if (encoding == null)
            return code is >= 0 and < 256 ? WinAnsiEncoding.Names[code] : null;
        if (encoding.GlyphName(code) is { } name)
            return name;

        // An embedded TrueType or OpenType program selects glyphs through its
        // cmap, so a code there has no name in the encoding without being
        // .notdef. Read the code as a character, as before #2210.
        if (encoding.Base == SimpleFontEncoding.BaseKind.FontProgram)
            return StandardFontMetrics.CharacterGlyphName(baseFont, code);
        return null;
    }
}
