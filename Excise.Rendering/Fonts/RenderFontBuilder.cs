using Excise.Core.Document;
using Excise.Core.Fonts;
using Excise.Core.Primitives;
using Excise.Core.Text;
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
        return Assemble(font, encoding, null, typeface, diagnostics) with
        {
            FitGlyphsToWidths = !traits.Symbolic && !SubstituteTypefaces.IsSymbolFamilyName(bareBaseFont),
        };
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
        return hasToUnicode || orderingMap != null
            ? new SubstituteDecoding(decoder, orderingMap, ordering != null ? CjkFace(ordering) : null)
            : null;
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

    // The system's face for a CJK ordering's language (PingFang or Hiragino on
    // macOS, Noto CJK on Linux, YaHei or Meiryo on Windows). Null when the
    // system has none; the caller keeps its substitute.
    private static SKTypeface? CjkFace(string ordering) => CjkFaces.GetOrAdd(ordering, static o =>
    {
        var (language, sample) = o switch
        {
            "GB1" => ("zh-Hans", 0x4E2D),
            "CNS1" => ("zh-Hant", 0x4E2D),
            "Japan1" => ("ja", 0x3042),
            _ => ("ko", 0xD55C),
        };
        lock (FontManagerLock.Instance)
            return SKFontManager.Default.MatchCharacter(null, SKFontStyle.Normal, [language], sample);
    });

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
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            return (null, false);
        }
    }
}
