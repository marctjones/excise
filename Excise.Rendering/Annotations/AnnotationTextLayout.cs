using Excise.Rendering.Fonts;
using SkiaSharp;

namespace Excise.Rendering.Annotations;

/// <summary>Where the text excise sets for an annotation goes, and which text it may set at all.</summary>
internal static class AnnotationTextLayout
{
    /// <summary>
    /// Whether a string contains any character from a script whose correct
    /// display needs a shaping engine — cursive joining, reordering, or
    /// mandatory ligature formation — rather than one glyph laid out per code
    /// point (#1381).
    /// </summary>
    /// <remarks>
    /// This is the narrow replacement for a blanket "any code point above
    /// U+00FF" test. It is deliberately a SCRIPT question, not a coverage
    /// question: a font that lacks a glyph draws .notdef, which is a visible,
    /// honest "there is text here that I cannot show"; an unshaped Arabic run
    /// draws plausible-looking WRONG text, which is not.
    ///
    /// The ranges are the shaping-required blocks, and nothing else: Hebrew and
    /// Arabic (plus Syriac, Thaana, N'Ko and the Arabic presentation forms),
    /// the Indic and Brahmi-derived blocks through Sinhala, and the South-East
    /// Asian scripts with reordering vowels — Thai, Lao, Tibetan, Myanmar and
    /// Khmer, plus the supplementary-plane Arabic-family scripts Hanifi
    /// Rohingya, Adlam and Arabic Mathematical Alphabetic Symbols (#1958).
    /// Latin Extended, Greek, Cyrillic, Armenian, Georgian, CJK, Hangul
    /// and Kana are all one-glyph-per-code-point and fall through to be drawn.
    /// </remarks>
    internal static bool RequiresComplexShaping(string text)
    {
        // Scalar values, not UTF-16 chars: a supplementary-plane script is a
        // surrogate pair, which no BMP range can match (#1958).
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value is (>= 0x0590 and <= 0x08FF)   // Hebrew, Arabic, Syriac, Thaana, N'Ko
                   or (>= 0x0900 and <= 0x0DFF)   // Devanagari through Sinhala
                   or (>= 0x0E00 and <= 0x0FFF)   // Thai, Lao, Tibetan
                   or (>= 0x1000 and <= 0x109F)   // Myanmar
                   or (>= 0x1780 and <= 0x17FF)   // Khmer
                   or (>= 0xFB1D and <= 0xFDFF)   // Hebrew/Arabic presentation forms A
                   or (>= 0xFE70 and <= 0xFEFE)   // Arabic presentation forms B
                   or (>= 0x10D00 and <= 0x10D3F) // Hanifi Rohingya (RTL, joining)
                   or (>= 0x1E900 and <= 0x1E95F) // Adlam (RTL, joining)
                   or (>= 0x1EE00 and <= 0x1EEFF)) // Arabic Mathematical Alphabetic Symbols
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The size for a <c>/DA</c> that states <c>0 Tf</c> — §12.7.4.3's
    /// auto-size: fit the value to the field (#1003).
    ///
    /// <para>Two limits, and the SMALLER wins: the string's own advance must
    /// fit the field's width, and the font's own line box (ascent + descent)
    /// must fit its height. Both are read off the resolved typeface rather
    /// than assumed, so a wide font shrinks where a narrow one does not.</para>
    ///
    /// <para>This replaced <c>min(rect.Height × 0.75, 16)</c> — a height-only
    /// heuristic, capped, that ignored the value and the field width alike.
    /// Measured at 72 dpi, ink bbox of <c>/V (Mountain)</c> with
    /// <c>/DA (/Helv 0 Tf)</c>:</para>
    ///
    /// <code>
    ///   field      mutool    pdftocairo  ghostscript   old excise   this
    ///   100x30     94x18     92x18       90x18         64x12        93x17
    ///   100x100    94x18     92x18       (136x57)      64x12        93x17
    ///   30x60      24x15     24x14       (57x34)       21x12        23x13
    /// </code>
    ///
    /// <para>The 100x100 row is the one that settles the rule: mutool and
    /// poppler draw the value at exactly the size they use in the 30 pt-tall
    /// field, so the fit is bounded by the WIDTH, not by the height, and no
    /// absolute cap is involved. Ghostscript is the outlier — it overflows
    /// the field rather than fitting to it (parenthesised above), which is
    /// the same disagreement it shows on row
    /// widget.tx.value-wider-than-the-rect.</para>
    /// </summary>
    internal static float AutoFitFontSize(string value, SKRect rect, SKTypeface? typeface, float padX)
    {
        // No typeface to measure against: keep a size that is at least
        // visible rather than guessing at a fit that cannot be computed.
        if (typeface == null) return Math.Max(rect.Height * 0.85f, 4f);

        using var probe = new SKFont(typeface, 1f);
        using var paint = new SKPaint();

        var (ascent, descent) = LineBox(probe);
        float lineBox = ascent + descent;
        float byHeight = lineBox > 0.001f ? rect.Height / lineBox : rect.Height * 0.85f;

        float unitWidth = probe.MeasureText(value, paint);
        float available = Math.Max(rect.Width - 2f * padX, 1f);
        float byWidth = unitWidth > 0.001f ? available / unitWidth : byHeight;

        // The floor is the old one: a value long enough to want sub-4 pt text
        // is drawn at 4 pt and clipped to the field, which is what the
        // caller's clip is for.
        return Math.Max(Math.Min(byHeight, byWidth), 4f);
    }

    /// <summary>
    /// How far a line reaches above and below its baseline, per em. The standard fonts have one answer
    /// whichever face draws them, that of Arial, Times New Roman and Courier New: Helvetica and Nimbus
    /// Sans state other heights for letters of the same size, so a field's value sat up to 4 px higher or
    /// lower from one computer to the next.
    /// </summary>
    private static (float Ascent, float Descent) LineBox(SKFont onePointFont)
    {
        var family = onePointFont.Typeface.FamilyName;
        if (BundledStandardFonts.IsAcceptedSystemMatch(BundledStandardFonts.Family.Helvetica, family))
            return (0.905f, 0.212f);
        if (BundledStandardFonts.IsAcceptedSystemMatch(BundledStandardFonts.Family.Times, family))
            return (0.891f, 0.216f);
        if (BundledStandardFonts.IsAcceptedSystemMatch(BundledStandardFonts.Family.Courier, family))
            return (0.833f, 0.300f);
        var metrics = onePointFont.Metrics; // Ascent is negative
        return (-metrics.Ascent, metrics.Descent);
    }

    /// <summary>
    /// Baseline that centres the font's line box (ascent + descent) inside
    /// <paramref name="rect"/>, in the same upward-positive space the caller's
    /// text matrix uses.
    ///
    /// Falls back to the historic cap-height approximation when there is no
    /// typeface to measure — a guess is still better than dropping the value,
    /// and there is nothing to compute a fit from.
    /// </summary>
    internal static float BaselineForCentredLineBox(SKRect rect, SKTypeface? typeface, float fontSize)
    {
        if (typeface == null)
            return rect.Top + (rect.Height + fontSize * 0.7f) * 0.5f - fontSize * 0.5f;

        using var probe = new SKFont(typeface, 1f);
        var (ascent, descent) = LineBox(probe);
        float lineBox = ascent + descent;
        if (lineBox <= 0.001f)
            return rect.Top + (rect.Height + fontSize * 0.7f) * 0.5f - fontSize * 0.5f;

        // rect.Top is the LOW edge in this space (the caller's matrix grows
        // upward), so the baseline sits a descender plus half the slack above
        // it.
        return rect.Top + descent * fontSize + (rect.Height - lineBox * fontSize) * 0.5f;
    }

    /// <summary>
    /// Baseline for text that starts at the TOP of the box rather than being
    /// centred in it — a FreeText note flows from its first line down
    /// (§12.5.6.6), where a form field's single value sits centred.
    ///
    /// <para>Measured: both mutool and pdftocairo place the probe fixture's
    /// FreeText string against the top edge; centring it put excise's text
    /// roughly half the box lower than either.</para>
    /// </summary>
    internal static float BaselineForTopAlignedLineBox(
        SKRect rect, SKTypeface? typeface, float fontSize, float padY)
    {
        // rect.Top is the LOW edge in this space (the caller's matrix grows
        // upward), so "the top of the box" is rect.Bottom, and the first
        // baseline hangs one ascent below it.
        if (typeface == null)
            return rect.Bottom - padY - fontSize * 0.75f;

        using var probe = new SKFont(typeface, 1f);
        var (ascent, _) = LineBox(probe);
        if (ascent <= 0.001f)
            return rect.Bottom - padY - fontSize * 0.75f;

        return rect.Bottom - padY - ascent * fontSize;
    }
}
