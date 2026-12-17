namespace Excise.Core.Fonts;

/// <summary>
/// Glyph advance widths for the 14 standard Type1 fonts, in 1000ths of an em,
/// by glyph name.
///
/// <para><b>Why this exists (#1100).</b> A standard-14 font has no /Widths array
/// — §9.6.2.2 lets a producer omit it entirely — so excise has to supply the
/// metrics. It supplied a flat 600 for every face that was not Courier or
/// Helvetica, which meant all four Times faces advanced 0.6em per glyph
/// regardless of the glyph.</para>
///
/// <para><b>That is redaction geometry, not typography.</b> On a 22-character
/// Times-Roman line at 20pt the letter model drifted 74pt from the truth. The
/// consequences, all measured on
/// <c>test-pdfs/pdfjs/issue15893_reduced.pdf</c>:</para>
///
/// <list type="bullet">
///   <item>the rebuilt run after glyph removal was placed at x=142 where the
///     real metrics put it at 111, so the tail of the line crossed the 200pt
///     page edge and mutool read "Issue  - passw" for "Issue  - password" —
///     text that looks destroyed and is merely off-page;</item>
///   <item>the black rectangle for the redacted word was drawn at x=82-142
///     while the glyphs sat at 56-106, so the visible marker missed the text it
///     claimed to cover by 26pt;</item>
///   <item><c>page.RedactArea(rect, options)</c> selects glyphs by this same geometry,
///     so area redaction on a Times document removed the wrong ones.</item>
/// </list>
///
/// <para><b>By glyph name (#2210).</b> A width belongs to a glyph, and a code
/// reaches a glyph only through the font's encoding. The walker and the
/// renderer ask <see cref="GetWidth"/> with the name
/// <see cref="SimpleFontEncoding"/> resolves, so /Differences, /BaseEncoding and
/// the Symbol and ZapfDingbats built-in encodings price the glyph that is drawn.
/// The tables are the Adobe Core 14 AFMs (<see cref="StandardFontAfm"/>), which
/// agree with the code-indexed URW tables they replace at every code those
/// covered.</para>
/// </summary>
internal static class StandardFontMetrics
{
    /// <summary>One of the 14 faces, as <see cref="FaceOf"/> recognises a /BaseFont.</summary>
    private enum Face
    {
        // The first eight are StandardFontAfm.Latin's columns, in order.
        TimesRoman, TimesBold, TimesItalic, TimesBoldItalic,
        Helvetica, HelveticaBold, HelveticaOblique, HelveticaBoldOblique,
        Courier, Symbol, ZapfDingbats,
    }

    /// <summary>
    /// The width of the glyph <paramref name="glyphName"/> in the standard-14 face
    /// <paramref name="baseFont"/> names; the rule the walker and the renderer
    /// share for a simple font with no /Widths. A null name, or a name the face
    /// does not have, is .notdef: the AFMs give it no width, and mutool and
    /// Ghostscript advance it by their face's .notdef, which is the face's space
    /// width (Helvetica 278, Times 250, Courier 600; #2208). A font that is not
    /// one of the 14 has nothing authoritative to say and keeps the historical
    /// flat fallback.
    /// </summary>
    internal static double GetWidth(string baseFont, string? glyphName)
    {
        if (FaceOf(baseFont) is not { } face)
        {
            if (baseFont.StartsWith("Courier", StringComparison.Ordinal)) return 600;
            return baseFont.StartsWith("Helvetica", StringComparison.Ordinal) ? 556 : 600;
        }

        return TryGetWidth(face, glyphName, out var width) || TryGetWidth(face, "space", out width)
            ? width
            : 0;
    }

    /// <summary>
    /// The advance for a glyph named <paramref name="glyphName"/> in
    /// <paramref name="baseFont"/>, from the Adobe AFM metrics. False for a face
    /// that is not one of the 14, or a name its AFM does not have.
    /// </summary>
    public static bool TryGetWidthByGlyphName(string? baseFont, string? glyphName, out double width)
    {
        width = 0;
        return baseFont != null && FaceOf(baseFont) is { } face && TryGetWidth(face, glyphName, out width);
    }

    /// <summary>
    /// The advance of a CHARACTER in <paramref name="baseFont"/>, for callers that
    /// measure text rather than a font's codes (unredaction estimates, field
    /// appearances written in WinAnsi): 32-126 read through the face's built-in
    /// encoding (StandardEncoding for the Latin faces, so 39 and 96 are
    /// quoteright and quoteleft; Symbol's and ZapfDingbats' own), 128-255
    /// through WinAnsiEncoding. False when the face or the glyph is unknown.
    /// A font's codes are priced by <see cref="GetWidth"/> through its own
    /// encoding instead.
    /// </summary>
    public static bool TryGetWidth(string? baseFont, int charCode, out double width)
    {
        width = 0;
        if (baseFont == null || FaceOf(baseFont) is not { } face) return false;
        return TryGetWidth(face, CharacterGlyphName(face, charCode), out width);
    }

    /// <summary>The glyph <see cref="TryGetWidth(string?, int, out double)"/> reads a character as; null outside the 14.</summary>
    internal static string? CharacterGlyphName(string baseFont, int charCode)
        => FaceOf(baseFont) is { } face ? CharacterGlyphName(face, charCode) : null;

    private static string? CharacterGlyphName(Face face, int charCode) => charCode switch
    {
        >= 32 and <= 126 => BuiltInNames(face)[charCode],
        >= 127 and <= 255 => WinAnsiEncoding.Names[charCode],
        _ => null,
    };

    private static IReadOnlyList<string?> BuiltInNames(Face face) => face switch
    {
        Face.Symbol => SymbolEncoding.Names,
        Face.ZapfDingbats => ZapfDingbatsEncoding.Names,
        _ => StandardEncoding.Names,
    };

    private static bool TryGetWidth(Face face, string? glyphName, out double width)
    {
        width = 0;
        if (glyphName == null) return false;
        switch (face)
        {
            case Face.Symbol:
                if (!StandardFontAfm.Symbol.TryGetValue(glyphName, out var symbolWidth)) return false;
                width = symbolWidth;
                return true;
            case Face.ZapfDingbats:
                if (!StandardFontAfm.ZapfDingbats.TryGetValue(glyphName, out var dingbatWidth)) return false;
                width = dingbatWidth;
                return true;
            case Face.Courier:
                // Monospaced: every glyph of the Latin set advances 600.
                if (!StandardFontAfm.Latin.ContainsKey(glyphName)) return false;
                width = 600;
                return true;
            default:
                if (!StandardFontAfm.Latin.TryGetValue(glyphName, out var widths)) return false;
                width = widths[(int)face];
                return true;
        }
    }

    /// <summary>
    /// Match a /BaseFont to one of the 14. Handles the subset prefix (§9.6.4:
    /// six uppercase letters and a '+'), the "Arial,Bold" style suffix that
    /// Windows producers emit, and the Arial/TimesNewRoman aliases that are
    /// metrically substituted for Helvetica/Times in practice. Symbol and
    /// ZapfDingbats match by name only (<see cref="StandardFontFaces"/>).
    /// </summary>
    private static Face? FaceOf(string baseFont)
    {
        switch (StandardFontFaces.SymbolicFace(baseFont))
        {
            case StandardFontFaces.Symbolic.Symbol: return Face.Symbol;
            case StandardFontFaces.Symbolic.ZapfDingbats: return Face.ZapfDingbats;
        }

        var name = baseFont;
        if (name.Length > 7 && name[6] == '+') name = name[7..];

        var bold = name.Contains("Bold", StringComparison.OrdinalIgnoreCase);
        var italic = name.Contains("Italic", StringComparison.OrdinalIgnoreCase)
                  || name.Contains("Oblique", StringComparison.OrdinalIgnoreCase);

        // Order matters: check the exact-name families before the substring
        // ones, or "CourierNewPS-BoldMT" never reaches Courier.
        if (Has(name, "Courier") || Has(name, "Mono")) return Face.Courier;

        if (Has(name, "Times") || Has(name, "Serif") && !Has(name, "SansSerif"))
            return (bold, italic) switch
            {
                (true, true) => Face.TimesBoldItalic,
                (true, false) => Face.TimesBold,
                (false, true) => Face.TimesItalic,
                _ => Face.TimesRoman,
            };

        if (Has(name, "Helvetica") || Has(name, "Arial"))
            return (bold, italic) switch
            {
                (true, true) => Face.HelveticaBoldOblique,
                (true, false) => Face.HelveticaBold,
                (false, true) => Face.HelveticaOblique,
                _ => Face.Helvetica,
            };

        return null;
    }

    private static bool Has(string haystack, string needle) =>
        haystack.Contains(needle, StringComparison.OrdinalIgnoreCase);
}
