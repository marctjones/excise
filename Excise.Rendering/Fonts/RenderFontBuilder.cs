using Excise.Core.Document;
using Excise.Fonts;
using Excise.Objects.Primitives;
using SkiaSharp;

namespace Excise.Rendering.Fonts;

/// <summary>
/// Puts together everything a font needs to be drawn, one method per kind of font:
/// embedded, Type 0, Type 3, and a simple font drawn in a substitute.
/// </summary>
internal static class RenderFontBuilder
{
    internal static ResolvedRenderFont Build(
        PdfDocument document,
        ResolvedPdfFont font,
        FontEncodingMaps encoding,
        EmbeddedFont? embedded,
        List<string> diagnostics)
    {
        if (font.IsType0)
            return BuildType0(document, font, encoding, embedded, diagnostics);
        if (embedded != null)
            return Assemble(font, encoding, embedded, embedded.Typeface, diagnostics);
        return font.IsType3
            ? BuildType3(font, encoding, diagnostics)
            : BuildSubstituted(document, font, encoding, diagnostics);
    }

    /// <summary>
    /// #2241: a non-embedded simple font's substitute is chosen from its name
    /// and descriptor, and each glyph is fitted to the PDF's width for it.
    /// </summary>
    private static ResolvedRenderFont BuildSubstituted(
        PdfDocument document, ResolvedPdfFont font, FontEncodingMaps encoding, List<string> diagnostics)
    {
        encoding = encoding.ForLostProgram(font);
        var bareBaseFont = SubstituteTypefaces.StripSubsetPrefix(font.BaseFont);
        var traits = SubstituteFontTraits.From(
            bareBaseFont, font.Dictionary, document.Resolve, font.Widths, font.FirstChar, encoding.CodeToGlyphName);
        var typeface = SubstituteTypefaces.GetTypeface(
            font.BaseFont,
            traits: traits,
            // A Type 1 face on its built-in StandardEncoding is covered by the
            // bundled faces (#2191): its ligatures and accents must not push
            // the choice to another family.
            requiredCodePoints: encoding.IsPlainStandardEncoding
                ? SubstituteTypefaces.CodePointsReachableBy(null, "StandardEncoding", font.ToUnicodeMap)
                : SubstituteTypefaces.CodePointsReachableBy(encoding.CodeToUnicode, font.EncodingName, font.ToUnicodeMap));
        encoding = encoding with { CodeToUnicode = WithTwinsOf(encoding.CodeToUnicode, typeface) };
        return Assemble(font, encoding, null, typeface, diagnostics) with
        {
            FitGlyphsToWidths = !traits.Symbolic && !SubstituteTypefaces.IsSymbolFamilyName(bareBaseFont),
            ByteToGlyph = SubstituteTypefaces.HasDingbatsAtTheirCodes(typeface)
                ? DingbatsAtTheirCodes(typeface, encoding.CodeToUnicode)
                : null,
        };
    }

    /// <summary>
    /// The names Omega, Delta and mu stand for the ohm, increment and micro signs. A symbol face can have only
    /// the Greek letters, which look the same.
    /// </summary>
    private static char[]? WithTwinsOf(char[]? codeToUnicode, SKTypeface typeface)
    {
        if (codeToUnicode == null)
            return null;
        using var font = new SKFont(typeface, 12f);
        return Array.ConvertAll(codeToUnicode, character =>
        {
            var twin = character switch { '\u2126' => '\u03A9', '\u2206' => '\u0394', '\u00B5' => '\u03BC', _ => '\0' };
            return twin != '\0' && font.GetGlyph(character) == 0 && font.GetGlyph(twin) != 0 ? twin : character;
        });
    }

    /// <summary>The glyph of each code in a face that keeps its dingbats at their ZapfDingbats codes.</summary>
    private static ushort[] DingbatsAtTheirCodes(SKTypeface face, char[]? codeToUnicode)
    {
        using var font = new SKFont(face, 12f);
        var glyphOf = new Dictionary<char, ushort>();
        for (var code = 255; code >= 0; code--)
            glyphOf[ZapfDingbatsEncoding.Decode(code)] = font.GetGlyph(code);
        // A code without a character draws nothing (#2208), not the face's missing-glyph box.
        var blank = font.GetGlyph(' ');
        var glyphs = new ushort[256];
        for (var code = 0; code < glyphs.Length; code++)
        {
            var character = codeToUnicode?[code] ?? ZapfDingbatsEncoding.Decode(code);
            glyphs[code] = character != '\0' && glyphOf.TryGetValue(character, out var glyph) ? glyph : blank;
        }

        return glyphs;
    }

    /// <summary>A Type 3 font's glyphs are content streams; the face is only a stand-in.</summary>
    private static ResolvedRenderFont BuildType3(
        ResolvedPdfFont font, FontEncodingMaps encoding, List<string> diagnostics)
        => Assemble(font, encoding, null, SubstituteTypefaces.GetTypeface(
            font.BaseFont,
            requiredCodePoints: SubstituteTypefaces.CodePointsReachableBy(
                encoding.CodeToUnicode, font.EncodingName, font.ToUnicodeMap)), diagnostics);

    /// <summary>
    /// Type0 (composite CID) fonts need a completely different content-stream
    /// parse (2 bytes per character, widths indexed via /W not /Widths).
    /// </summary>
    private static ResolvedRenderFont BuildType0(
        PdfDocument document,
        ResolvedPdfFont font,
        FontEncodingMaps encoding,
        EmbeddedFont? embedded,
        List<string> diagnostics)
    {
        var fontDict = font.Dictionary!;

        // Vertical writing mode (§9.7.5.2): /Identity-V, a registered -V
        // CMap name, or an embedded CMap stream declaring /WMode 1. #515
        var (encodingCMap, isVertical) = EncodingCMap(document, fontDict);

        CidFontWidths? metrics = null;
        ushort[]? cidToGidMap = null;
        var cidFont = PdfFontResolver.ResolveDescendantFont(font, document);
        if (cidFont != null)
        {
            // /DW, /W, /DW2, /W2 via the shared hardened parser (§9.7.4.3, #515).
            metrics = CidFontWidths.Parse(cidFont, document.Resolve);

            // /CIDToGIDMap is /Identity (or absent) for most modern Type0
            // fonts and CID == GID. Subset CIDFontType2 fonts produced by
            // veraPDF Test Builder, Word, etc. ship a remapping stream
            // (2-byte big-endian uint16 per CID); without applying it,
            // glyph IDs miss every glyph in the subset and pages render
            // .notdef-only blanks. On a CIDFontType0 the map is honoured
            // only when the program is a non-CID-keyed CFF; a CID-keyed
            // CFF's charset governs glyph selection (#515, #2232).
            // An unreadable map stream draws as identity CID = GID;
            // extraction reads it through the same rule (#2261).
            if (!CidToGidMapPolicy.TryReadApplicableStreamMap(cidFont, document.Resolve, out cidToGidMap))
                diagnostics.Add("CIDToGIDMap stream unreadable; falling back to identity CID=GID.");
        }

        var substitute = embedded == null && cidToGidMap == null
            ? DecodeForSubstitute(document, fontDict, cidFont)
            : null;
        var typeface = embedded?.Typeface
            ?? substitute?.CjkFace
            ?? SubstituteTypefaces.GetTypeface(font.BaseFont, suppressSyntheticStyleForMissingType0: true);
        if (embedded == null && substitute == null)
            cidToGidMap = GlyphNumbersIn(typeface, cidToGidMap);
        return Assemble(font, encoding, embedded, typeface, diagnostics) with
        {
            CidMetrics = metrics,
            CidIsVertical = isVertical,
            CidUseUnicodeCmap = cidFont != null && embedded != null && cidToGidMap == null && encodingCMap == null
                && fontDict.ResolveName(document, "ToUnicode") is "Identity-H" or "Identity-V",
            CidEncodingCMap = encodingCMap,
            CidToGidMap = cidToGidMap,
            SubstituteDecoder = substitute?.Decoder,
            SubstituteOrderingMap = substitute?.OrderingMap,
        };
    }

    private sealed record SubstituteDecoding(
        GlyphUnicodeDecoder Decoder, IReadOnlyDictionary<int, string>? OrderingMap, SKTypeface? CjkFace);

    /// <summary>
    /// #2207: a non-embedded CIDFont's CIDs index the ORIGINAL font, not the
    /// substitute: Identity-H Arial codes are Arial glyph IDs, Adobe-GB1 CIDs
    /// are collection numbers. Decode each code to Unicode the way extraction
    /// does (ToUnicode first, then the registered Adobe-&lt;Ordering&gt;-UCS2 map)
    /// and draw that character in a face that has it; a CJK ordering gets the
    /// system's CJK face for its language. This is what mutool and pdf.js do.
    /// </summary>
    private static SubstituteDecoding? DecodeForSubstitute(
        PdfDocument document, PdfDictionary fontDict, PdfDictionary? cidFont)
    {
        var decoder = GlyphUnicodeDecoder.Build(document.Resolve, fontDict);
        var ordering = CidOrdering(document.Resolve, fontDict, cidFont);
        var hasToUnicode = decoder.HasToUnicodeStreamMap || decoder.ToUnicodeIsIdentityName;
        var orderingMap = !hasToUnicode && ordering != null
            ? PredefinedCMapProvider.TryGetCidToUnicodeMap(ordering)
            : null;
        // Only with a real code -> Unicode source. Identity-H with no
        // /ToUnicode has none (the decoder would guess Mac glyph order),
        // while its CIDs ARE the named font's GIDs, so CID-as-GID stays
        // right whenever the system has that font (Arial on macOS).
        // GlyphNumbersIn sees to the faces where it isn't.
        return hasToUnicode || orderingMap != null
            ? new SubstituteDecoding(decoder, orderingMap,
                (ordering ?? OrderingOf(decoder.ToUnicodeTexts, fontDict.ResolveName(document, "BaseFont"))) is { } script ? CjkFace(script) : null)
            : null;
    }

    /// <summary>
    /// The CJK ordering of a font that only its /ToUnicode tells about, or null when most of its characters
    /// are others. Such a font gets here when its program is damaged; other faces would draw empty boxes.
    /// A name that isn't ASCII is an East Asian font's, such as one in GBK bytes, and then a few are enough.
    /// </summary>
    private static string? OrderingOf(IReadOnlyCollection<string> texts, string? name)
    {
        int kana = 0, hangul = 0, han = 0;
        foreach (var text in texts)
        {
            if (text.Length == 0)
                continue;
            switch (text[0])
            {
                case >= '\u3040' and <= '\u30FF': kana++; break;
                case >= '\uAC00' and <= '\uD7A3': hangul++; break;
                case >= '\u3400' and <= '\u9FFF' or >= '\uF900' and <= '\uFAFF': han++; break;
            }
        }

        var cjk = kana + hangul + han;
        if (cjk == 0 || (cjk * 2 < texts.Count && name?.All(char.IsAscii) != false))
            return null;
        return hangul > han ? "Korea1" : kana > 0 ? "Japan1" : "GB1";
    }

    /// <summary>
    /// The glyphs of <paramref name="face"/> for the glyph numbers of a font that isn't in the file and
    /// says nothing about its characters. The numbers are those of a TrueType text font, which has its
    /// Latin letters in the standard Macintosh order; MuPDF and pdf.js read them so, and so does text
    /// extraction (#532). Many substitutes have that order too, and keep the numbers. In others, such as
    /// Nimbus Sans on Linux, the same number is another letter, so it goes through the character there.
    /// </summary>
    private static ushort[]? GlyphNumbersIn(SKTypeface face, ushort[]? cidToGidMap)
    {
        using var font = new SKFont(face, 12f);
        if (font.GetGlyph('A') == 36 && font.GetGlyph('I') == 44 && font.GetGlyph('z') == 93)
            return cidToGidMap;

        var glyphs = new ushort[ushort.MaxValue + 1];
        for (var number = 0; number < glyphs.Length; number++)
        {
            if (!StandardMacGlyphOrder.TryGetName(number, out var name))
                continue;
            if (GlyphNames.ToUnicode(name) is { Length: > 0 } text && System.Text.Rune.TryGetRuneAt(text, 0, out var rune))
                glyphs[number] = font.GetGlyph(rune.Value);
        }

        return cidToGidMap == null ? glyphs : Array.ConvertAll(cidToGidMap, number => glyphs[number]);
    }

    private static ResolvedRenderFont Assemble(
        ResolvedPdfFont font,
        FontEncodingMaps encoding,
        EmbeddedFont? embedded,
        SKTypeface typeface,
        List<string> diagnostics)
        => new(
            font,
            encoding.CodeToUnicode,
            encoding.UnicodeToCode,
            encoding.CodeToGlyphName,
            typeface,
            embedded?.ByteToGlyph,
            HasEmbeddedProgram: embedded != null,
            HasRawType1Program: embedded is { IsRawType1: true },
            CidMetrics: null,
            CidIsVertical: false,
            CidUseUnicodeCmap: false,
            CidEncodingCMap: null,
            CidToGidMap: null,
            embedded?.CidToGlyph,
            diagnostics);

    // The CIDFont's registered ordering, by the walker's precedence: the
    // descendant's /CIDSystemInfo, then the registered /Encoding CMap name, then
    // a registered-CMap-name /ToUnicode. Null for Identity and unknown orderings.
    private static string? CidOrdering(Func<PdfObject, PdfObject> resolve, PdfDictionary fontDict, PdfDictionary? cidFont)
    {
        string? ordering = null;
        if (cidFont != null
            && resolve(cidFont.GetOptional("CIDSystemInfo") ?? PdfNull.Instance) is PdfDictionary info
            && resolve(info.GetOptional("Ordering") ?? PdfNull.Instance) is PdfString o)
            ordering = o.Value;
        if (ordering is null or "Identity")
            ordering = (resolve(fontDict.GetOptional("Encoding") ?? PdfNull.Instance) as PdfName)?.Value
                is { } enc ? PredefinedCMapProvider.GetOrderingForEncodingCMap(enc) : null;
        if (ordering is null)
            ordering = (resolve(fontDict.GetOptional("ToUnicode") ?? PdfNull.Instance) as PdfName)?.Value
                is { } tu ? PredefinedCMapProvider.GetOrderingForEncodingCMap(tu) : null;
        return ordering is "GB1" or "CNS1" or "Japan1" or "Korea1" or "KR" ? ordering : null;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SKTypeface?> CjkFaces = new();

    private static SKTypeface? CjkFace(string ordering) => CjkFaces.GetOrAdd(ordering, static o =>
    {
        lock (FontManagerLock.Instance)
        {
            return ChooseCjkFace(o,
                (language, sample) => SKFontManager.Default.MatchCharacter(null, SKFontStyle.Normal, [language], sample),
                BundledCjkFont.For);
        }
    });

    /// <summary>
    /// The system's face for a CJK ordering's language (PingFang or Hiragino on macOS, Noto CJK on Linux,
    /// YaHei or Meiryo on Windows), else the one in Excise's packages. Null without either; the
    /// caller keeps its substitute.
    /// </summary>
    internal static SKTypeface? ChooseCjkFace(
        string ordering, Func<string, int, SKTypeface?> installed, Func<BundledCjkFont.Language, SKTypeface?> bundled)
    {
        var (tag, sample, language) = ordering switch
        {
            // 这, which a Japanese or Traditional Chinese font may lack.
            "GB1" => ("zh-Hans", 0x8FD9, BundledCjkFont.Language.SimplifiedChinese),
            "CNS1" => ("zh-Hant", 0x4E2D, BundledCjkFont.Language.TraditionalChinese),
            "Japan1" => ("ja", 0x3042, BundledCjkFont.Language.Japanese),
            _ => ("ko", 0xD55C, BundledCjkFont.Language.Korean),
        };
        return installed(tag, sample) ?? bundled(language)
            ?? (ordering == "GB1" ? installed(tag, 0x4E2D) : null);
    }

    private static (CidCMap? CMap, bool Vertical) EncodingCMap(PdfDocument document, PdfDictionary fontDict)
    {
        // The walker's resolver (#2260): registered names, embedded streams
        // (with usecmap), the #659 1-byte fallback, and null (2-byte
        // identity) for an unreadable or empty stream — so the codes drawn
        // are the codes extraction and redaction read.
        try
        {
            return Type0EncodingCMap.Resolve(document.Resolve(fontDict.GetOptional("Encoding") ?? PdfNull.Instance));
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            return (null, false);
        }
    }
}
