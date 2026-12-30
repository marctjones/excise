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
    /// The AFM width of the glyph the font's effective encoding names in the
    /// standard-14 face that stands for <paramref name="baseFont"/> (.notdef's
    /// when it names none, #2208, #2210). Only a font with no name to price it
    /// by takes <c>/MissingWidth</c>, else 600.
    /// </summary>
    /// <remarks>
    /// #2417: <c>/MissingWidth</c> is for codes a <c>/Widths</c> array leaves out
    /// (ISO 32000-2 Table 122). A font with no <c>/Widths</c> at all is advanced by
    /// its face's metrics: mutool, pdftotext and Ghostscript all ignore
    /// <c>/MissingWidth</c> there, and the renderer draws the face.
    /// </remarks>
    public static double WithoutWidthsArray(string? baseFont, double missingWidth, SimpleFontEncoding? encoding, int code)
    {
        if (baseFont == null)
            return missingWidth > 0 ? missingWidth : 600;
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
