using Excise.Objects.Primitives;

namespace Excise.Rendering.Fonts;

/// <summary>
/// What a non-embedded simple font asks of its substitute (#2241): weight, slant,
/// serif or fixed pitch, symbolic, and width class. Drawing only; extraction never
/// reads it.
///
/// <para>Sources, in the order ISO 32000-2 §9.8 offers them to a processor that
/// "synthesise[s] a substitute font or select[s] a similar font": the style part of
/// the base name (<c>Verdana,Bold</c>, <c>Foo-BoldItalic</c>, §9.6.3), the font
/// descriptor's /Flags (FixedPitch bit 1, Serif bit 2, Symbolic bit 3, Italic bit 7,
/// ForceBold bit 19), /FontWeight, /StemV, /ItalicAngle and /FontStretch, and the
/// PDF's own /Widths.</para>
///
/// <para>Weight follows PDFium (<c>CPDF_Font::GetFontWeight</c>, BSD-3): /FontWeight
/// when present, otherwise StemV × 5 below 140 and StemV × 4 + 140 from 140 up; a
/// weight of 700 or more is bold (<c>CFX_Font</c>'s bold test). StemV 140 is
/// Helvetica-Bold's, 88 Helvetica's. ForceBold counts as bold, as it does in
/// MuPDF, Ghostscript, Poppler and PDFium.</para>
/// </summary>
internal readonly record struct SubstituteFontTraits(
    bool Bold,
    bool Italic,
    bool Serif,
    bool FixedPitch,
    bool Symbolic,
    bool Condensed)
{
    private const int FixedPitchFlag = 1 << 0;
    private const int SerifFlag = 1 << 1;
    private const int SymbolicFlag = 1 << 2;
    private const int NonsymbolicFlag = 1 << 5;
    private const int ItalicFlag = 1 << 6;
    private const int ForceBoldFlag = 1 << 18;

    /// <summary>The bold threshold of PDFium's weight scale (FXFONT_FW_BOLD).</summary>
    internal const int BoldWeight = 700;

    /// <summary>
    /// The traits of the non-embedded simple font <paramref name="fontDict"/>, whose
    /// bare base name (subset prefix removed) is <paramref name="bareName"/>.
    /// <paramref name="codeToGlyphName"/> is the font's effective encoding, used with
    /// <paramref name="widths"/> to recognise a fixed-pitch font that lacks the flag.
    /// </summary>
    internal static SubstituteFontTraits From(
        string bareName,
        PdfDictionary? fontDict,
        Func<PdfObject, PdfObject> resolve,
        float[]? widths,
        int firstChar,
        string?[]? codeToGlyphName)
    {
        var descriptor = fontDict?.GetOptional("FontDescriptor") is { } d ? resolve(d) as PdfDictionary : null;
        var flags = descriptor != null && Number(descriptor, "Flags", resolve) is { } f ? (int)f : 0;
        var symbolic = (flags & SymbolicFlag) != 0 && (flags & NonsymbolicFlag) == 0;

        var bold = NameSaysBold(bareName) || (flags & ForceBoldFlag) != 0 || Weight(descriptor, resolve) >= BoldWeight;
        var italicAngle = descriptor != null ? Number(descriptor, "ItalicAngle", resolve) ?? 0 : 0;
        var italic = NameSaysItalic(bareName) || (flags & ItalicFlag) != 0 || italicAngle != 0;
        var serif = (flags & SerifFlag) != 0;

        var stretch = descriptor != null && resolve(descriptor.GetOptional("FontStretch") ?? PdfNull.Instance) is PdfName s
            ? s.Value
            : null;
        // Fixed pitch from the flag, or from /Widths that give every letter one width
        // (a monospaced font written without the flag, such as Lucida Console).
        var fixedPitch = (flags & FixedPitchFlag) != 0 || LettersShareOneWidth(widths, firstChar, codeToGlyphName);
        // Condensed only from /FontStretch, and only for a sans font: the condensed
        // substitutes are sans faces, and a narrow serif or fixed-pitch font keeps
        // its class. Each glyph is fitted to its width either way.
        var condensed = !serif && !fixedPitch
            && stretch is "UltraCondensed" or "ExtraCondensed" or "Condensed" or "SemiCondensed";

        return new SubstituteFontTraits(bold, italic, serif, fixedPitch, symbolic, condensed);
    }

    internal static bool NameSaysBold(string name)
        => name.Contains("Bold") || name.Contains("Semibold") || name.Contains("Medium") || name.Contains("Medi")
           || name.Contains("Black") || name.Contains("Heavy") || name.Contains("Demi");

    internal static bool NameSaysItalic(string name)
        => name.Contains("Italic") || name.Contains("Oblique") || name.Contains("Ital");

    /// <summary>PDFium's weight: /FontWeight if positive, else from /StemV; 0 when neither is known.</summary>
    private static double Weight(PdfDictionary? descriptor, Func<PdfObject, PdfObject> resolve)
    {
        if (descriptor == null)
            return 0;
        if (Number(descriptor, "FontWeight", resolve) is { } fw && fw > 0)
            return fw;
        if (Number(descriptor, "StemV", resolve) is { } stemV && stemV > 0)
            return stemV < 140 ? stemV * 5 : stemV * 4 + 140;
        return 0;
    }

    /// <summary>
    /// True when at least ten letters (a–z, A–Z by glyph name) have a width and all
    /// of them have the same one.
    /// </summary>
    private static bool LettersShareOneWidth(float[]? widths, int firstChar, string?[]? codeToGlyphName)
    {
        if (widths == null || codeToGlyphName == null)
            return false;

        float? width = null;
        var seen = 0;
        for (var code = 0; code < codeToGlyphName.Length; code++)
        {
            if (codeToGlyphName[code] is not { Length: 1 } name || !char.IsAsciiLetter(name[0]))
                continue;
            var index = code - firstChar;
            if (index < 0 || index >= widths.Length || widths[index] <= 0)
                continue;
            if (width is { } w && w != widths[index])
                return false;
            width = widths[index];
            seen++;
        }

        return seen >= 10;
    }

    private static double? Number(PdfDictionary dict, string key, Func<PdfObject, PdfObject> resolve)
        => dict.GetOptional(key) is { } value && resolve(value).TryGetNumber(out var number) ? number : null;
}
