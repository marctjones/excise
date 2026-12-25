using System.Buffers.Binary;
using System.Text;
using Excise.Core.Content;
using Excise.Core.Fonts;
using Excise.Core.Primitives;
using Excise.Core.Text;
using Excise.Rendering.Fonts;
using Excise.Rendering.Paper;
using SkiaSharp;
using CoreCffParser = Excise.Core.Fonts.CffParser;

namespace Excise.Rendering;

internal partial class RenderContext
{
    #region Text Rendering

    private void BeginText()
    {
        ClearPendingTextClipPath();
        _inTextBlock = true;
        _textState.Reset();
    }

    /// <summary>
    /// A text object a positioning or showing operator opens outside BT/ET
    /// (#1382): BT's clip bookkeeping without its matrix reset (#2125).
    /// </summary>
    private void OpenImplicitTextObject()
    {
        ClearPendingTextClipPath();
        _inTextBlock = true;
    }

    private void EndText()
    {
        ApplyPendingTextClipPath();
        _inTextBlock = false;
    }

    private void SetFont(string fontName, double fontSize)
    {
        // Remove leading / if present
        if (fontName.StartsWith('/'))
            fontName = fontName.Substring(1);

        _textState.FontName = fontName;
        _textState.FontSize = (float)fontSize;

        // Try to get the font from the active resources (innermost Form
        // XObject's /Resources, falling back to the page) to determine the
        // base font and encoding.
        var fontDict = ResolveFontFromActiveResources(fontName);
        _currentFont = ResolveKeptRenderFont(fontName, fontDict);
    }

    /// <summary>
    /// <see cref="ResolveRenderFont"/> through the fonts kept across renders
    /// (#2519): a font this document already resolved, unchanged since, is
    /// reused, with its typeface, instead of being built again for every page
    /// and every <c>Tf</c>. Its font-local notes are reported once per render,
    /// as a fresh resolution reports them.
    /// </summary>
    private Fonts.ResolvedRenderFont ResolveKeptRenderFont(string fontName, Excise.Core.Primitives.PdfDictionary? fontDict)
    {
        if (fontDict == null)
            return ResolveRenderFont(fontName, fontDict);
        if (_fontsThisRender.TryGetValue(fontDict, out var font))
            return font;

        var document = _page.Document;
        if (Fonts.RenderFontCache.TryGet(document, fontDict) is { } kept)
        {
            ReportFontDiagnostics(fontName, kept.Font.Pdf.BaseFont, kept.Reported);
            _fontsThisRender[fontDict] = kept.Font;
            return kept.Font;
        }

        font = ResolveRenderFont(fontName, fontDict, out var reported);
        if (Fonts.RenderFontCache.Keep(document, fontDict, font, reported) is { } entry)
        {
            // The cache owns the typeface now (or another render's, when that
            // render kept the same font first; ours is then disposed with this
            // render's other resources as before).
            if (ReferenceEquals(entry.Font, font))
                _embeddedTypefaces.Remove(fontDict);
            font = entry.Font;
        }

        _fontsThisRender[fontDict] = font;
        return font;
    }

    private void ReportFontDiagnostics(string fontName, string baseFont, IReadOnlyList<string> diagnostics)
    {
        // A font-local note must reach RenderOptions.Diagnostics, otherwise
        // CLI render/export silently substitutes visibly different glyphs (#1937).
        foreach (var diagnostic in diagnostics)
            AddDiagnostic($"Font /{fontName} ({baseFont}): {diagnostic}");
    }

    /// <summary>
    /// Builds the complete resolved font state for one <c>Tf</c> operator
    /// (#513). This is the old <c>SetFont</c> body, unchanged branch for
    /// branch — same order, same fallback behavior — just packed into one
    /// immutable <see cref="Fonts.ResolvedRenderFont"/> instead of assigned
    /// to ~18 scattered <c>_current*</c> fields one at a time.
    ///
    /// The ORDER below is load-bearing, not incidental: encoding maps
    /// (<paramref name="fontDict"/>'s /Encoding) must be built before the
    /// embedded typeface is loaded, because Type1 byte-to-glyph mapping and
    /// CFF width/cmap embedding read the encoding/width data while resolving
    /// the typeface — see the <c>codeToGlyphName</c>/<c>codeToUnicode</c>/
    /// <c>fontWidths</c> locals threaded into <see cref="TryLoadEmbeddedTypeface"/>
    /// below. Reordering this silently breaks glyph mapping for those font
    /// classes.
    /// </summary>
    private Fonts.ResolvedRenderFont ResolveRenderFont(string fontName, Excise.Core.Primitives.PdfDictionary? fontDict)
        => ResolveRenderFont(fontName, fontDict, out _);

    private Fonts.ResolvedRenderFont ResolveRenderFont(
        string fontName,
        Excise.Core.Primitives.PdfDictionary? fontDict,
        out IReadOnlyList<string> reported)
    {
        var resolvedFont = PdfFontResolver.Resolve(fontName, fontDict, _page.Document);
        var diagnostics = new List<string>();

        // /Encoding can be either a Name (e.g. /WinAnsiEncoding) or a Dictionary
        // with /BaseEncoding and /Differences. The dictionary form is how embedded
        // subset fonts remap small character codes to specific glyphs — without
        // handling it, text decodes as control characters and renders invisibly.
        // Must resolve the indirect reference; most real PDFs use `/Encoding N 0 R`.
        var encodingDict = resolvedFont.EncodingDictionary;
        var encodingName = resolvedFont.EncodingName;

        char[]? codeToUnicode = null;
        Dictionary<char, byte>? unicodeToCode = null;
        string?[]? codeToGlyphName = null;
        // The font's effective encoding, from the one Core resolver extraction
        // and the walker read (ISO 32000-2 §9.6.5; #2210-#2214). It drives every
        // Type 1 font, embedded or not (a Type 1 code selects a glyph by NAME,
        // §9.6.5.2, #2212), and every non-embedded TrueType (drawn in a
        // substitute by the character its name means). Embedded TrueType and
        // OpenType programs select through their own cmap and keep the routes
        // below; Type 3 keeps its CharProcs lookup.
        var simpleEncoding = !resolvedFont.IsType0 && !resolvedFont.IsType3
            ? Excise.Core.Fonts.SimpleFontEncoding.Build(_page.Document.Resolve, fontDict)
            : null;
        var embeddedProgramKind = fontDict != null ? EmbeddedProgramKind(fontDict) : null;
        if (simpleEncoding != null && embeddedProgramKind is null or "Type1")
        {
            (codeToUnicode, codeToGlyphName, unicodeToCode) =
                BuildEncodingMaps(simpleEncoding, markNotdef: embeddedProgramKind == null);
        }
        else if (encodingDict != null)
        {
            (codeToUnicode, codeToGlyphName, unicodeToCode) = BuildEncodingMaps(encodingDict, encodingName);
        }
        else if (resolvedFont.IsType3)
        {
            var map = BuildBaseEncodingTable(encodingName);
            codeToUnicode = map;
            codeToGlyphName = BuildBaseEncodingGlyphNameTable(map);
            unicodeToCode = BuildUnicodeToCodeMap(map);
        }

        // Parse the font's glyph width table FIRST. The CFF→OpenType wrapper
        // (called inside TryLoadEmbeddedTypeface below) reads these to build
        // hmtx — without populating them first, every embedded font would be
        // wrapped with stale widths from the previously-active font, producing
        // visibly wrong layout (mid-word gaps and overlaps).
        var fontWidths = resolvedFont.Widths;
        var firstChar = resolvedFont.FirstChar;

        // Prefer a typeface loaded from the PDF's own embedded font stream
        // (/FontFile = Type 1, /FontFile2 = TrueType, /FontFile3 = OpenType/CFF).
        // When no embedded data is present, fall through to the system-font mapping.
        var toUnicodeMap = resolvedFont.ToUnicodeMap;
        var embedded = TryLoadEmbeddedTypeface(
            fontDict, toUnicodeMap, codeToGlyphName, codeToUnicode, encodingName,
            fontWidths, firstChar, diagnostics);
        reported = diagnostics.ToArray();
        ReportFontDiagnostics(fontName, resolvedFont.BaseFont, reported);
        var hasEmbeddedProgram = embedded != null;
        var hasRawType1Program = embedded != null && fontDict != null
            && _embeddedRawType1FontDicts.Contains(fontDict);
        // #2241: a non-embedded simple font's substitute is chosen from its name
        // and descriptor, and each glyph is fitted to the PDF's width for it.
        var bareBaseFont = StripSubsetPrefix(resolvedFont.BaseFont);
        SubstituteFontTraits? substituteTraits = embedded == null && !resolvedFont.IsType0 && !resolvedFont.IsType3
            ? SubstituteFontTraits.From(bareBaseFont, fontDict, _page.Document.Resolve, fontWidths, firstChar, codeToGlyphName)
            : null;
        var fitGlyphsToWidths = substituteTraits is { Symbolic: false } && !IsSymbolFamilyName(bareBaseFont);
        var typeface = embedded ?? GetTypeface(
            resolvedFont.BaseFont,
            suppressSyntheticStyleForMissingType0: resolvedFont.IsType0,
            traits: substituteTraits,
            // A Type 1 face on its built-in StandardEncoding is covered by the
            // bundled faces (#2191): its ligatures and accents must not push
            // the choice to another family.
            requiredCodePoints: simpleEncoding is { Base: Excise.Core.Fonts.SimpleFontEncoding.BaseKind.Standard, HasDifferences: false }
                ? CodePointsReachableBy(null, "StandardEncoding", toUnicodeMap)
                : CodePointsReachableBy(codeToUnicode, encodingName, toUnicodeMap));
        var byteToGlyph = embedded != null && fontDict != null
            && _embeddedTypefaceByteToGlyph.TryGetValue(fontDict, out var btg)
            ? btg : null;
        var cffCidToGlyph = embedded != null && fontDict != null
            && _embeddedCffCidToGlyph.TryGetValue(fontDict, out var cffMap)
            ? cffMap : null;

        // Type0 (composite CID) fonts need a completely different content-stream
        // parse (2 bytes per character, widths indexed via /W not /Widths).
        Excise.Core.Fonts.CidFontWidths? cidMetrics = null;
        var cidIsVertical = false;
        ushort[]? cidToGidMap = null;
        var cidUseUnicodeCmap = false;
        CidCMap? cidEncodingCMap = null;
        if (resolvedFont.IsType0 && fontDict != null)
        {
            // Vertical writing mode (§9.7.5.2): /Identity-V, a registered -V
            // CMap name, or an embedded CMap stream declaring /WMode 1. #515
            (cidEncodingCMap, cidIsVertical) = TryGetType0EncodingCMap(fontDict);

            var cidFont = PdfFontResolver.ResolveDescendantFont(resolvedFont, _page.Document);
            if (cidFont != null)
            {
                // /DW, /W, /DW2, /W2 via the shared hardened parser (§9.7.4.3, #515).
                cidMetrics = Excise.Core.Fonts.CidFontWidths.Parse(cidFont, _page.Document.Resolve);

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
                if (!Excise.Core.Fonts.CidToGidMapPolicy.TryReadApplicableStreamMap(cidFont, _page.Document.Resolve, out cidToGidMap))
                    diagnostics.Add("CIDToGIDMap stream unreadable; falling back to identity CID=GID.");

                var toUnicodeName = fontDict.GetNameOrNull("ToUnicode");
                cidUseUnicodeCmap =
                    hasEmbeddedProgram &&
                    cidToGidMap == null &&
                    cidEncodingCMap == null &&
                    (toUnicodeName == "Identity-H" || toUnicodeName == "Identity-V");
            }
        }

        // #2207: a non-embedded CIDFont's CIDs index the ORIGINAL font, not the
        // substitute: Identity-H Arial codes are Arial glyph IDs, Adobe-GB1 CIDs
        // are collection numbers. Decode each code to Unicode the way extraction
        // does (ToUnicode first, then the registered Adobe-<Ordering>-UCS2 map)
        // and draw that character in a face that has it; a CJK ordering gets the
        // system's CJK face for its language. This is what mutool and pdf.js do.
        Excise.Core.Fonts.GlyphUnicodeDecoder? substituteDecoder = null;
        IReadOnlyDictionary<int, string>? substituteOrderingMap = null;
        if (resolvedFont.IsType0 && fontDict != null && !hasEmbeddedProgram && cidToGidMap == null)
        {
            var decoder = Excise.Core.Fonts.GlyphUnicodeDecoder.Build(_page.Document.Resolve, fontDict);
            var ordering = CidOrdering(fontDict);
            var hasToUnicode = decoder.HasToUnicodeStreamMap || decoder.ToUnicodeIsIdentityName;
            var orderingMap = !hasToUnicode && ordering != null
                ? PredefinedCMapProvider.TryGetCidToUnicodeMap(ordering)
                : null;
            // Only with a real code -> Unicode source. Identity-H with no
            // /ToUnicode has none (the decoder would guess Mac glyph order),
            // while its CIDs ARE the named font's GIDs, so CID-as-GID stays
            // right whenever the system has that font (Arial on macOS).
            if (hasToUnicode || orderingMap != null)
            {
                substituteDecoder = decoder;
                substituteOrderingMap = orderingMap;
                if (ordering != null && CjkFace(ordering) is { } cjkFace)
                    typeface = cjkFace;
            }
        }

        return new Fonts.ResolvedRenderFont(
            resolvedFont,
            codeToUnicode,
            unicodeToCode,
            codeToGlyphName,
            typeface,
            byteToGlyph,
            hasEmbeddedProgram,
            hasRawType1Program,
            cidMetrics,
            cidIsVertical,
            cidUseUnicodeCmap,
            cidEncodingCMap,
            cidToGidMap,
            cffCidToGlyph,
            diagnostics,
            substituteDecoder,
            substituteOrderingMap,
            fitGlyphsToWidths);
    }

    private static string StripSubsetPrefix(string baseFont)
        => baseFont.Length >= 8 && baseFont[6] == '+' ? baseFont[7..] : baseFont;

    private static bool IsSymbolFamilyName(string bareName)
        => Starts(bareName, "Symbol") || bareName.Contains("Dingbat") || bareName.Contains("Wingding");

    // The CIDFont's registered ordering, by the walker's precedence: the
    // descendant's /CIDSystemInfo, then the registered /Encoding CMap name, then
    // a registered-CMap-name /ToUnicode. Null for Identity and unknown orderings.
    private string? CidOrdering(Excise.Core.Primitives.PdfDictionary fontDict)
    {
        var resolve = _page.Document.Resolve;
        var resolvedFont = PdfFontResolver.Resolve("", fontDict, _page.Document);
        var cidFont = PdfFontResolver.ResolveDescendantFont(resolvedFont, _page.Document);
        string? ordering = null;
        if (cidFont != null
            && resolve(cidFont.GetOptional("CIDSystemInfo") ?? PdfNull.Instance) is Excise.Core.Primitives.PdfDictionary info
            && resolve(info.GetOptional("Ordering") ?? PdfNull.Instance) is Excise.Core.Primitives.PdfString o)
            ordering = o.Value;
        if (ordering is null or "Identity")
            ordering = (resolve(fontDict.GetOptional("Encoding") ?? PdfNull.Instance) as Excise.Core.Primitives.PdfName)?.Value
                is { } enc ? PredefinedCMapProvider.GetOrderingForEncodingCMap(enc) : null;
        if (ordering is null)
            ordering = (resolve(fontDict.GetOptional("ToUnicode") ?? PdfNull.Instance) as Excise.Core.Primitives.PdfName)?.Value
                is { } tu ? PredefinedCMapProvider.GetOrderingForEncodingCMap(tu) : null;
        return ordering is "GB1" or "CNS1" or "Japan1" or "Korea1" or "KR" ? ordering : null;
    }

    private static bool IsNotdefText(char c) => c < 0x20 || c is >= '\u007F' and <= '\u009F' or '\uFFFD';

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
        return SKFontManager.Default.MatchCharacter(null, SKFontStyle.Normal, [language], sample);
    });

    private (CidCMap? CMap, bool Vertical) TryGetType0EncodingCMap(Excise.Core.Primitives.PdfDictionary fontDict)
    {
        if (_type0EncodingCMaps.TryGetValue(fontDict, out var cached))
            return cached;

        // The walker's resolver (#2260): registered names, embedded streams
        // (with usecmap), the #659 1-byte fallback, and null (2-byte
        // identity) for an unreadable or empty stream — so the codes drawn
        // are the codes extraction and redaction read.
        (CidCMap? CMap, bool Vertical) cmap;
        try
        {
            cmap = Type0EncodingCMap.Resolve(_page.Document.Resolve(fontDict.GetOptional("Encoding") ?? Excise.Core.Primitives.PdfNull.Instance));
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            cmap = (null, false);
        }

        _type0EncodingCMaps[fontDict] = cmap;
        return cmap;
    }

    // Resolve `dict[key]` as a dictionary, following indirect references.
    // PdfDictionary.GetDictionaryOrNull does a direct type-check and misses the
    // common case where the value is a `N 0 R` reference — most FontDescriptor,
    // /Widths, and /Encoding entries in real PDFs are stored that way.
    private Excise.Core.Primitives.PdfDictionary? ResolveDict(
        Excise.Core.Primitives.PdfDictionary dict, string key)
    {
        var obj = dict.GetOptional(key);
        if (obj == null) return null;
        var resolved = _page.Document.Resolve(obj);
        return resolved as Excise.Core.Primitives.PdfDictionary;
    }

    private Excise.Core.Primitives.PdfArray? ResolveArray(
        Excise.Core.Primitives.PdfDictionary dict, string key)
    {
        var obj = dict.GetOptional(key);
        if (obj == null) return null;
        var resolved = _page.Document.Resolve(obj);
        return resolved as Excise.Core.Primitives.PdfArray;
    }

    private bool TryGetResolvedNumber(PdfObject? obj, out double value)
    {
        value = 0;
        if (obj == null)
            return false;

        try
        {
            var resolved = _page.Document.Resolve(obj);
            return resolved.TryGetNumber(out value);
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            value = 0;
            return false;
        }
    }

    private bool TryGetArrayNumber(PdfArray? array, int index, out double value)
    {
        value = 0;
        return array != null &&
               index >= 0 &&
               index < array.Count &&
               TryGetResolvedNumber(array[index], out value);
    }

    private double ArrayNumberOrDefault(PdfArray? array, int index, double defaultValue = 0)
        => TryGetArrayNumber(array, index, out var value) ? value : defaultValue;

    private SKMatrix GetMatrix(PdfArray? array)
    {
        if (array == null || array.Count < 6)
            return new SKMatrix(1, 0, 0, 0, 1, 0, 0, 0, 1);

        return new SKMatrix(
            (float)ArrayNumberOrDefault(array, 0, 1),
            (float)ArrayNumberOrDefault(array, 2),
            (float)ArrayNumberOrDefault(array, 4),
            (float)ArrayNumberOrDefault(array, 1),
            (float)ArrayNumberOrDefault(array, 3, 1),
            (float)ArrayNumberOrDefault(array, 5),
            0,
            0,
            1);
    }

    // Load the font's embedded file (TrueType or OpenType/CFF) as an SKTypeface
    // so glyphs render in the face the PDF actually specifies, with the widths
    // and kerning the PDF's /Widths table was authored against. Cached per-
    // dict for the life of this RenderContext; disposed at end of Render().
    private SKTypeface? TryLoadEmbeddedTypeface(
        Excise.Core.Primitives.PdfDictionary? fontDict,
        IReadOnlyDictionary<int, string>? toUnicodeMap,
        string?[]? codeToGlyphName,
        char[]? codeToUnicode,
        string encodingName,
        float[]? fontWidths,
        int firstChar,
        List<string> diagnostics)
    {
        if (fontDict == null) return null;
        if (_embeddedTypefaces.TryGetValue(fontDict, out var cached))
            return cached;

        // Handle both simple and Type0 (CID) fonts: Type0 carries the embedded
        // file inside its /DescendantFonts[0]/FontDescriptor, not on itself.
        var descriptor = ResolveDict(fontDict, "FontDescriptor");
        if (descriptor == null)
        {
            var descendants = ResolveArray(fontDict, "DescendantFonts");
            if (descendants != null && descendants.Count > 0)
            {
                var descendantObj = _page.Document.Resolve(descendants[0]);
                if (descendantObj is Excise.Core.Primitives.PdfDictionary cidFontDict)
                    descriptor = ResolveDict(cidFontDict, "FontDescriptor");
            }
        }
        if (descriptor == null) return null;

        // /FontFile  (Type 1 PostScript) → SkiaSharp/FreeType loads PFA/PFB directly.
        // /FontFile2 (TrueType) → SkiaSharp loads directly.
        // /FontFile3 (OpenType/CFF) → if already SFNT-wrapped, Skia loads it;
        //   if it's raw Type1C/CIDFontType0C (more common in modern PDFs),
        //   we wrap it in a minimal OpenType container first.
        var ff1 = descriptor.GetOptional("FontFile");
        var ff2 = descriptor.GetOptional("FontFile2");
        var ff3 = descriptor.GetOptional("FontFile3");

        byte[]? fontBytes = null;
        bool isType1 = false;
        bool isCff = false;
        if (ff1 != null && _page.Document.Resolve(ff1) is Excise.Core.Primitives.PdfStream s1)
        {
            try { fontBytes = s1.DecodedData; } catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex)) { /* undecodable font file: the substitute font is used */ }
            isType1 = fontBytes != null;
        }
        else if (ff2 != null && _page.Document.Resolve(ff2) is Excise.Core.Primitives.PdfStream s2)
        {
            try { fontBytes = s2.DecodedData; } catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex)) { /* undecodable font file: the substitute font is used */ }
        }
        else if (ff3 != null && _page.Document.Resolve(ff3) is Excise.Core.Primitives.PdfStream s3)
        {
            try { fontBytes = s3.DecodedData; } catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex)) { /* undecodable font file: the substitute font is used */ }
            var subtype = s3.GetNameOrNull("Subtype");
            // Type1C and CIDFontType0C are raw CFF without SFNT wrapper; OpenType
            // is already SFNT-wrapped and passes through.
            isCff = subtype == "Type1C" || subtype == "CIDFontType0C";
        }
        if (fontBytes == null || fontBytes.Length == 0) return null;

        // For raw CFF (Type1C / CIDFontType0C), synthesize an OpenType container
        // so Skia can load it. The wrapper's cmap has been independently verified
        // (CffWrapperTests.Wrapped_CffSkiaCanResolveKnownGlyphs) — Skia resolves
        // every Unicode char to the correct CFF glyph index.
        // For CID-keyed CFF (Adobe-Japan1 etc.) the wrapper produces a minimal
        // cmap and returns the CID → glyph index map via cffCidToGlyph; the
        // renderer threads that through SetFont so RenderCidBytes can dispatch
        // glyph IDs directly.
        byte[] loadableBytes = fontBytes;
        Dictionary<int, int>? cffCidToGlyph = null;
        ushort[]? cffByteToGlyph = null;
        ushort[]? type1ByteToGlyph = null;
        if (isCff)
        {
            var wrapped = TryWrapCffAsOpenType(
                fontBytes, fontDict, descriptor, codeToGlyphName, codeToUnicode, encodingName,
                fontWidths, firstChar, out cffCidToGlyph, out cffByteToGlyph);
            if (wrapped != null) loadableBytes = wrapped;
        }
        else if (!isType1)
        {
            // A loca not in glyph order hides outlines from the backend (#2179).
            // Null, and the program untouched, for every well-formed font.
            loadableBytes = TrueTypeLocaRepair.TryRepair(fontBytes) ?? fontBytes;
        }

        SKTypeface? typeface;
        lock (_typefaceLoadLock)
        {
            typeface = LoadTypeface(loadableBytes);
            if (typeface == null && isCff && CffPrivateDictRepair.TryRepair(fontBytes) is { } repaired)
            {
                // Bad hint data makes the macOS backend refuse a font whose outlines are fine (#1937).
                var wrapped = TryWrapCffAsOpenType(
                    repaired, fontDict, descriptor, codeToGlyphName, codeToUnicode, encodingName,
                    fontWidths, firstChar, out cffCidToGlyph, out cffByteToGlyph);
                if (wrapped != null)
                    typeface = LoadTypeface(wrapped);
            }

            if (typeface == null)
            {
                if (isCff)
                    diagnostics.Add("Embedded CFF program was rejected by the native font backend; falling back to a system typeface. Glyph shapes may differ.");
                return null;
            }

            // Sanity-probe the wrapped font — for some CFF subsets (most commonly
            // dingbat fonts produced by the XEP toolchain) Skia loads our wrapper
            // and resolves the cmap, but its CFF interpreter finds no charstring
            // outlines and silently draws nothing. Detect that and fall back to
            // the system-font path so the user at least sees *some* glyph for the
            // codepoint instead of empty whitespace.
            if (isCff && !ProducesGlyphOutlines(typeface))
            {
                diagnostics.Add("Embedded CFF program produced no glyph outlines; falling back to a system typeface.");
                typeface.Dispose();
                return null;
            }
        }

        // OpenType/CFF ("OTTO") arriving under /FontFile2 (#892).
        //
        // isCff is set only for /FontFile3 with Subtype Type1C or CIDFontType0C,
        // so a CFF shipped inside an OpenType wrapper under /FontFile2 never
        // reached the charset route and every /Differences name resolved to
        // nothing. pdf.js issue215.pdf is exactly that: an OTTO container whose
        // tables are CFF/GPOS/GSUB/OS-2/cmap/head/hhea/hmtx/maxp/name/post, with
        // /Differences naming small-cap glyphs like /e.sc.
        //
        // It is NOT enough to set isCff: that path calls TryWrapCffAsOpenType,
        // and this font is ALREADY SFNT-wrapped — Skia loads it as-is. What was
        // missing is only the name→GID map, which comes from the CFF table's
        // charset. So the container is left untouched and just the map is built.
        //
        // Deliberately does not consult the font's own cmap. issue215's (1,0)
        // format-6 subtable is a UNICODE map, and #891 records why following it
        // here would draw regular capitals where the PDF asks for small caps.
        if (!isCff && cffByteToGlyph == null && codeToGlyphName != null &&
            fontBytes.Length >= 4 &&
            fontBytes[0] == (byte)'O' && fontBytes[1] == (byte)'T' &&
            fontBytes[2] == (byte)'T' && fontBytes[3] == (byte)'O')
        {
            try
            {
                var cffTable = TryExtractSfntTable(fontBytes, "CFF ");
                if (cffTable != null && CoreCffParser.Parse(cffTable) is { } otfCff)
                    cffByteToGlyph = BuildCffSimpleByteToGlyph(otfCff, codeToGlyphName);
            }
            catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
            {
                // A malformed CFF table leaves the map null and the font falls
                // back exactly as before.
            }
        }

        // A raw Type 1 program whose PDF encoding names glyphs is otherwise
        // drawn by Unicode through the typeface, and the native backend builds
        // that typeface's character map from the PROGRAM's built-in /Encoding.
        // When that built-in array is not in Unicode order (issue14462: code 73
        // is /period, so U+0049 'I' draws a full stop), every code lands on the
        // wrong glyph although the PDF's names are right. Use the name →
        // CharStrings map then, and only then: a font the Unicode route
        // already draws correctly keeps its draw path unchanged. This is the
        // rendering-side glyph lookup only; what Core decodes is untouched.
        // See issue #2180.
        if (isType1)
        {
            // Built after the typeface loads: the name → GID map needs the
            // backend's glyph order, which only the loaded typeface reveals.
            type1ByteToGlyph = ShouldBuildType1ByteToGlyphMap(fontDict, codeToGlyphName)
                ? TryBuildType1ByteToGlyph(fontBytes, codeToGlyphName, typeface)
                : HasAnyGlyphNames(codeToGlyphName)
                    ? Type1NameMapIfUnicodeRouteMisdraws(fontBytes, codeToGlyphName!, codeToUnicode, typeface)
                    : null;
        }

        _embeddedTypefaces[fontDict] = typeface;
        if (isType1)
            _embeddedRawType1FontDicts.Add(fontDict);
        _embeddedTypefaceByteToGlyph[fontDict] = cffByteToGlyph
            ?? type1ByteToGlyph
            ?? ResolveByteCodeCmap(typeface, fontDict, toUnicodeMap, fontBytes, descriptor)
            ?? TryBuildNumericGlyphNameMap(codeToGlyphName, typeface)
            ?? TryBuildCmaplessTrueTypeMap(fontDict, fontBytes, isCff || isType1, codeToGlyphName, encodingName);
        _embeddedCffCidToGlyph[fontDict] = cffCidToGlyph;
        return typeface;
    }

    /// <summary>
    /// Last resort for a simple TrueType font whose program has no <c>cmap</c>
    /// (#2177): the code's glyph name under the font's encoding, looked up in
    /// the program's <c>post</c> table. The name table is built here, not
    /// upstream, because a non-null <c>codeToGlyphName</c> changes which route
    /// every other font takes.
    /// </summary>
    private static ushort[]? TryBuildCmaplessTrueTypeMap(
        Excise.Core.Primitives.PdfDictionary fontDict,
        byte[] fontBytes,
        bool notTrueType,
        string?[]? codeToGlyphName,
        string encodingName)
    {
        if (notTrueType || fontDict.GetNameOrNull("Subtype") == "Type0") return null;
        var names = codeToGlyphName ?? BuildBaseEncodingGlyphNameTable(BuildBaseEncodingTable(encodingName));
        return CmaplessTrueTypeGlyphMap.TryBuild(fontBytes, names);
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

            var sourceNames = HasAnyGlyphNames(pdfCodeToGlyphName)
                ? pdfCodeToGlyphName
                : fontEncoding;
            if (!HasAnyGlyphNames(sourceNames))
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

    private static bool HasAnyGlyphNames(string?[]? names)
        => names != null && names.Any(static name => !string.IsNullOrEmpty(name));

    private static bool ShouldBuildType1ByteToGlyphMap(
        Excise.Core.Primitives.PdfDictionary fontDict,
        string?[]? pdfCodeToGlyphName)
    {
        if (HasAnyGlyphNames(pdfCodeToGlyphName))
            return false;

        var encodingName = fontDict.GetNameOrNull("Encoding");
        return encodingName != null &&
               encodingName is not "WinAnsiEncoding" and not "MacRomanEncoding" and not "StandardEncoding";
    }

    // One parser with extraction (#2200).
    private static string?[]? ParseType1Encoding(byte[] fontBytes) => Excise.Core.Fonts.Type1BuiltInEncoding.Parse(fontBytes);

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

    private static byte[]? DecryptType1Eexec(byte[] fontBytes) => Excise.Core.Fonts.Type1Eexec.DecryptPrivate(fontBytes);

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

    /// Detect typefaces that need the byte-coded glyph-ID draw path because
    /// Skia's shaper can't read their cmap, and pre-compute the
    /// byte→glyphId lookup once.
    ///
    /// Two independent sources, handled differently:
    ///
    /// <list type="bullet">
    /// <item><b>format-0</b> (<see cref="CmapFormat0Table"/>): we probe Skia
    /// first — if <c>SKFont.GetGlyph((int)c)</c> resolves common ASCII
    /// codepoints to real glyphs, Skia's own shaper already reads this font's
    /// cmap and the format-0 override would be redundant (or, for a genuine
    /// Unicode cmap, wrong).</item>
    /// <item><b>symbolic (3,0)/(1,0) format 4/6/12</b>
    /// (<see cref="TryResolveSymbolicByteCmap"/>, #891): trusted
    /// UNCONDITIONALLY once the symbolic-flag gate inside it passes — the
    /// probe above is not just unnecessary here, it is actively wrong.
    /// FreeType/Skia apply the SAME <c>0xF000|code</c> Microsoft-Symbol
    /// convention internally when resolving an ASCII probe codepoint against
    /// a (3,0) cmap, so <c>probe.GetGlyph('A')</c> can spuriously succeed
    /// against the very table we just parsed — even though the PDF's actual
    /// content-stream codes decode (via <c>/Differences</c> names outside the
    /// AGL) to <c>'\0'</c>, which Skia cannot shape at all. Trusting the probe
    /// here silently discards a correct symbolic byte map and reintroduces
    /// the blank-page bug for exactly the fonts #891 exists to fix (measured
    /// against pdf.js's bug1151216.pdf, whose /Differences range densely
    /// covers codes 1-65 — including 0x41 'A' — so the probe's coincidence
    /// rate is high, unlike bug1027533.pdf's sparse code list which happens
    /// to miss every probe character).</item>
    /// </list>
    ///
    /// Returns null when no override is needed (the common case for modern
    /// Type 0 / CID fonts with Identity-H or Unicode-mapped cmaps).
    /// </summary>
    private static ushort[]? ResolveByteCodeCmap(
        SKTypeface typeface,
        Excise.Core.Primitives.PdfDictionary? fontDict,
        IReadOnlyDictionary<int, string>? toUnicodeMap,
        byte[]? fontBytes,
        Excise.Core.Primitives.PdfDictionary? descriptor)
    {
        // Type0 (CID) fonts go through a separate draw path that already
        // walks bytes 2 at a time and resolves through the descendant font;
        // the format-0 workaround would double-encode.
        if (fontDict?.GetNameOrNull("Subtype") == "Type0") return null;

        // Symbolic route first, and returned unconditionally when present —
        // see the "actively wrong" note above for why the Skia-shaping probe
        // below must never see this map.
        var symbolicMap = TryResolveSymbolicByteCmap(fontBytes, descriptor);
        if (symbolicMap != null)
            return symbolicMap;

        var byteMap = CmapFormat0Table.TryRead(typeface);
        if (byteMap == null)
            return null;

        if (ToUnicodeMapsToMissingEmbeddedGlyphs(typeface, toUnicodeMap))
            return byteMap;

        using var probe = new SKFont(typeface, 12f);
        int[] unicodeProbe = { 'A', 'a', 'M', 'e', '0', ' ', 'i' };
        foreach (var cp in unicodeProbe)
        {
            if (probe.GetGlyph(cp) != 0)
            {
                // Skia can shape this font directly via its cmap.
                return null;
            }
        }

        // No Unicode coverage Skia can see — fall back to the format-0
        // subtable if present.
        return byteMap;
    }

    /// <summary>
    /// Byte→glyphId via a symbolic TrueType's OWN built-in cmap, for the case
    /// <see cref="CmapFormat0Table"/> can't handle: a subtable in format 4 or 6
    /// rather than format 0 (#891).
    ///
    /// ISO 32000-2 §9.6.6.4's symbolic-TrueType lookup order is: Microsoft-Symbol
    /// <c>(3,0)</c> at <c>0xF000|code</c>, then bare code, then Macintosh
    /// <c>(1,0)</c> at the bare code. <see cref="TrueTypeFontFile.GidForSymbolByte"/>
    /// already implements exactly that order — this only supplies the two
    /// preconditions that make it safe to use as a rendering byte→GID route:
    ///
    /// <list type="bullet">
    /// <item>The font's <c>/FontDescriptor</c> must declare the SYMBOLIC flag
    /// (bit 3, value 4). A (1,0)/(3,0) subtable on a NON-symbolic font is a
    /// genuine Unicode map (see <c>issue215.pdf</c>: <c>(1,0)</c> format 6 maps
    /// <c>0x41 → gid 28</c>, the small-caps glyph for 'A' — NOT a byte→GID
    /// table). Treating that as byte→GID would silently draw the wrong glyph
    /// instead of leaving a blank; do not remove this gate to "generalize" the
    /// route to non-symbolic fonts.</item>
    /// <item><paramref name="fontBytes"/> must be the raw sfnt bytes actually
    /// loaded into <paramref name="typeface"/>'s slot — i.e. only reached for
    /// FontFile2 / SFNT-wrapped FontFile3, never for raw CFF or Type1, both of
    /// which already resolve their own byte maps before this is called.</item>
    /// </list>
    /// </summary>
    // internal (not private): SymbolicByteCmapFallbackTests (#891) exercises this
    // directly so the symbolic-flag gate is unit-tested without a full render.
    internal static ushort[]? TryResolveSymbolicByteCmap(
        byte[]? fontBytes,
        Excise.Core.Primitives.PdfDictionary? descriptor)
    {
        if (fontBytes == null || fontBytes.Length == 0) return null;
        if (descriptor == null) return null;
        // Bit 3 (value 4): Symbolic. Gate strictly on this — see the hazard
        // note above.
        if ((descriptor.GetInt("Flags", 0) & 0x4) == 0) return null;

        Excise.Core.Fonts.TrueTypeFontFile ttf;
        try { ttf = Excise.Core.Fonts.TrueTypeFontFile.Parse(fontBytes); }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex)) { return null; }

        var map = new ushort[256];
        bool any = false;
        for (int code = 0; code < 256; code++)
        {
            int gid = ttf.GidForSymbolByte(code);
            if (gid == 0) continue;
            map[code] = (ushort)gid;
            any = true;
        }
        return any ? map : null;
    }

    private static bool ToUnicodeMapsToMissingEmbeddedGlyphs(
        SKTypeface typeface,
        IReadOnlyDictionary<int, string>? toUnicodeMap)
    {
        if (toUnicodeMap == null || toUnicodeMap.Count == 0)
            return false;

        using var probe = new SKFont(typeface, 12f);
        foreach (var text in toUnicodeMap.Values)
        {
            foreach (var rune in text.EnumerateRunes())
            {
                if (Rune.IsControl(rune) || Rune.IsWhiteSpace(rune))
                    continue;

                if (probe.GetGlyph(rune.Value) == 0)
                    return true;
            }
        }

        return false;
    }

    /// <summary>The typeface of a font program, or null when the backend refuses it. Caller holds the load lock.</summary>
    private static SKTypeface? LoadTypeface(byte[] program)
    {
        try
        {
            using var data = SKData.CreateCopy(program);
            return SKTypeface.FromData(data);
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex)) { return null; }
    }

    private static bool ProducesGlyphOutlines(SKTypeface typeface)
    {
        // Sample up to 16 evenly-distributed glyph indices; if none have an
        // outline, the CFF program is unreadable for our purposes.
        int n = typeface.GlyphCount;
        if (n <= 1) return false;
        int probes = Math.Min(16, n - 1);
        int step = Math.Max(1, (n - 1) / probes);
        using var font = new SKFont(typeface, 100f);
        for (int i = 1; i <= probes; i++)
        {
            ushort gid = (ushort)Math.Min(n - 1, i * step);
            using var p = font.GetGlyphPath(gid);
            if (p != null && p.PointCount > 0) return true;
        }
        return false;
    }

    private byte[]? TryWrapCffAsOpenType(
        byte[] cff,
        Excise.Core.Primitives.PdfDictionary fontDict,
        Excise.Core.Primitives.PdfDictionary descriptor,
        string?[]? codeToGlyphName,
        char[]? codeToUnicode,
        string encodingName,
        float[]? fontWidths,
        int firstChar,
        out Dictionary<int, int>? cffCidToGlyph,
        out ushort[]? cffByteToGlyph)
    {
        cffCidToGlyph = null;
        cffByteToGlyph = null;
        var cffInfo = CoreCffParser.Parse(cff);
        if (cffInfo == null) return null;

        var unicodeToGlyph = new Dictionary<char, int>(256);
        var glyphWidths = new Dictionary<int, ushort>(256);

        if (cffInfo.IsCidKeyed)
        {
            // CID-keyed CFF (Adobe-Japan1 / Adobe-CNS1 / Adobe-Korea1). The
            // CFF charset stores CIDs, not glyph names, so the AdobeGlyphList
            // path doesn't apply — there's no Unicode → name → glyph chain
            // to walk. Skip cmap construction and rely on the renderer
            // dispatching glyphs via SKTextEncoding.GlyphId; CFF glyph
            // ordering is preserved by the wrapper, so the OpenType glyph
            // index Skia ultimately uses == the CFF glyph index ==
            // CidToGlyph[cid] from the descendant font's CFF.
            cffCidToGlyph = cffInfo.CidToGlyph;
        }
        else
        {
            cffByteToGlyph = BuildCffSimpleByteToGlyph(cffInfo, codeToGlyphName);

            // Build Unicode → glyph-index map and glyph-index → PDF-width map.
            // Both derive from walking the PDF's character codes 0..255, resolving
            // each to (Unicode, glyph name) and then looking up the glyph index in
            // the CFF charset.
            for (int code = 0; code < 256; code++)
            {
                char unicode = GetUnicodeForCode((byte)code, codeToUnicode, encodingName);
                if (unicode == '\0') continue;
                if (!AdobeGlyphList.TryGetName(unicode, out var glyphName)) continue;
                if (!cffInfo.GlyphNameToIndex.TryGetValue(glyphName, out var glyphIndex)) continue;

                if (!unicodeToGlyph.ContainsKey(unicode))
                    unicodeToGlyph[unicode] = glyphIndex;

                // If /Widths covers this code, use it as the per-glyph hmtx width.
                if (fontWidths != null)
                {
                    int idx = code - firstChar;
                    if (idx >= 0 && idx < fontWidths.Length)
                        glyphWidths[glyphIndex] = (ushort)Math.Clamp(fontWidths[idx], 0, 65535);
                }
            }

            if (cffByteToGlyph != null && fontWidths != null)
            {
                for (int code = 0; code < cffByteToGlyph.Length; code++)
                {
                    int glyphIndex = cffByteToGlyph[code];
                    if (glyphIndex == 0) continue;

                    int idx = code - firstChar;
                    if (idx >= 0 && idx < fontWidths.Length)
                        glyphWidths[glyphIndex] = (ushort)Math.Clamp(fontWidths[idx], 0, 65535);
                }
            }
        }

        short xMin = cffInfo.XMin, yMin = cffInfo.YMin, xMax = cffInfo.XMax, yMax = cffInfo.YMax;
        var bbox = ResolveArray(descriptor, "FontBBox");
        if (bbox != null && bbox.Count >= 4)
        {
            xMin = (short)bbox.NumberAt(0, _page.Document);
            yMin = (short)bbox.NumberAt(1, _page.Document);
            xMax = (short)bbox.NumberAt(2, _page.Document);
            yMax = (short)bbox.NumberAt(3, _page.Document);
        }

        var info = new Fonts.CffToOpenType.PdfFontInfo
        {
            PsName = descriptor.GetNameOrNull("FontName")
                     ?? fontDict.GetNameOrNull("BaseFont")
                     ?? "Unknown",
            XMin = xMin,
            YMin = yMin,
            XMax = xMax,
            YMax = yMax,
            Ascent = (short)descriptor.GetNumber("Ascent", 800),
            Descent = (short)descriptor.GetNumber("Descent", -200),
            WeightClass = (ushort)Math.Clamp((int)descriptor.GetNumber("FontWeight", 400), 1, 1000),
            UnicodeToGlyph = unicodeToGlyph,
            GlyphWidths = glyphWidths.Count > 0 ? glyphWidths : null,
        };

        return Fonts.CffToOpenType.Wrap(cff, cffInfo.NumGlyphs, info);
    }

    /// <summary>
    /// LAST-RESORT route for <c>/Differences</c> names of the form
    /// <c>/gNNNN</c>, which subsetting tools emit to mean "glyph index NNNN".
    /// </summary>
    /// <remarks>
    /// pdf.js issue13316_reduced.pdf names every glyph this way (/g5167,
    /// /g11927, …). Those names are in no standard list, so every other route
    /// resolved them to nothing and the page rendered blank — while excise
    /// EXTRACTED the text correctly (开票通知单) from /ToUnicode. Extraction
    /// right, rendering blank.
    ///
    /// Ordered dead last, after the CFF charset, the Type 1 route and the
    /// font's own cmap, because it is a producer convention rather than a spec
    /// feature: a font could legitimately contain a glyph NAMED "g5167" that is
    /// not index 5167, and any real name table must win. It only ever fires
    /// when nothing else resolved a single code.
    ///
    /// Bounds-checked against the typeface's glyph count, so a name naming an
    /// index the font does not have contributes nothing rather than drawing an
    /// arbitrary glyph.
    ///
    /// Worth noting mutool is WRONG on this file — it renders Latin "A C E F"
    /// while extracting the correct Chinese. "Match the oracle" would have been
    /// the wrong goal here; drawing the glyph the font actually names is right,
    /// and a reviewer seeing plausible wrong text is worse served than one
    /// seeing a blank.
    /// </remarks>
    private static ushort[]? TryBuildNumericGlyphNameMap(string?[]? codeToGlyphName, SKTypeface typeface)
    {
        if (codeToGlyphName == null) return null;

        int glyphCount;
        try { glyphCount = typeface.GlyphCount; }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex)) { return null; }
        if (glyphCount <= 0) return null;

        var map = new ushort[256];
        var mapped = 0;
        for (int code = 0; code < map.Length; code++)
        {
            var name = codeToGlyphName[code];
            if (string.IsNullOrEmpty(name) || name.Length < 2 || name[0] != 'g') continue;
            if (!int.TryParse(name.AsSpan(1), System.Globalization.NumberStyles.None,
                              System.Globalization.CultureInfo.InvariantCulture, out var gid))
                continue;
            if (gid <= 0 || gid >= glyphCount || gid > ushort.MaxValue) continue;

            map[code] = (ushort)gid;
            mapped++;
        }

        return mapped > 0 ? map : null;
    }

    /// <summary>
    /// Pull one table out of an sfnt container (OTTO / TrueType), or null.
    /// </summary>
    private static byte[]? TryExtractSfntTable(byte[] data, string tag)
    {
        if (data.Length < 12 || tag.Length != 4) return null;

        int numTables = (data[4] << 8) | data[5];
        // 16 bytes per directory entry after the 12-byte header.
        if (numTables <= 0 || 12 + numTables * 16 > data.Length) return null;

        for (int i = 0; i < numTables; i++)
        {
            int rec = 12 + i * 16;
            if (data[rec] != (byte)tag[0] || data[rec + 1] != (byte)tag[1] ||
                data[rec + 2] != (byte)tag[2] || data[rec + 3] != (byte)tag[3])
                continue;

            long offset = ((long)data[rec + 8] << 24) | ((long)data[rec + 9] << 16)
                        | ((long)data[rec + 10] << 8) | data[rec + 11];
            long length = ((long)data[rec + 12] << 24) | ((long)data[rec + 13] << 16)
                        | ((long)data[rec + 14] << 8) | data[rec + 15];

            // Untrusted input: a hostile directory can point anywhere.
            if (offset < 0 || length < 0 || offset + length > data.Length) return null;

            var table = new byte[length];
            Array.Copy(data, offset, table, 0, length);
            return table;
        }

        return null;
    }

    private static ushort[]? BuildCffSimpleByteToGlyph(CoreCffParser.CffFontInfo cffInfo, string?[]? codeToGlyphName)
    {
        if (codeToGlyphName == null) return null;

        var map = new ushort[256];
        var mapped = 0;
        for (int code = 0; code < map.Length; code++)
        {
            var glyphName = codeToGlyphName[code];
            if (string.IsNullOrEmpty(glyphName)) continue;

            if (cffInfo.GlyphNameToIndex.TryGetValue(glyphName, out var glyphIndex))
            {
                map[code] = (ushort)Math.Clamp(glyphIndex, 0, ushort.MaxValue);
                if (glyphIndex != 0) mapped++;
            }
        }

        return mapped > 0 ? map : null;
    }

    // Decode a raw PDF character code to its Unicode char under a font's
    // encoding. Prefers the /Differences-derived map when present, otherwise
    // falls back to the named base encoding (WinAnsi/MacRoman). Takes the
    // encoding as parameters (rather than reading _currentFont) so it can be
    // called both mid-resolution — while codeToUnicode/encodingName are still
    // local variables in ResolveRenderFont, not yet packed into a
    // ResolvedRenderFont — and post-resolution from render-time call sites,
    // which pass _currentFont's values explicitly.
    private static char GetUnicodeForCode(byte code, char[]? codeToUnicode, string encodingName)
    {
        if (codeToUnicode != null)
            return codeToUnicode[code];
        return encodingName switch
        {
            "ZapfDingbatsEncoding" => Excise.Core.Fonts.ZapfDingbatsEncoding.Decode(code),
            "MacRomanEncoding" => Excise.Core.Fonts.MacRomanEncoding.Decode(code),
            _ => Excise.Core.Fonts.WinAnsiEncoding.Decode(code),
        };
    }

    // Build code→Unicode (and inverse) tables for a font whose /Encoding is a
    // dictionary. Seeds from the named base encoding (WinAnsi/MacRoman), then
    // overlays entries from the /Differences array. Per PDF spec 9.6.5:
    // Differences is a sequence of numbers (starting code) and names (glyph
    // names), e.g. [32 /space /exclam /quotedbl 39 /quoteright].
    private (char[] CodeToUnicode, string?[] CodeToGlyphName, Dictionary<char, byte> UnicodeToCode) BuildEncodingMaps(
        Excise.Core.Primitives.PdfDictionary? encodingDict, string baseEncoding)
    {
        var map = BuildBaseEncodingTable(baseEncoding);
        var glyphNames = BuildBaseEncodingGlyphNameTable(map);

        var differences = encodingDict == null ? null : ResolveArray(encodingDict, "Differences");
        if (differences != null)
        {
            int currentCode = 0;
            for (int i = 0; i < differences.Count; i++)
            {
                var item = differences[i];
                if (item is Excise.Core.Primitives.PdfName name)
                {
                    if (currentCode >= 0 && currentCode < 256)
                    {
                        glyphNames[currentCode] = name.Value;
                        map[currentCode] = AdobeGlyphList.TryGet(name.Value, out var ch)
                            ? ch
                            : '\0';
                    }
                    currentCode++;
                }
                else if (item is Excise.Core.Primitives.PdfInteger intNum)
                {
                    currentCode = (int)intNum.Value;
                }
                else if (item is Excise.Core.Primitives.PdfReal realNum)
                {
                    currentCode = (int)realNum.Value;
                }
            }
        }

        return (map, glyphNames, BuildUnicodeToCodeMap(map));
    }

    /// <summary>
    /// What a simple font embeds: "Type1" for a <c>/FontFile</c> or
    /// <c>/FontFile3 /Type1C</c> program (glyphs by name), "Other" for TrueType
    /// or OpenType (glyphs by cmap), null when nothing is embedded.
    /// </summary>
    private string? EmbeddedProgramKind(Excise.Core.Primitives.PdfDictionary fontDict)
    {
        if (_page.Document.Resolve(fontDict.GetOptional("FontDescriptor") ?? PdfNull.Instance) is not PdfDictionary fd)
            return null;
        if (fd.GetOptional("FontFile") != null)
            return "Type1";
        if (_page.Document.Resolve(fd.GetOptional("FontFile3") ?? PdfNull.Instance) is PdfStream ff3)
            return ff3.GetNameOrNull("Subtype") == "Type1C" ? "Type1" : "Other";
        return fd.GetOptional("FontFile2") != null ? "Other" : null;
    }

    /// <summary>The .notdef marker a non-embedded font's unnamed code decodes to; never drawn (#2208).</summary>
    private const char NotdefMarker = '\uFFFD';

    /// <summary>
    /// Code → character and code → glyph name from the font's effective
    /// encoding. A code with no name is .notdef: for a substitute face it gets
    /// <see cref="NotdefMarker"/>, which keeps the string aligned with its bytes
    /// and draws nothing.
    /// </summary>
    private static (char[] CodeToUnicode, string?[] CodeToGlyphName, Dictionary<char, byte> UnicodeToCode) BuildEncodingMaps(
        Excise.Core.Fonts.SimpleFontEncoding encoding, bool markNotdef)
    {
        var map = new char[256];
        var glyphNames = new string?[256];
        for (int code = 0; code < 256; code++)
        {
            glyphNames[code] = encoding.GlyphName(code);
            var unicode = encoding.Unicode(code);
            map[code] = unicode is { Length: 1 } ? unicode[0]
                : markNotdef && glyphNames[code] == null ? NotdefMarker
                : '\0';
        }

        return (map, glyphNames, BuildUnicodeToCodeMap(map));
    }

    private static Dictionary<char, byte> BuildUnicodeToCodeMap(char[] map)
    {
        var unicodeToCode = new Dictionary<char, byte>(256);
        for (int b = 0; b < 256; b++)
        {
            var c = map[b];
            if (c != '\0' && !unicodeToCode.ContainsKey(c))
                unicodeToCode[c] = (byte)b;
        }

        return unicodeToCode;
    }

    private static char[] BuildBaseEncodingTable(string encodingName)
    {
        var map = new char[256];
        for (int b = 0; b < 256; b++)
            map[b] = GetUnicodeForCode((byte)b, null, encodingName);
        return map;
    }

    private static string?[] BuildBaseEncodingGlyphNameTable(char[] unicodeMap)
    {
        var glyphNames = new string?[256];
        for (int b = 0; b < glyphNames.Length; b++)
        {
            var c = unicodeMap[b];
            if (c != '\0' && AdobeGlyphList.TryGetName(c, out var glyphName))
                glyphNames[b] = glyphName;
        }

        return glyphNames;
    }

    // Effective font size applied to glyph drawing: raw Tf size scaled by the
    // text matrix's Y-scale (handles the common `1 Tf` + `s 0 0 s ... Tm` idiom).
    //
    // KEEPS THE SIGN OF Tf. §9.3.1 permits a negative Tf size and §9.4.4 puts
    // it straight into the text rendering matrix's scale, so a negative size
    // mirrors the glyph through the text-space origin — the text comes out
    // rotated 180°, and the pen marches leftward. Callers must be explicit
    // about which frame they are in (#970):
    //
    //   * TEXT-MATRIX frame (pen advances, TJ adjustments) — use this value
    //     SIGNED. The leftward march is the effect the spec describes.
    //   * GLYPH frame (SKFont size, cursor offsets inside the concat'd text
    //     rendering matrix) — use Math.Abs, because
    //     CreateTextRenderingMatrix already carries the sign as a basis flip.
    //     An SKFont built at a negative size draws nothing at all, which is
    //     what made pdfium's text_form_negative_fontsize.pdf come out with no
    //     page text while mutool, pdftocairo, pdftoppm and Ghostscript all
    //     drew it mirrored.
    private float GetEffectiveFontSize() => _textState.FontSize * ComputeTextMatrixYScale();

    /// <summary>
    /// −1 when <c>Tf</c> was given a negative size, +1 otherwise. The
    /// mirroring half of a negative font size lives in
    /// <see cref="CreateTextRenderingMatrix"/>; this is what the glyph-frame
    /// call sites multiply back in when they hand a value to the text matrix.
    /// </summary>
    private float GetFontSizeSign() => _textState.FontSize < 0f ? -1f : 1f;

    /// <summary>
    /// The text matrix's Y-axis scale magnitude -- sqrt(Tm.c^2 + Tm.d^2).
    /// Tc/Tw (character/word spacing) are already in unscaled text-space
    /// units per PDF spec 9.4.3 and must NOT be scaled by font size; they
    /// are scaled by this instead, to land in the same pre-xyRatio canvas
    /// frame effectiveSize (= FontSize * this) puts the glyph-width term in.
    /// Shared by every per-glyph cursor-advance site in this file so they
    /// can't drift from each other the way two of them once did.
    /// </summary>
    private float ComputeTextMatrixYScale()
    {
        var c = _textState.TextMatrixC;
        var d = _textState.TextMatrixD;
        var yScale = (float)Math.Sqrt(c * c + d * d);
        return yScale < 1e-6f ? 1f : yScale;
    }

    // Horizontal-to-vertical aspect ratio of the text matrix. Most PDFs use a
    // uniform Tm (X-scale == Y-scale) so this is 1. When they don't — e.g. a
    // condensed heading like SCOTUS's `14.2001 0 0 15 ... Tm` for SUPREME COURT
    // — glyphs must render horizontally squeezed by this ratio and advance
    // must scale by this ratio too, otherwise accumulated per-glyph error
    // shows up as mid-word gaps.
    private float GetTextMatrixXYRatio()
    {
        var a = _textState.TextMatrixA;
        var b = _textState.TextMatrixB;
        var c = _textState.TextMatrixC;
        var d = _textState.TextMatrixD;
        var xScale = (float)Math.Sqrt(a * a + b * b);
        var yScale = (float)Math.Sqrt(c * c + d * d);
        if (xScale < 1e-6f || yScale < 1e-6f) return 1f;
        return xScale / yScale;
    }

    private SKMatrix CreateTextRenderingMatrix(float x, float y, float horizontalScale, float ySign)
    {
        var a = _textState.TextMatrixA;
        var b = _textState.TextMatrixB;
        var c = _textState.TextMatrixC;
        var d = _textState.TextMatrixD;
        var yScale = (float)Math.Sqrt(c * c + d * d);
        if (yScale < 1e-6f)
            yScale = 1f;

        // The existing draw path handles the PDF-vs-Skia vertical glyph
        // direction through ySign. Preserve that behavior by removing only
        // the Tm.d sign from the normalized text-matrix Y basis here.
        var verticalSign = d >= 0 ? 1f : -1f;
        var basisA = a / yScale;
        var basisB = b / yScale;
        var basisC = c / (yScale * verticalSign);
        var basisD = d / (yScale * verticalSign);

        // A NEGATIVE Tf SIZE MIRRORS THE GLYPH THROUGH THE TEXT-SPACE ORIGIN
        // (§9.3.1, §9.4.4: the size scales the text rendering matrix, sign
        // included). Flipping BOTH basis vectors is that point reflection —
        // the text reads rotated 180°, which is what every reference renderer
        // draws for pdfium's text_form_negative_fontsize.pdf. Carrying it here
        // rather than at each draw call means the simple, byte-cmap and CID
        // paths all inherit it, and it keeps the SKFont size positive (a
        // negative SKFont size draws nothing). #970
        var sizeSign = GetFontSizeSign();

        return new SKMatrix(
            basisA * horizontalScale * sizeSign,
            basisC * ySign * sizeSign,
            x,
            basisB * horizontalScale * sizeSign,
            basisD * ySign * sizeSign,
            y,
            0,
            0,
            1);
    }

    /// <summary>
    /// The pen origin with the text rise applied. §9.4.4 puts Trise in the text
    /// rendering matrix, <c>[Tfs·Th 0 0 Tfs 0 Trise] × Tm</c>, so the rise is a
    /// text-space offset that Tm scales: <c>(e + Ts·c, f + Ts·d)</c>, the walker's
    /// formula. Adding Ts to f in user space raised a <c>4 Ts</c> run under a
    /// 10× Tm by 4 pt where mutool, poppler and the walker raise it 40 (#2125).
    /// </summary>
    private (float X, float Y) PenOriginWithRise() => (
        _textState.TextMatrixE + _textState.TextRise * _textState.TextMatrixC,
        _textState.TextMatrixF + _textState.TextRise * _textState.TextMatrixD);

    private void AdvanceTextMatrixX(float distance)
    {
        var a = _textState.TextMatrixA;
        var b = _textState.TextMatrixB;
        var xScale = (float)Math.Sqrt(a * a + b * b);
        if (xScale < 1e-6f)
        {
            _textState.TextMatrixE += distance;
            return;
        }

        _textState.TextMatrixE += distance * (a / xScale);
        _textState.TextMatrixF += distance * (b / xScale);
    }

    // Vertical-writing counterpart of AdvanceTextMatrixX: moves the pen along
    // the text matrix's normalized Y basis (c, d). Distances are already
    // scaled by effectiveSize (which carries the Tm Y scale), matching how
    // AdvanceTextMatrixX receives X-basis distances. #515
    private void AdvanceTextMatrixY(float distance)
    {
        var c = _textState.TextMatrixC;
        var d = _textState.TextMatrixD;
        var yScale = (float)Math.Sqrt(c * c + d * d);
        if (yScale < 1e-6f)
        {
            _textState.TextMatrixF += distance;
            return;
        }

        _textState.TextMatrixE += distance * (c / yScale);
        _textState.TextMatrixF += distance * (d / yScale);
    }

    internal static SKTypeface GetTypeface(
        string baseFont,
        bool suppressSyntheticStyleForMissingType0 = false,
        IEnumerable<int>? requiredCodePoints = null,
        SubstituteFontTraits? traits = null)
    {
        // PDF subset fonts wear a 6-letter+'+' prefix (e.g. GFEDCB+MyriadPro-Semibold).
        // Strip it before matching — otherwise even "ZapfDingbats" subsets fall
        // through to Sans-Serif and the glyphs come out as missing-glyph boxes.
        var bareName = StripSubsetPrefix(baseFont);

        var style = SKFontStyle.Normal;
        if (traits is { } t)
        {
            // #2241: a simple font's descriptor and name together (SubstituteFontTraits).
            style = t.Bold && t.Italic ? SKFontStyle.BoldItalic
                : t.Bold ? SKFontStyle.Bold
                : t.Italic ? SKFontStyle.Italic
                : SKFontStyle.Normal;
        }
        else if (!suppressSyntheticStyleForMissingType0)
        {
            if ((bareName.Contains("Bold") || bareName.Contains("Medi"))
                && (bareName.Contains("Italic") || bareName.Contains("Oblique") || bareName.Contains("Ital")))
                style = SKFontStyle.BoldItalic;
            else if (bareName.Contains("Bold") || bareName.Contains("Semibold") || bareName.Contains("Medium") || bareName.Contains("Medi"))
                style = SKFontStyle.Bold;
            else if (bareName.Contains("Italic") || bareName.Contains("Oblique") || bareName.Contains("Ital"))
                style = SKFontStyle.Italic;
        }

        // Match standard PDF base fonts. Allow both exact and prefix matches so
        // family-named subsets ("ZapfDingbatsStd", "MyriadPro-Semibold", etc.)
        // route to the right system substitute.
        string family;
        BundledStandardFonts.Family? bundledFamily = null;
        if (Starts(bareName, "Helvetica")
            || Starts(bareName, "Arial")
            || Starts(bareName, "NimbusSanL"))
        {
            family = "Helvetica";
            bundledFamily = BundledStandardFonts.Family.Helvetica;
        }
        else if (Starts(bareName, "Times")
                 || Starts(bareName, "NimbusRomNo9L")
                 || Starts(bareName, "Bookman"))
        {
            family = "Times New Roman";
            bundledFamily = BundledStandardFonts.Family.Times;
        }
        else if (Starts(bareName, "Courier")
                 || Starts(bareName, "NimbusMonL")
                 || Starts(bareName, "CMTT"))
        {
            family = "Courier New";
            bundledFamily = BundledStandardFonts.Family.Courier;
        }
        else if (Starts(bareName, "Symbol"))
            family = "Symbol";
        else if (bareName.Contains("Dingbat") || bareName.Contains("Wingding"))
            return GetTypefaceWithGlyphCoverage(
                style,
                ['✔', '✘', '♠', '♥', '♦', '♣'],
                "Zapf Dingbats",
                "ZapfDingbats",
                "Apple Symbols",
                "Noto Sans Symbols2",
                "Noto Sans Symbols",
                "Segoe UI Symbol",
                "OpenSymbol",
                "Symbola",
                "DejaVu Sans");
        else if (traits is { Symbolic: false } && InstalledFamilyFace(bareName, style, requiredCodePoints) is { } installed)
            return installed;
        else if (IsCondensedFontName(bareName) || traits is { Symbolic: false, Condensed: true })
            return GetTypefaceWithGlyphCoverage(
                style,
                ['A', 'a', 'e', 'i', 'n', 't'],
                "Avenir Next Condensed",
                "Arial Narrow",
                "Helvetica Condensed",
                "Helvetica Neue Condensed",
                "Liberation Sans Narrow",
                "Nimbus Sans Narrow",
                "Noto Sans Condensed",
                "DejaVu Sans Condensed",
                "Arial");
        else if (traits is { Symbolic: false } textTraits)
        {
            // #2241: an unknown text family takes the standard face of its class
            // (ISO 32000-2 §9.8.2 FixedPitch and Serif flags), through the same
            // system-or-bundled choice as the standard fonts, so the substitute is
            // a Helvetica-, Times- or Courier-metric face on every OS. Each glyph
            // is then fitted to its /Widths entry (SubstituteGlyphScale).
            (family, bundledFamily) = textTraits.FixedPitch ? ("Courier New", BundledStandardFonts.Family.Courier)
                : textTraits.Serif ? ("Times New Roman", BundledStandardFonts.Family.Times)
                : ("Helvetica", BundledStandardFonts.Family.Helvetica);
        }
        else
            family = "Sans-Serif";

        var system = GetTypefaceFromFamily(family, style);
        system = PreferClassicFace(family, system, style, (name, st) =>
        {
            var face = GetTypefaceFromFamily(name, st);
            return (face, face.FamilyName);
        });
        if (bundledFamily == null || suppressSyntheticStyleForMissingType0)
            return system;

        return ChooseStandardFace(bundledFamily.Value, system, style, requiredCodePoints);
    }

    /// <summary>
    /// #2191: a Latin standard font keeps the system face when the system has an
    /// accepted match for its family, and falls back to the bundled Liberation face
    /// when it does not, unless the font can reach a character the bundled face
    /// lacks (the system cascade may draw it). Not used for a missing Type0 font: it
    /// is not a standard font, and its text is often outside Latin.
    /// </summary>
    internal static SKTypeface ChooseStandardFace(
        BundledStandardFonts.Family family,
        SKTypeface system,
        SKFontStyle style,
        IEnumerable<int>? requiredCodePoints)
    {
        if (BundledStandardFonts.IsAcceptedSystemMatch(family, system.FamilyName))
            return system;

        var bold = style.Weight >= (int)SKFontStyleWeight.Bold;
        var italic = style.Slant != SKFontStyleSlant.Upright;
        var bundled = BundledStandardFonts.Get(family, bold, italic);
        if (bundled == null
            || (requiredCodePoints != null && !BundledStandardFonts.Covers(bundled, requiredCodePoints)))
            return system;

        // The rejected system face is not disposed: SkiaSharp hands back the same
        // wrapper for a typeface the platform caches, which another font may be
        // drawing with.
        return bundled;
    }

    /// <summary>
    /// The characters a non-embedded simple font can produce: its encoding table
    /// (a /Differences dictionary, or the named base encoding) and its /ToUnicode
    /// values. Null when the font uses its built-in StandardEncoding, which the
    /// bundled faces cover (#2191).
    /// </summary>
    private static IEnumerable<int>? CodePointsReachableBy(
        char[]? codeToUnicode,
        string? encodingName,
        IReadOnlyDictionary<int, string>? toUnicodeMap)
    {
        var table = codeToUnicode
            ?? (encodingName != null && encodingName != "StandardEncoding"
                ? BuildBaseEncodingTable(encodingName)
                : null);
        if (table == null && (toUnicodeMap == null || toUnicodeMap.Count == 0))
            return null;

        var codePoints = new HashSet<int>();
        if (table != null)
        {
            foreach (var c in table)
            {
                if (c != '\0')
                    codePoints.Add(c);
            }
        }

        if (toUnicodeMap != null)
        {
            foreach (var text in toUnicodeMap.Values)
            {
                foreach (var rune in text.EnumerateRunes())
                    codePoints.Add(rune.Value);
            }
        }

        return codePoints;
    }

    private static Dictionary<string, string>? _installedFamilies;

    /// <summary>
    /// #2522: builds the installed-family table on a background thread, so the
    /// first page that names a non-embedded font does not enumerate the system's
    /// fonts inside its render. The app calls this once at start-up; a render
    /// that needs the table before it is ready builds it, or waits for this one
    /// under the same lock, as it did before. Reads local font files only.
    /// </summary>
    internal static void WarmInstalledFontFamiliesInBackground()
        => ThreadPool.UnsafeQueueUserWorkItem(
            static _ =>
            {
                try
                {
                    lock (_typefaceLoadLock)
                        LoadInstalledFamiliesLocked();
                }
                catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
                {
                    // The render builds the table itself on first use.
                }
            },
            state: null);

    /// <summary>The installed-family table; the caller holds <c>_typefaceLoadLock</c>.</summary>
    private static Dictionary<string, string> LoadInstalledFamiliesLocked()
    {
        if (_installedFamilies != null)
            return _installedFamilies;

        var families = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var family in SKFontManager.Default.GetFontFamilies())
            families.TryAdd(NormalizeFamilyName(family), family);
        _installedFamilies = families;
        return families;
    }

    /// <summary>
    /// #2241: the installed face of the family a non-embedded font names
    /// (<c>Verdana,Bold</c> → Verdana Bold), matched on the family part of the
    /// base name with spaces and case ignored, in the requested weight and slant.
    /// Null when no installed family has that name or it lacks the style, and the
    /// caller synthesises a substitute from the descriptor. Layout does not depend
    /// on it: glyphs are placed at the PDF's /Widths whichever face draws them.
    /// </summary>
    private static SKTypeface? InstalledFamilyFace(string bareName, SKFontStyle style, IEnumerable<int>? requiredCodePoints)
    {
        var cut = bareName.IndexOfAny([',', '-']);
        var wanted = NormalizeFamilyName(cut > 0 ? bareName[..cut] : bareName);
        if (wanted.Length == 0)
            return null;

        SKTypeface? typeface;
        lock (_typefaceLoadLock)
        {
            if (!LoadInstalledFamiliesLocked().TryGetValue(wanted, out var installedName))
                return null;

            // A rejected face is not disposed: SkiaSharp may hand back a cached wrapper.
            typeface = SKTypeface.FromFamilyName(installedName, style);
            if (typeface == null
                || NormalizeFamilyName(typeface.FamilyName) != wanted
                || (style.Weight >= (int)SKFontStyleWeight.SemiBold) != (typeface.FontWeight >= (int)SKFontStyleWeight.SemiBold)
                || (style.Slant != SKFontStyleSlant.Upright) != (typeface.FontSlant != SKFontStyleSlant.Upright))
                return null;
        }

        // Outside the lock: Covers takes the font-manager lock itself.
        return requiredCodePoints == null || BundledStandardFonts.Covers(typeface, requiredCodePoints) ? typeface : null;
    }

    private static string NormalizeFamilyName(string name)
        => name.Replace(" ", "", StringComparison.Ordinal).ToLowerInvariant();

    private static bool IsCondensedFontName(string fontName)
        => fontName.Contains("Condensed", StringComparison.OrdinalIgnoreCase)
           || fontName.Contains("Compressed", StringComparison.OrdinalIgnoreCase)
           || fontName.Contains("Narrow", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Poppler on macOS draws Apple's classic "Times"/"Courier" for the standard fonts,
    /// so ask for those before "Times New Roman"/"Courier New". Skia silently substitutes
    /// when a family is absent, so only a face whose reported family name really is the classic
    /// family counts; otherwise <paramref name="system"/> (the "... New" face) stays.
    /// <paramref name="lookup"/> is the font-manager query, injectable for tests.
    /// </summary>
    internal static SKTypeface PreferClassicFace(
        string family,
        SKTypeface system,
        SKFontStyle style,
        Func<string, SKFontStyle, (SKTypeface Face, string? FamilyName)> lookup)
    {
        var classic = family switch
        {
            "Times New Roman" => "Times",
            "Courier New" => "Courier",
            _ => null,
        };
        if (classic == null)
            return system;

        var (face, familyName) = lookup(classic, style);
        return string.Equals(familyName, classic, StringComparison.OrdinalIgnoreCase) ? face : system;
    }

    private static SKTypeface GetTypefaceFromFamily(string family, SKFontStyle style)
    {
        lock (_typefaceLoadLock)
        {
            return SKTypeface.FromFamilyName(family, style) ?? SKTypeface.Default;
        }
    }

    private static SKTypeface GetTypefaceWithGlyphCoverage(
        SKFontStyle style,
        char[] requiredGlyphs,
        params string[] familyNames)
    {
        lock (_typefaceLoadLock)
        {
            foreach (var familyName in familyNames)
            {
                var typeface = SKTypeface.FromFamilyName(familyName, style);
                if (typeface == null)
                    continue;

                if (HasGlyphCoverage(typeface, requiredGlyphs))
                    return typeface;

                typeface.Dispose();
            }

            return SKTypeface.FromFamilyName("Sans-Serif", style) ?? SKTypeface.Default;
        }
    }

    private static bool HasGlyphCoverage(SKTypeface typeface, IReadOnlyList<char> chars)
    {
        using var font = new SKFont(typeface, 12f);
        foreach (var c in chars)
        {
            if (font.GetGlyph(c) == 0)
                return false;
        }

        return true;
    }

    private static bool Starts(string s, string prefix) =>
        s.StartsWith(prefix, StringComparison.Ordinal);

    private void TextMove(double tx, double ty)
    {
        // PDF spec 9.4.2: Td's (tx, ty) are in UNSCALED text space units; the
        // new text matrix is [1 0 0 1 tx ty] × TextLineMatrix. The translation
        // lives in the right-hand side, so after composition:
        //   new_e = a*tx + c*ty + e
        //   new_f = b*tx + d*ty + f
        // Previously we added tx/ty directly to device-space e/f, which under
        // any Tm scale (e.g. `1 Tf` + `10.02 0 0 10.02 Tm`) produced line
        // breaks ~10x too small and pulled subsequent text up under the
        // previous line.
        var a = _textState.TextMatrixA;
        var b = _textState.TextMatrixB;
        var c = _textState.TextMatrixC;
        var d = _textState.TextMatrixD;
        var dx = a * tx + c * ty;
        var dy = b * tx + d * ty;
        _textState.TextMatrixE = _textState.LineMatrixE + (float)dx;
        _textState.TextMatrixF = _textState.LineMatrixF + (float)dy;
        _textState.LineMatrixE = _textState.TextMatrixE;
        _textState.LineMatrixF = _textState.TextMatrixF;
    }

    private void SetTextMatrix(double a, double b, double c, double d, double e, double f)
    {
        _textState.TextMatrixA = (float)a;
        _textState.TextMatrixB = (float)b;
        _textState.TextMatrixC = (float)c;
        _textState.TextMatrixD = (float)d;
        _textState.TextMatrixE = (float)e;
        _textState.TextMatrixF = (float)f;
        _textState.LineMatrixE = (float)e;
        _textState.LineMatrixF = (float)f;
    }

    private void TextNewLine()
    {
        // T* operator: Move to start of next line using leading
        TextMove(0, -_textState.TextLeading);
    }

    private void ShowText(PdfString? text)
    {
        if (text == null || text.Bytes.Length == 0) return;
        ShowTextBytes(text.Bytes);
    }

    private void ShowTextBytes(byte[] bytes)
    {
        if (bytes.Length == 0) return;
        MarkClipGlyphShown();
        var outerOffsets = _walkedGlyphOffsets;
        _walkedGlyphOffsets = TakeWalkedRun(bytes.Length);
        try
        {
            if (_currentFont?.IsType3 == true)
                RenderType3Bytes(bytes);
            else if (_currentFont?.IsType0 == true)
                RenderCidBytes(bytes);
            else
                RenderText(DecodeTextBytes(bytes), bytes);
        }
        finally
        {
            _walkedGlyphOffsets = outerOffsets;
        }
    }

    /// <summary>
    /// Glyph <paramref name="index"/>'s pen in the glyph frame, where the walker put it (#2386
    /// step 4): text space x through the rendering matrix's normalised basis,
    /// <c>u = tx · |Tm y| / (Th · sign Tfs)</c>. False when the walker laid out no run for this
    /// string or laid it out with another glyph count; the caller keeps its own advance.
    /// </summary>
    private bool TryWalkedCursor(int index, int glyphCount, float sizeSign, out float cursor)
    {
        cursor = 0f;
        var offsets = _walkedGlyphOffsets;
        var th = _textState.HorizontalScale / 100f;
        if (offsets == null || offsets.Length != glyphCount || Math.Abs(th) < 1e-6f)
            return false;
        cursor = (float)(offsets[index] * ComputeTextMatrixYScale() / (th * sizeSign));
        return true;
    }

    private void ShowTextArray(PdfArray? array)
    {
        // TJ operator: array of strings and position adjustments.
        if (array == null)
            return;

        foreach (var operand in array)
        {
            if (operand is PdfString text)
            {
                ShowText(text);
            }
            else if (operand.TryGetNumber(out var adjustment))
            {
                var effectiveSize = GetEffectiveFontSize();
                if (_currentFont?.IsType0 == true && _currentFont.CidIsVertical)
                {
                    // Vertical writing: the TJ number is subtracted from the
                    // VERTICAL coordinate (§9.4.3), with no Th. effectiveSize
                    // already carries the Tm Y scale AdvanceTextMatrixY expects.
                    var yOffset = (float)(-adjustment * effectiveSize / 1000.0);
                    AdvanceTextMatrixY(yOffset);
                }
                else
                {
                    // TJ position adjustment is in thousandths of text-space units,
                    // which map to device-space X via the text matrix's X-scale
                    // (not Y-scale). For non-uniform Tm (e.g. SCOTUS "SUPREME COURT"
                    // with 14.2001/15 ratio), using yScale instead of xScale
                    // compounds a ~6% per-glyph error into visible mid-word gaps.
                    var xyRatio = GetTextMatrixXYRatio();
                    var xOffset = (float)(-adjustment * effectiveSize / 1000.0) * xyRatio;
                    AdvanceTextMatrixX(xOffset * _textState.HorizontalScale / 100.0f);
                }
            }
        }
    }

    private void RenderText(string text, byte[]? sourceBytes = null)
    {
        if (!_inTextBlock || _currentFont?.Typeface == null)
            return;
        var currentFont = _currentFont!;

        // GLYPH FRAME from here down: everything below draws inside the matrix
        // CreateTextRenderingMatrix builds, and that matrix already carries the
        // sign of a negative Tf size as a basis flip (#970). So the magnitude
        // is what the SKFont and the local cursor want; sizeSign is multiplied
        // back in only where a value leaves for the TEXT-MATRIX frame.
        var sizeSign = GetFontSizeSign();
        var effectiveSize = Math.Abs(GetEffectiveFontSize());
        var xyRatio = GetTextMatrixXYRatio();
        var mode = _textState.RenderMode;
        var fillText = TextRenderModeFills(mode);
        var strokeText = TextRenderModeStrokes(mode);
        var clipText = TextRenderModeAddsClip(mode);
        var fillWithPattern = fillText && CurrentFillPatternName != null;
#pragma warning disable CA2000 // #2363: disposed at the end of the run
        SKPath? localFillPatternPath = fillWithPattern ? new SKPath() : null;
#pragma warning restore CA2000
        // #2229: a pattern stroke collects the glyph outlines and strokes them
        // through the pattern after the run, as a pattern fill does.
#pragma warning disable CA2000 // #2363: disposed at the end of the run
        SKPath? localStrokePatternPath = strokeText && CurrentStrokePatternName != null ? new SKPath() : null;
#pragma warning restore CA2000

        // SkiaSharp 3 separated SKPaint and SKFont — draw calls now take
        // both arguments rather than a paint that wraps a font.
        using var font = CreateTextFont(currentFont.Typeface!, effectiveSize);
        using var fillPaint = CreateTextPaint(SKPaintStyle.Fill, CurrentFillColor, CurrentFillAlpha);
        using var strokePaint = CreateTextPaint(SKPaintStyle.Stroke, CurrentStrokeColor, CurrentStrokeAlpha);
        using var measurePaint = new SKPaint { IsAntialias = _options.AntiAlias };
        using var strokeDash = CreateDashEffect();
        if (strokeDash != null)
            strokePaint.PathEffect = strokeDash;

        // Calculate position in PDF coordinates
        var (x, y) = PenOriginWithRise();

        // The canvas has been transformed with Scale(scale, -scale) to flip
        // Y for paths. Un-flip for text. When the text matrix has non-uniform
        // X/Y scaling, squeeze glyphs horizontally to match the X-scale.
        //
        // For Y direction, follow the *sign* of Tm.d:
        //   d > 0 (typical PDF, Y-up text-space) → -1 cancels outer Y-flip
        //   d < 0 (browser-style Tm `1 0 0 -1`, e.g. WeasyPrint, Word, Word-derived
        //         and most CJK-producing toolchains) → +1 keeps Skia's natural
        //         Y-down glyph drawing, which the outer flip turns into Y-up
        //         on screen exactly as the PDF intends.
        // Without this, browser-flipped text (and most CJK) renders upside-down.
        //
        // Per PDF 32000-2 §9.4.4 the text rendering matrix multiplies the
        // X axis by Th (= Tz / 100). Tz=100 is the default and the no-op,
        // but conformance fixtures use Tz=300, Tz=30000 etc. to test wide
        // / condensed text. Without folding Th into this Scale the glyph
        // itself is drawn at native width while the cursor advances by
        // Th×width, leaving microscopic letters with huge gaps between
        // them (visible as excise rendering only ~5% of the expected pixel
        // count on TWG A001 / 6-1-12-t02 fixtures).
        float ySign = _textState.TextMatrixD >= 0 ? -1f : 1f;
        float th = _textState.HorizontalScale / 100.0f;
        // A clip-only Type 3 glyph pass (Tr 7, #514) executes the CharProc
        // for coverage only — nested text it shows must not mark the page.
        if (!IsOptionalContentSuppressed && !_type3ClipOnlyPass)
        {
            _canvas.Save();
            var textMatrix = CreateTextRenderingMatrix(x, y, th, ySign);
            _canvas.Concat(in textMatrix);

            bool drawWithPdfWidths =
                !currentFont.HasEmbeddedProgram &&
                currentFont.Widths != null &&
                sourceBytes != null &&
                text.Length == sourceBytes.Length;
            // Embedded and looked up by Unicode, with /Widths: glyph ids to place at /Widths (#2195).
            var unicodeGidsAtPdfWidths = drawWithPdfWidths || currentFont.ByteToGlyph != null
                ? null
                : TryGetGlyphIdsForPdfWidths(text, sourceBytes, currentFont, font);
            // A font with no /Widths drew the string at its own advances. When the walker laid
            // it out glyph for glyph, draw the glyphs at the walker's pens instead (#2386).
            if (!drawWithPdfWidths && unicodeGidsAtPdfWidths == null && currentFont.ByteToGlyph == null
                && sourceBytes != null && _walkedGlyphOffsets?.Length == text.Length
                && text.Length == sourceBytes.Length)
            {
                unicodeGidsAtPdfWidths = font.GetGlyphs(text);
            }

            if (drawWithPdfWidths)
            {
                // Walk the bytes in lock-step with the decoded characters,
                // drawing each glyph at the cumulative PDF-/Widths position
                // *plus* the character/word spacing the PDF asked for.
                // Visible layout matches what the PDF author authored
                // against Times/Helvetica, regardless of the system font we
                // substituted for the actual glyphs.
                //
                // Per PDF spec 9.4.3 (equation for horizontal displacement):
                //   tx = ((w0/1000) * Tfs + Tc + (b == 0x20 ? Tw : 0)) * Th
                // Tc and Tw are ALREADY in unscaled text-space units -- same
                // units as Tfs itself -- and are added AFTER the glyph-width
                // term is scaled by Tfs, never scaled by Tfs a second time.
                // (This file previously scaled the whole sum, including Tc/Tw,
                // by effectiveSize here -- a real bug caught by a mutool
                // differential test, since fixed. The ByteToGlyph branch
                // below already had this right; see its longer comment.)
                //
                // We're inside a canvas that's already been scaled by xyRatio
                // for the X axis, so cursor is in the pre-xyRatio frame, and
                // by Scale(xyRatio, -1) -- the outer Scale already folded Th
                // into the canvas X axis, so cursor advances in the *pre-Th*
                // frame. Tc/Tw are scaled by the text matrix's Y-axis scale
                // (yScale) rather than by effectiveSize, to land in that same
                // frame -- consistent with effectiveSize itself being
                // fontSize*yScale (GetEffectiveFontSize), and with how the
                // ByteToGlyph branch below computes it.
                float cursor = 0f;
                float tc = _textState.CharSpacing;
                float tw = _textState.WordSpacing;
                var spacingYScale = ComputeTextMatrixYScale();
#pragma warning disable CA2000 // #2363: disposed at the end of the run
                SKPath? localClipPath = clipText ? new SKPath() : null;
#pragma warning restore CA2000
                for (int i = 0; i < sourceBytes!.Length; i++)
                {
                    if (TryWalkedCursor(i, sourceBytes.Length, sizeSign, out var walkedCursor))
                        cursor = walkedCursor;
                    var glyphText = text[i].ToString();
                    var glyphIndex = i;
                    int idx = sourceBytes[i] - currentFont.FirstChar;
                    float w = idx >= 0 && idx < currentFont.Widths!.Length
                        ? currentFont.Widths[idx]
                        : currentFont.MissingWidth;
                    // #2208: a code that names no glyph decodes to a control
                    // character or U+FFFD. It is .notdef, and the substitute's
                    // .notdef (a box in macOS Times) is not the PDF's: mutool,
                    // Ghostscript and pdftocairo draw nothing. Advance only.
                    if (IsNotdefText(text[i]))
                    {
                        cursor += (w / 1000f) * effectiveSize
                            + (tc + (sourceBytes[i] == 0x20 ? tw : 0f)) * spacingYScale * sizeSign;
                        continue;
                    }
                    var pdfGlyphWidth = Math.Max(0f, (w / 1000f) * effectiveSize);
                    // #1502: the substitute glyph's ADVANCE width is a poor
                    // proxy for how wide it actually looks — a symbol-font
                    // substitute (e.g. ZapfDingbats -> a system "Symbols"
                    // face) can carry generous side bearings on some glyphs
                    // (♥, ♣) and tight ones on others (♠, ♦) that have
                    // nothing to do with the shape's visual size, so squeezing
                    // by advance alone compressed only the wide-sidebearing
                    // glyphs. The glyph's own INK bounds (the same outline
                    // FillTextUsingGlyphPath below actually draws) is the
                    // right measure of "how wide does this glyph look" — fall
                    // back to advance width only when there is no usable
                    // outline (e.g. a space).
                    var naturalAdvanceWidth = font.MeasureText(glyphText, measurePaint);
                    var glyphOutlineForWidth = GetCachedGlyphOutline(font, currentFont.Typeface!, glyphText);
                    // #2196: never the WIDER of the two. An italic text glyph's ink overhangs its
                    // advance on purpose (Times-Italic "f" descends left and swashes right), so
                    // squeezing by ink alone pressed it into a vertical bar. Taking the smaller
                    // keeps #1502's symbol case (ink narrower than a generous advance) and never
                    // squeezes a glyph more than its advance requires.
                    var naturalGlyphWidth = glyphOutlineForWidth is { IsEmpty: false } outline
                        ? Math.Min(outline.TightBounds.Width, naturalAdvanceWidth > 0f ? naturalAdvanceWidth : float.MaxValue)
                        : naturalAdvanceWidth;
                    var fallbackGlyphScale = SubstituteGlyphScale(
                        pdfGlyphWidth, naturalAdvanceWidth, naturalGlyphWidth, currentFont.FitGlyphsToWidths);

                    PlacedGlyph[] OneGlyph() => [new PlacedGlyph(
                        font.GetGlyphs(glyphText)[0], new SKPoint(cursor, 0), fallbackGlyphScale,
                        _shownText?.Count == sourceBytes.Length ? _shownText[glyphIndex] : glyphText)];

                    if (fillText)
                    {
                        if (fillWithPattern)
                        {
                            var glyphPath = GetCachedGlyphOutline(font, currentFont.Typeface!, glyphText);
                            AddScaledGlyphPath(localFillPatternPath, glyphPath, cursor, fallbackGlyphScale);
                        }
                        else
                        {
                            // #710: fill from the outline path, not the
                            // platform glyph mask (see FillTextUsingGlyphPath).
                            using var fillGlyphPath = BuildScaledGlyphPath(font, currentFont.Typeface!, glyphText, cursor, fallbackGlyphScale);
                            FillTextUsingGlyphPath(
                                fillGlyphPath, fillPaint,
                                () => DrawFallbackGlyph(glyphText, cursor, fallbackGlyphScale, font, fillPaint),
                                font, OneGlyph);
                        }
                    }
                    if (strokeText && localStrokePatternPath != null)
                        AddScaledGlyphPath(localStrokePatternPath, GetCachedGlyphOutline(font, currentFont.Typeface!, glyphText), cursor, fallbackGlyphScale);
                    else if (strokeText && _canvas.IsCollecting)
                        StrokeGlyphsOnPaper(OneGlyph(), font, strokePaint);
                    else if (strokeText)
                        RenderWithCurrentSoftMask(
                            () => DrawFallbackGlyph(glyphText, cursor, fallbackGlyphScale, font, strokePaint),
                            strokePaint);
                    if (localClipPath != null)
                    {
                        var glyphPath = GetCachedGlyphOutline(font, currentFont.Typeface!, glyphText);
                        if (glyphPath != null && !glyphPath.IsEmpty)
                        {
                            using var transformedGlyphPath = new SKPath();
                            var glyphMatrix = new SKMatrix(
                                fallbackGlyphScale, 0, cursor,
                                0, 1, 0,
                                0, 0, 1);
                            glyphPath.Transform(glyphMatrix, transformedGlyphPath);
                            localClipPath.AddPath(transformedGlyphPath, SKPathAddMode.Append);
                        }
                    }

                    // sizeSign on the SPACING term only: the glyph-width term
                    // is already in the mirrored frame, while Tc/Tw are added
                    // after the Tfs multiply in §9.4.4 and so keep pushing in
                    // the text's nominal direction. No-op when Tf is positive.
                    // Tc/Tw are scaled by spacingYScale, NOT effectiveSize --
                    // see the comment above this block.
                    float spacing = (tc + (sourceBytes[i] == 0x20 ? tw : 0f)) * spacingYScale;
                    cursor += (w / 1000f) * effectiveSize + spacing * sizeSign;
                }
                AddPendingTextClipPath(localClipPath, x, y, th, ySign);
                localClipPath?.Dispose();
            }
            else if ((currentFont.ByteToGlyph != null && sourceBytes != null) || unicodeGidsAtPdfWidths != null)
            {
                // The active typeface's cmap is byte-coded (Mac Roman / format-0)
                // and Skia's shaper can't read it. Look each PDF byte code up in
                // the parsed cmap and dispatch via SKTextBlob with explicit
                // glyph IDs (SkiaSharp 3 dropped the DrawText(byte[], …)
                // overload — SKTextBlob is the supported entry point).
                // Without this branch every glyph would render as .notdef and
                // the page would be blank.
                //
                // #2195/#2175: an embedded font found by Unicode takes this branch too
                // whenever the PDF gives /Widths, so its glyphs sit at the /Widths
                // positions the cursor advances by, not at the program's own advances.
                var gids = currentFont.ByteToGlyph != null && sourceBytes != null
                    ? BuildGlyphIds(sourceBytes, currentFont.ByteToGlyph)
                    : unicodeGidsAtPdfWidths!;

                var positions = BuildSimpleGlyphPositions(sourceBytes!, gids.Length, currentFont,
                    new SimpleTextLayoutFrame(effectiveSize, sizeSign, xyRatio));
                using var blob = positions != null
                    ? BuildPositionedGlyphBlob(gids, positions, font)
                    : BuildGlyphBlob(gids, font);
                if (blob != null)
                {
                    if (fillText && fillWithPattern)
                    {
                        using var localPath = positions != null
                            ? BuildGlyphIdTextPath(gids, positions, currentFont.Typeface!, font)
                            : BuildGlyphIdTextPath(gids, currentFont.Typeface!, font, measurePaint);
                        if (localPath != null && !localPath.IsEmpty)
                            localFillPatternPath!.AddPath(localPath, SKPathAddMode.Append);
                    }
                    else if (fillText)
                    {
                        // #710: fill from the outline path, not the platform
                        // glyph mask (see FillTextUsingGlyphPath).
                        using var fillGlyphPath = positions != null
                            ? BuildGlyphIdTextPath(gids, positions, currentFont.Typeface!, font)
                            : BuildGlyphIdTextPath(gids, currentFont.Typeface!, font, measurePaint);
                        var blobToFill = blob;
                        FillTextUsingGlyphPath(
                            fillGlyphPath, fillPaint,
                            () => _canvas.DrawText(blobToFill, 0, 0, fillPaint),
                            font, () => Placed(gids, positions, null, font));
                    }
                    if (strokeText && localStrokePatternPath != null)
                    {
                        using var localPath = positions != null
                            ? BuildGlyphIdTextPath(gids, positions, currentFont.Typeface!, font)
                            : BuildGlyphIdTextPath(gids, currentFont.Typeface!, font, measurePaint);
                        if (localPath != null && !localPath.IsEmpty)
                            localStrokePatternPath.AddPath(localPath, SKPathAddMode.Append);
                    }
                    else if (strokeText && _canvas.IsCollecting)
                        StrokeGlyphsOnPaper(Placed(gids, positions, null, font), font, strokePaint);
                    else if (strokeText)
                        RenderWithCurrentSoftMask(
                            () => _canvas.DrawText(blob, 0, 0, strokePaint),
                            strokePaint);
                }

                if (clipText)
                {
                    using var localClipPath = positions != null
                        ? BuildGlyphIdTextPath(gids, positions, currentFont.Typeface!, font)
                        : BuildGlyphIdTextPath(gids, currentFont.Typeface!, font, measurePaint);
                    AddPendingTextClipPath(localClipPath, x, y, th, ySign);
                }
            }
            else
            {
                if (fillText && fillWithPattern)
                {
                    var localPath = GetCachedGlyphOutline(font, currentFont.Typeface!, text);
                    if (localPath != null && !localPath.IsEmpty)
                        localFillPatternPath!.AddPath(localPath, SKPathAddMode.Append);
                }
                else if (fillText)
                {
                    // #710: fill from the outline path, not the platform
                    // glyph mask (see FillTextUsingGlyphPath).
                    var fillGlyphPath = GetCachedGlyphOutline(font, currentFont.Typeface!, text);
                    FillTextUsingGlyphPath(
                        fillGlyphPath, fillPaint,
                        () => _canvas.DrawText(text, 0, 0, font, fillPaint),
                        font, () => PageCanvas.Place(text, font));
                }
                if (strokeText && localStrokePatternPath != null)
                {
                    var localPath = GetCachedGlyphOutline(font, currentFont.Typeface!, text);
                    if (localPath != null && !localPath.IsEmpty)
                        localStrokePatternPath.AddPath(localPath, SKPathAddMode.Append);
                }
                else if (strokeText && _canvas.IsCollecting)
                    StrokeGlyphsOnPaper(PageCanvas.Place(text, font), font, strokePaint);
                else if (strokeText)
                    RenderWithCurrentSoftMask(
                        () => _canvas.DrawText(text, 0, 0, font, strokePaint),
                        strokePaint);
                if (clipText)
                {
                    var localClipPath = GetCachedGlyphOutline(font, currentFont.Typeface!, text);
                    AddPendingTextClipPath(localClipPath, x, y, th, ySign);
                }
            }

            _canvas.Restore();
            RenderTextPatternFill(localFillPatternPath, x, y, th, ySign);
            RenderTextPatternStroke(localStrokePatternPath, x, y, th, ySign);
        }

        localFillPatternPath?.Dispose();
        localStrokePatternPath?.Dispose();

        AdvanceSimpleTextMatrix(text, sourceBytes, currentFont, font, measurePaint,
            new SimpleTextLayoutFrame(effectiveSize, sizeSign, xyRatio));
    }

    /// <summary>
    /// Glyph ids for a simple embedded font drawn by Unicode, one per source byte, so the run
    /// can be placed at the PDF's /Widths (#2195). Null when the PDF gives no /Widths, when the
    /// decoded text is not one character per byte: those keep the whole-string draw.
    /// </summary>
    private static ushort[]? TryGetGlyphIdsForPdfWidths(
        string text, byte[]? sourceBytes, ResolvedRenderFont currentFont, SKFont font)
    {
        if (currentFont.Widths == null || sourceBytes == null || text.Length == 0
            || text.Length != sourceBytes.Length || !currentFont.HasEmbeddedProgram)
            return null;
        // A character the typeface lacks maps to glyph 0, exactly as the whole-string draw would
        // have drawn it; only its position changes.
        var gids = font.GetGlyphs(text);
        return gids.Length == text.Length ? gids : null;
    }

    private static bool TextRenderModeFills(int mode) => mode is 0 or 2 or 4 or 6;

    private static bool TextRenderModeStrokes(int mode) => mode is 1 or 2 or 5 or 6;

    private static bool TextRenderModeAddsClip(int mode) => mode is 4 or 5 or 6 or 7;

    private static SKFont CreateTextFont(SKTypeface typeface, float size)
    {
        return new SKFont(typeface, size)
        {
            Edging = SKFontEdging.Antialias,
            Hinting = SKFontHinting.Normal,
            LinearMetrics = true,
            Subpixel = true
        };
    }

    /// <summary>
    /// The horizontal scale that draws a substitute glyph in the space the PDF gives
    /// it. A text face (#2241) maps the glyph's advance onto its /Widths entry, wider
    /// or narrower: /Widths "shall be consistent with the actual widths given in the
    /// font program" (ISO 32000-2 §9.6.2.1), so the font the PDF names fills exactly
    /// that width, and a substitute must too or a wide face such as Verdana drawn in
    /// Helvetica shows gaps inside words. MuPDF and PDFium fit the same way. A symbol
    /// face is only narrowed, by the smaller of its ink and its advance (#1502).
    /// </summary>
    internal static float SubstituteGlyphScale(float pdfWidth, float advanceWidth, float inkOrAdvanceWidth, bool fitToWidth)
    {
        if (fitToWidth && pdfWidth > 0f && advanceWidth > 0f)
            return pdfWidth / advanceWidth;
        return pdfWidth > 0f && inkOrAdvanceWidth > 0f
            ? Math.Min(1f, pdfWidth / inkOrAdvanceWidth)
            : 1f;
    }

    private void DrawFallbackGlyph(string glyphText, float cursor, float horizontalScale, SKFont font, SKPaint paint)
    {
        if (Math.Abs(horizontalScale - 1f) < 0.001f)
        {
            _canvas.DrawText(glyphText, cursor, 0, font, paint);
            return;
        }

        _canvas.Save();
        try
        {
            _canvas.Translate(cursor, 0);
            _canvas.Scale(horizontalScale, 1);
            _canvas.DrawText(glyphText, 0, 0, font, paint);
        }
        finally
        {
            _canvas.Restore();
        }
    }

    /// <summary>
    /// Fill a text run from its glyph <b>outline path</b> instead of
    /// <c>SKCanvas.DrawText</c>. DrawText rasterizes glyph masks through
    /// the platform scaler behind Skia's glyph cache (CoreText/CoreGraphics
    /// on macOS, hinted FreeType on Linux, DirectWrite on Windows); those
    /// coverage curves are platform-dependent and measurably different
    /// from the unhinted-FreeType coverage every PDF reference renderer
    /// (mutool / pdftocairo / Ghostscript) produces. Measured on an
    /// identical embedded Type 1C outline at 10–20pt/150dpi on macOS,
    /// CoreText masks carried ~17% more ink (~+0.45px of stem width, the
    /// #710/#584 "excise text renders heavier" root cause) with
    /// Hinting=Normal, and ~11% less with Hinting=None — neither matches.
    /// Filling the outline path uses Skia's own analytic scan converter:
    /// exact area coverage of the true outline, identical on every
    /// platform, and within ~0.1% ink of mutool on the same outline.
    ///
    /// <paramref name="fallbackDraw"/> runs when the run yields no outline
    /// geometry: bitmap-only faces (e.g. color emoji) have no outlines but
    /// do render via DrawText, and an all-whitespace run is a harmless
    /// no-op either way. See issue #710.
    ///
    /// <b>Scope (#710 regression fix):</b> the outline-path fill applies to
    /// the font programs where it measurably closes the gap to the
    /// references — embedded CFF/Type1C, TrueType, OpenType, and
    /// system-substituted faces. Embedded <b>raw Type 1 (/FontFile)</b>
    /// faces keep the DrawText glyph-mask path: for those faces the
    /// platform masks already match mutool almost exactly
    /// (highlights.pdf p5 @72dpi: DrawText diffFraction 0.00067 vs
    /// DrawPath 0.0152 against mutool, with pdftocairo agreeing), while
    /// the analytic outline fill of the very same outlines lands
    /// symmetrically darker AND lighter on nearly every small-size glyph
    /// edge — a per-edge coverage disagreement, not a weight or geometry
    /// error (glyph paths are scale-invariant and identical at 9.5pt and
    /// 100pt). The #710 CFF stem-darkening mismatch that motivated the
    /// outline fill does not occur on the platform's raw-Type1 raster
    /// path, so switching those faces to DrawPath only ADDED error.
    /// Verified both ways: PdfJsFontFallbackDifferentialTests (raw Type 1
    /// vs mutool) and TextRasterInkParityTests (embedded CFF ink parity).
    /// </summary>
    private void FillTextUsingGlyphPath(
        SKPath? glyphRunPath, SKPaint fillPaint, Action fallbackDraw, SKFont font, Func<PlacedGlyph[]> glyphs)
    {
        if (_options.OmitText)
            return;
        if (_canvas.IsCollecting)
        {
            if (!GoesOnPaperAsPicture(glyphRunPath?.Bounds ?? SKRect.Empty, fillPaint.BlendMode, fillPaint.Color.Alpha / 255f))
                _canvas.DrawGlyphs(glyphs(), font, fillPaint);
            return;
        }

        if (_currentFont?.HasRawType1Program == true)
        {
            RenderWithCurrentSoftMask(fallbackDraw, fillPaint);
            return;
        }

        if (glyphRunPath != null && !glyphRunPath.IsEmpty)
        {
            RenderWithCurrentSoftMask(() => _canvas.DrawPath(glyphRunPath, fillPaint), fillPaint);
            return;
        }

        RenderWithCurrentSoftMask(fallbackDraw, fillPaint);
    }

    /// <summary>
    /// Outline-path equivalent of <see cref="DrawFallbackGlyph"/> for fill
    /// mode (see <see cref="FillTextUsingGlyphPath"/> for why fills avoid
    /// DrawText). Returns the glyph positioned at <paramref name="cursor"/>
    /// with the fallback horizontal squeeze applied, or null when the glyph
    /// has no outline (bitmap-only face) and the caller must fall back to
    /// <see cref="DrawFallbackGlyph"/>.
    /// </summary>
    private SKPath? BuildScaledGlyphPath(SKFont font, SKTypeface typeface, string glyphText, float cursor, float horizontalScale)
    {
        var glyphPath = GetCachedGlyphOutline(font, typeface, glyphText);
        if (glyphPath == null || glyphPath.IsEmpty)
            return null;

        // Two-arg Transform reads the cached outline and writes a fresh path;
        // the cached path is never mutated (#598).
        var positioned = new SKPath();
        var glyphMatrix = new SKMatrix(
            horizontalScale, 0, cursor,
            0, 1, 0,
            0, 0, 1);
        glyphPath.Transform(glyphMatrix, positioned);
        return positioned;
    }

    /// <summary>
    /// Return the UNPOSITIONED glyph outline for <paramref name="glyphText"/>
    /// at the current font size, reusing a cached <see cref="SKPath"/> when the
    /// same (typeface, size, text) has been tessellated before on this page
    /// (#598). The returned path is owned by the per-page resource scope;
    /// callers must treat it as
    /// immutable and only ever use the two-arg <c>Transform(matrix, dest)</c>
    /// or <c>dest.AddPath(cached)</c> forms, never an in-place transform. May
    /// be null (whitespace / bitmap-only faces), matching SKFont.GetTextPath.
    /// </summary>
    private SKPath? GetCachedGlyphOutline(SKFont font, SKTypeface typeface, string glyphText)
    {
        var sizeBits = BitConverter.SingleToInt32Bits(font.Size);
        if (_resourceScope.TryGetGlyphOutline(typeface, sizeBits, glyphText, out var cached))
        {
            GlyphOutlineCacheHits++;
            return cached;
        }

        GlyphOutlineCacheMisses++;
        var path = font.GetTextPath(glyphText, SKPoint.Empty);
        _resourceScope.CacheGlyphOutline(typeface, sizeBits, glyphText, path);
        return path;
    }

    private SKPaint CreateTextPaint(SKPaintStyle style, SKColor color, float alpha)
    {
        var paint = new SKPaint
        {
            Style = style,
            Color = color.WithAlpha((byte)Math.Clamp(alpha * 255, 0, 255)),
            BlendMode = CurrentBlendMode,
            IsAntialias = _options.AntiAlias
        };

        if (style == SKPaintStyle.Stroke)
        {
            paint.StrokeWidth = (float)CurrentLineWidth;
            paint.StrokeCap = CurrentLineCap switch
            {
                1 => SKStrokeCap.Round,
                2 => SKStrokeCap.Square,
                _ => SKStrokeCap.Butt
            };
            paint.StrokeJoin = CurrentLineJoin switch
            {
                1 => SKStrokeJoin.Round,
                2 => SKStrokeJoin.Bevel,
                _ => SKStrokeJoin.Miter
            };
            paint.StrokeMiter = CurrentMiterLimit;
        }

        return paint;
    }

    private void RenderTextPatternFill(SKPath? localTextPath, float x, float y, float horizontalScale, float ySign)
    {
        if (localTextPath == null || localTextPath.IsEmpty || CurrentFillPatternName == null)
            return;

        using var textPath = new SKPath();
        var textMatrix = CreateTextRenderingMatrix(x, y, horizontalScale, ySign);
        localTextPath.Transform(textMatrix, textPath);
        RenderFillPattern(textPath);
    }

    /// <summary>
    /// Text render modes 1, 2, 5 and 6 under a <c>/Pattern</c> stroking colour (#2229). The
    /// glyph outlines are taken to user space first, so the line width applies there as for
    /// any stroke (§9.3.6), then stroked through the pattern.
    /// </summary>
    private void RenderTextPatternStroke(SKPath? localTextPath, float x, float y, float horizontalScale, float ySign)
    {
        if (localTextPath == null || localTextPath.IsEmpty || CurrentStrokePatternName == null)
            return;

        using var textPath = new SKPath();
        var textMatrix = CreateTextRenderingMatrix(x, y, horizontalScale, ySign);
        localTextPath.Transform(textMatrix, textPath);
        RenderStrokePattern(textPath);
    }

    private static void AddScaledGlyphPath(SKPath? destination, SKPath? glyphPath, float cursor, float horizontalScale)
    {
        if (destination == null || glyphPath == null || glyphPath.IsEmpty)
            return;

        using var transformedGlyphPath = new SKPath();
        var glyphMatrix = new SKMatrix(
            horizontalScale, 0, cursor,
            0, 1, 0,
            0, 0, 1);
        glyphPath.Transform(glyphMatrix, transformedGlyphPath);
        destination.AddPath(transformedGlyphPath, SKPathAddMode.Append);
    }

    private void AddPendingTextClipPath(SKPath? localPath, float x, float y, float horizontalScale, float scaleY)
    {
        if (localPath == null || localPath.IsEmpty)
            return;

        var matrix = CreateTextRenderingMatrix(x, y, horizontalScale, scaleY);
        using var transformed = new SKPath();
        localPath.Transform(matrix, transformed);
        if (transformed.IsEmpty)
            return;

        _pendingTextClipPath ??= new SKPath();
        _pendingTextClipPath.AddPath(transformed, SKPathAddMode.Append);
    }

    /// <summary>
    /// A clip-mode text object that showed a glyph clips to the union of its outlines, even when
    /// every outline is empty (a space), and that clips everything away (ISO 32000-2 §9.3.6, #2427).
    /// The pending path exists from the first shown glyph on, so an empty path at ET means "glyphs
    /// shown, no outline", while no path means "nothing shown", which leaves the clip alone.
    /// </summary>
    private void MarkClipGlyphShown()
    {
        if (_inTextBlock && TextRenderModeAddsClip(_textState.RenderMode)
            && !IsOptionalContentSuppressed && !_type3ClipOnlyPass)
            _pendingTextClipPath ??= new SKPath();
    }

    private void ApplyPendingTextClipPath()
    {
        if (_pendingTextClipPath == null)
            return;

        using var clipPath = _pendingTextClipPath;
        _pendingTextClipPath = null;
        if (clipPath.IsEmpty)
        {
            _canvas.ClipRect(SKRect.Empty);
            return;
        }

        clipPath.FillType = SKPathFillType.Winding;
        _canvas.ClipPath(clipPath, SKClipOperation.Intersect, _options.AntiAlias);
    }

    private void ClearPendingTextClipPath()
    {
        _pendingTextClipPath?.Dispose();
        _pendingTextClipPath = null;
    }

    /// <summary>
    /// Glyph-ID counterpart of <see cref="GetCachedGlyphOutline"/> (#598):
    /// returns the UNPOSITIONED outline for a single glyph ID at the current
    /// font size, reusing a cached <see cref="SKPath"/> across the page. The
    /// returned path is owned by the per-page resource scope and must
    /// be treated as immutable — callers only ever use the offset/scale
    /// <c>AddPath</c> or two-arg <c>Transform</c> forms. May be null for glyphs
    /// with no outline, matching SKFont.GetGlyphPath.
    /// </summary>
    private SKPath? GetCachedGlyphOutlineById(SKFont font, SKTypeface typeface, ushort gid)
    {
        var sizeBits = BitConverter.SingleToInt32Bits(font.Size);
        if (_resourceScope.TryGetGlyphOutlineById(typeface, sizeBits, gid, out var cached))
        {
            GlyphOutlineCacheHits++;
            return cached;
        }

        GlyphOutlineCacheMisses++;
        var path = font.GetGlyphPath(gid);
        _resourceScope.CacheGlyphOutlineById(typeface, sizeBits, gid, path);
        return path;
    }

    private SKPath BuildGlyphIdTextPath(ushort[] gids, SKTypeface typeface, SKFont font, SKPaint measurePaint)
    {
        var path = new SKPath();
        if (gids.Length == 0)
            return path;

        var widths = font.GetGlyphWidths(new ReadOnlySpan<ushort>(gids), measurePaint);
        float cursor = 0f;
        for (int i = 0; i < gids.Length; i++)
        {
            var glyphPath = GetCachedGlyphOutlineById(font, typeface, gids[i]);
            if (glyphPath != null && !glyphPath.IsEmpty)
                path.AddPath(glyphPath, cursor, 0, SKPathAddMode.Append);
            if (i < widths.Length)
                cursor += widths[i];
        }

        return path;
    }

    private SKPath BuildGlyphIdTextPath(ushort[] gids, SKPoint[] positions, SKTypeface typeface, SKFont font)
    {
        var path = new SKPath();
        var count = Math.Min(gids.Length, positions.Length);
        for (int i = 0; i < count; i++)
        {
            var glyphPath = GetCachedGlyphOutlineById(font, typeface, gids[i]);
            if (glyphPath != null && !glyphPath.IsEmpty)
                path.AddPath(glyphPath, positions[i].X, positions[i].Y, SKPathAddMode.Append);
        }

        return path;
    }

    private SKPath BuildGlyphIdTextPath(ushort[] gids, SKPoint[] positions, float[] horizontalScales, SKTypeface typeface, SKFont font)
    {
        var path = new SKPath();
        var count = Math.Min(Math.Min(gids.Length, positions.Length), horizontalScales.Length);
        for (int i = 0; i < count; i++)
        {
            var glyphPath = GetCachedGlyphOutlineById(font, typeface, gids[i]);
            if (glyphPath == null || glyphPath.IsEmpty)
                continue;

            var scale = horizontalScales[i];
            if (Math.Abs(scale - 1f) < 0.001f)
            {
                path.AddPath(glyphPath, positions[i].X, positions[i].Y, SKPathAddMode.Append);
                continue;
            }

            using var transformedGlyphPath = new SKPath();
            var glyphMatrix = new SKMatrix(
                scale, 0, positions[i].X,
                0, 1, positions[i].Y,
                0, 0, 1);
            glyphPath.Transform(glyphMatrix, transformedGlyphPath);
            path.AddPath(transformedGlyphPath, SKPathAddMode.Append);
        }

        return path;
    }

    private void DrawPositionedGlyphIds(ushort[] gids, SKPoint[] positions, float[] horizontalScales, SKFont font, SKPaint paint)
    {
        var count = Math.Min(Math.Min(gids.Length, positions.Length), horizontalScales.Length);
        for (int i = 0; i < count; i++)
        {
            using var blob = BuildGlyphBlob(new[] { gids[i] }, font);
            if (blob == null)
                continue;

            var scale = horizontalScales[i];
            if (Math.Abs(scale - 1f) < 0.001f)
            {
                _canvas.DrawText(blob, positions[i].X, positions[i].Y, paint);
                continue;
            }

            _canvas.Save();
            try
            {
                _canvas.Translate(positions[i].X, positions[i].Y);
                _canvas.Scale(scale, 1);
                _canvas.DrawText(blob, 0, 0, paint);
            }
            finally
            {
                _canvas.Restore();
            }
        }
    }

    /// <summary>
    /// Total advance for <paramref name="bytes"/> in the current simple
    /// font, expressed as a fraction of the font's em (multiply by font
    /// size to get points). Indexes <c>_currentFont.Widths</c> by
    /// (byte − FirstChar); falls back to /MissingWidth or 0 for codes
    /// outside the table.
    /// </summary>
    private float SumPdfWidths(byte[] bytes)
    {
        var widths = _currentFont?.Widths;
        if (widths == null || widths.Length == 0) return 0f;
        float total = 0f;
        int firstChar = _currentFont!.FirstChar;
        float missingWidth = _currentFont.MissingWidth;
        for (int i = 0; i < bytes.Length; i++)
        {
            int idx = bytes[i] - firstChar;
            float w = idx >= 0 && idx < widths.Length
                ? widths[idx]
                : missingWidth;
            // PDF /Widths are in 1/1000 of em.
            total += w / 1000f;
        }
        return total;
    }

    // Map PDF byte codes through the format-0 cmap into glyph IDs.
    // Used for simple fonts whose embedded typeface has only a
    // format-0 cmap; the byte→glyph map was parsed once at
    // typeface-load time. SkiaSharp 3 routes glyph IDs through
    // SKTextBlob (BuildGlyphBlob below) — the v2 byte-array
    // SKTextEncoding.GlyphId path was removed.
    private static ushort[] BuildGlyphIds(byte[] sourceBytes, ushort[] byteToGlyph)
    {
        var gids = new ushort[sourceBytes.Length];
        for (int i = 0; i < sourceBytes.Length; i++)
            gids[i] = byteToGlyph[sourceBytes[i]];
        return gids;
    }

    /// <summary>
    /// Wrap a glyph-id array in an <see cref="SKTextBlob"/> for
    /// dispatch through <see cref="SKCanvas.DrawText(SKTextBlob,float,float,SKPaint)"/>.
    /// SkiaSharp 3 dropped <c>SKCanvas.DrawText(byte[], …)</c>, and
    /// <see cref="SKTextBlob.Create"/> has no <c>ReadOnlySpan&lt;ushort&gt;</c>
    /// overload — only <c>SKTextBlobBuilder.AddRun</c> takes glyph IDs.
    /// Origin (0, 0) since the caller has already concatenated the
    /// right Translate/Scale onto the canvas; per-glyph advance comes
    /// from the font's hmtx via the run's default positioning.
    /// </summary>
    private static SKTextBlob? BuildGlyphBlob(ushort[] gids, SKFont font)
    {
        if (gids.Length == 0) return null;
        using var builder = new SKTextBlobBuilder();
        builder.AddRun(new ReadOnlySpan<ushort>(gids), font, SKPoint.Empty);
        return builder.Build();
    }

    private static SKTextBlob? BuildPositionedGlyphBlob(ushort[] gids, SKPoint[] positions, SKFont font)
    {
        if (gids.Length == 0) return null;
        var count = Math.Min(gids.Length, positions.Length);
        if (count == 0) return null;
        using var builder = new SKTextBlobBuilder();
        builder.AddPositionedRun(
            new ReadOnlySpan<ushort>(gids, 0, count),
            font,
            new ReadOnlySpan<SKPoint>(positions, 0, count));
        return builder.Build();
    }

    private void RenderType3Bytes(byte[] bytes)
    {
        if (!_inTextBlock || _currentFont?.Dictionary == null || bytes.Length == 0)
            return;
        var fontDict = _currentFont.Dictionary;

        var charProcs = ResolveDict(fontDict, "CharProcs");
        var fontResources = ResolveDict(fontDict, "Resources");
        var fontMatrix = GetType3FontMatrix(fontDict);
        // A clip-only pass for an OUTER Type 3 glyph suppresses nested glyph
        // painting the same way hidden optional content does.
        var visible = !IsOptionalContentSuppressed && !_type3ClipOnlyPass;
        var canPaint = visible && _textState.RenderMode is not (3 or 7);
        // Clipping text render modes (Tr 4-7) add the glyph's painted shape
        // to the text object's accumulated clip (#514). Tr 7 collects the
        // clip without painting; Tr 4-6 paint AND collect in one execution.
        var collectClip = visible && TextRenderModeAddsClip(_textState.RenderMode);
        var cursorTextUnits = 0f;
        var glyphUnits = 0f;
        var spacingUnits = 0f;
        var th = _textState.HorizontalScale / 100.0f;

        foreach (var code in bytes)
        {
            // Resolve the CharProc even when not painting (Tr 3 invisible
            // text, hidden optional content): its leading d0/d1 operator is
            // the metrics fallback when /Widths does not cover the code, and
            // invisible text still advances the text matrix.
            PdfStream? charProc = null;
            if (charProcs != null && TryResolveType3CharProc(charProcs, code, out var resolved))
                charProc = resolved;

            if ((canPaint || collectClip) && charProc != null)
                RenderType3Glyph(charProc, fontResources, fontMatrix, cursorTextUnits, th,
                    paint: canPaint, collectClip: collectClip);

            // §9.4.4: tx = ((w0 - Tj/1000) * Tfs + Tc + Tw) * Th. The glyph
            // width scales with the font size; Tc and Tw are unscaled text
            // space units and must not be. cursorTextUnits is in the glyph
            // frame, which RenderType3Glyph scales by Tfs, so the spacing
            // enters it divided by Tfs (#2206).
            var spacing = _textState.CharSpacing;
            if (code == 0x20)
                spacing += _textState.WordSpacing;
            glyphUnits += GetType3TextSpaceAdvance(code, charProc, fontMatrix);
            spacingUnits += spacing;
            cursorTextUnits = Math.Abs(_textState.FontSize) > 1e-9f
                ? glyphUnits + spacingUnits / _textState.FontSize
                : glyphUnits;
        }

        var width = (glyphUnits * _textState.FontSize + spacingUnits)
            * ComputeTextMatrixYScale() * GetTextMatrixXYRatio() * th;
        AdvanceTextMatrixX(width);
    }

    private bool TryResolveType3CharProc(
        Excise.Core.Primitives.PdfDictionary charProcs,
        byte code,
        out Excise.Core.Primitives.PdfStream charProc)
    {
        charProc = null!;
        var glyphName = GetGlyphNameForCode(code);
        if (string.IsNullOrEmpty(glyphName))
            return false;

        var charProcObj = charProcs.GetOptional(glyphName);
        if (charProcObj == null)
            return false;

        if (_page.Document.Resolve(charProcObj) is not Excise.Core.Primitives.PdfStream stream)
            return false;

        charProc = stream;
        return true;
    }

    private string? GetGlyphNameForCode(byte code)
    {
        var glyphName = _currentFont?.CodeToGlyphName?[code];
        if (!string.IsNullOrEmpty(glyphName))
            return glyphName;

        var unicode = GetUnicodeForCode(code, _currentFont?.CodeToUnicode, _currentFont?.EncodingName ?? "WinAnsiEncoding");
        return unicode != '\0' && AdobeGlyphList.TryGetName(unicode, out var name)
            ? name
            : null;
    }

    // Applies the glyph bounding box declared by a d1 operator as a clip on
    // the glyph description (ISO 32000-1 §9.6.5, Table 113: wx wy llx lly urx
    // ury d1). The declared box must enclose the entire glyph — marks outside
    // it are undefined, and reference renderers (poppler, Ghostscript's glyph
    // cache) clip to it. An all-zero box declares no bounds, so no clip is
    // applied. Runs inside RenderType3Glyph's canvas save, so the clip cannot
    // outlive the glyph; applied before any q in the CharProc, so an interior
    // Q cannot pop it either.
    private void ApplyType3GlyphBBoxClip(ContentOperator op)
    {
        var operands = op.ExecutedOperands;
        if (operands.Count < 6)
            return;

        var llx = (float)Number(operands, 2);
        var lly = (float)Number(operands, 3);
        var urx = (float)Number(operands, 4);
        var ury = (float)Number(operands, 5);
        if (llx == 0f && lly == 0f && urx == 0f && ury == 0f)
            return;

        var rect = new SKRect(
            Math.Min(llx, urx),
            Math.Min(lly, ury),
            Math.Max(llx, urx),
            Math.Max(lly, ury));
        if (rect.Width <= 0f || rect.Height <= 0f)
            return;

        _canvas.ClipRect(rect);
    }

    private SKMatrix GetType3FontMatrix(Excise.Core.Primitives.PdfDictionary fontDict)
    {
        var matrixArray = ResolveArray(fontDict, "FontMatrix");
        return matrixArray != null && matrixArray.Count >= 6
            ? GetMatrix(matrixArray)
            : new SKMatrix(0.001f, 0, 0, 0, 0.001f, 0, 0, 0, 1);
    }

    // Advance width for one Type 3 glyph, in text-space units. The width
    // source follows ISO 32000-1 §9.6.5: the font dictionary's /Widths entry
    // shall be used when it covers the code (it overrides d0/d1 when the two
    // are inconsistent); otherwise the wx operand declared by the CharProc's
    // leading d0/d1 operator is the glyph's horizontal displacement. Both are
    // glyph-space values mapped to text space through /FontMatrix.
    private float GetType3TextSpaceAdvance(byte code, PdfStream? charProc, SKMatrix fontMatrix)
    {
        float rawWidth;
        var widths = _currentFont?.Widths;
        var index = code - (_currentFont?.FirstChar ?? 0);
        // §9.2.4: a font WITH /Widths gives a code outside it /MissingWidth (default 0), as
        // the walker does and as mutool and pdftocairo draw (Ghostscript takes the d0/d1 wx,
        // #2434). Only a font with no /Widths at all, where the references disagree, falls
        // back to the glyph's declared wx.
        if (widths is { Length: > 0 })
            rawWidth = index >= 0 && index < widths.Length ? widths[index] : _currentFont?.MissingWidth ?? 0f;
        else if (charProc != null && PeekType3CharProcWx(charProc) is { } wx)
            rawWidth = wx;
        else
            rawWidth = _currentFont?.MissingWidth ?? 0f;

        return MapType3GlyphSpaceAdvance(rawWidth, fontMatrix);
    }

    // Maps a glyph-space horizontal displacement to text space via the Type 3
    // /FontMatrix (ISO 32000-1 §9.2.4, §9.6.5). Horizontal writing advances
    // by the x-component of the mapped displacement vector — using ScaleX
    // alone substitutes a bogus 1/1000 scale when the matrix is rotated
    // (ScaleX == 0), separating glyphs that should stack. The 1/1000 default
    // is kept only for a fully degenerate (all-zero) matrix.
    private static float MapType3GlyphSpaceAdvance(float rawWidth, SKMatrix fontMatrix)
    {
        if (IsDegenerateFontMatrix(fontMatrix))
            return rawWidth * 0.001f;
        return fontMatrix.MapVector(rawWidth, 0f).X;
    }

    private static bool IsDegenerateFontMatrix(SKMatrix m) =>
        Math.Abs(m.ScaleX) < 1e-9f && Math.Abs(m.SkewY) < 1e-9f &&
        Math.Abs(m.SkewX) < 1e-9f && Math.Abs(m.ScaleY) < 1e-9f;

    // Peeks the wx metric declared by a CharProc's leading d0/d1 operator
    // (ISO 32000-1 §9.6.5 requires d0 or d1 to be the FIRST operator of a
    // glyph description). Used as the advance fallback when /Widths does not
    // cover a code; cached per stream so each CharProc is scanned once.
    private float? PeekType3CharProcWx(PdfStream charProc)
    {
        if (_type3CharProcWx.TryGetValue(charProc, out var cached))
            return cached;

        var leading = Excise.Core.Fonts.Type3GlyphWidths.LeadingWx(charProc, _page, _cancellationToken);
        float? wx = leading is { } value ? (float)value : null;

        _type3CharProcWx[charProc] = wx;
        return wx;
    }

    private void RenderType3Glyph(
        Excise.Core.Primitives.PdfStream charProc,
        Excise.Core.Primitives.PdfDictionary? fontResources,
        SKMatrix fontMatrix,
        float cursorTextUnits,
        float horizontalScale,
        bool paint = true,
        bool collectClip = false)
    {
        if (_options.OmitText && !collectClip)
            return;
        if (!_type3GlyphStack.Add(charProc))
            return;

        var savedCanvasCount = _canvas.SaveCount;
        var savedStateStack = SnapshotGraphicsStateStack();
        var savedStackFloor = EnterNestedStateStackFloor();
        var savedState = _state.Clone();
        var savedTextState = _textState.Clone();
        var savedFont = _currentFont;
        var savedInTextBlock = _inTextBlock;
        var savedCurrentPath = _currentPath;
        var savedPendingClipEvenOdd = _pendingClipEvenOdd;
        var savedPendingTextClipPath = _pendingTextClipPath;
        var savedColorLocked = _type3GlyphColorLocked;
        var savedClipCollector = _type3ClipCollector;
        var savedClipOnlyPass = _type3ClipOnlyPass;

        // Clipping text render modes (Tr 4-7, #514): collect the DEVICE-space
        // coverage the CharProc paints, then fold it into the text object's
        // pending clip after every piece of glyph state has been restored.
        // Device space is the one frame indifferent to the glyph's internal
        // q/Q/cm churn, and mapping it back through the post-restore CTM
        // lands the shape in exactly the space AddPendingTextClipPath uses
        // for simple-font glyphs.
        var ownClipCollector = collectClip ? new SKPath() : null;
        if (ownClipCollector != null)
        {
            _type3ClipCollector = ownClipCollector;
            _type3ClipOnlyPass = !paint;
        }

        _currentPath = null;
        _pendingClipEvenOdd = null;
        _pendingTextClipPath = null;
        _inTextBlock = false;
        // Each glyph starts colored; its own d1 operator (if present) re-locks.
        _type3GlyphColorLocked = false;
        _canvas.Save();
        _resourcesStack.Push(fontResources);

        try
        {
            var (riseX, riseY) = PenOriginWithRise();
            var textMatrix = new SKMatrix(
                _textState.TextMatrixA,
                _textState.TextMatrixC,
                riseX,
                _textState.TextMatrixB,
                _textState.TextMatrixD,
                riseY,
                0,
                0,
                1);
            _canvas.Concat(in textMatrix);
            _canvas.Scale(_textState.FontSize * horizontalScale, _textState.FontSize);
            _canvas.Translate(cursorTextUnits, 0);
            _canvas.Concat(in fontMatrix);

            AsGlyphMarks(() => ExecuteType3CharProc(
                charProc.DecodedDataOrEmpty, cursorTextUnits * _textState.FontSize * horizontalScale));
        }
        finally
        {
            _currentPath?.Dispose();
            _pendingTextClipPath?.Dispose();
            RestoreGraphicsStateStack(savedStateStack);
            _stateStackFloor = savedStackFloor;
            _state = savedState;
            _textState = savedTextState;
            _currentFont = savedFont;
            _inTextBlock = savedInTextBlock;
            _currentPath = savedCurrentPath;
            _pendingClipEvenOdd = savedPendingClipEvenOdd;
            _pendingTextClipPath = savedPendingTextClipPath;
            _type3GlyphColorLocked = savedColorLocked;
            _type3ClipCollector = savedClipCollector;
            _type3ClipOnlyPass = savedClipOnlyPass;
            _resourcesStack.Pop();
            _canvas.RestoreToCount(savedCanvasCount);
            _type3GlyphStack.Remove(charProc);

            if (ownClipCollector != null)
            {
                AppendType3ClipContribution(ownClipCollector);
                ownClipCollector.Dispose();
            }
        }
    }

    /// <summary>
    /// Run a glyph procedure as walked content (#2386 step 5): the walker enters it with
    /// <see cref="ContentStreamWalker.EnterType3Glyph"/> at the pen the renderer draws the
    /// glyph at, <paramref name="penTextX"/> text space units along the text matrix's x axis
    /// from its origin. The walker laid out the whole string before the renderer draws, so
    /// its text matrix stands past the last glyph: an outer frame keeps that state while
    /// <c>Tm</c> puts the walker back at this glyph's pen, and restores it afterwards.
    /// ExecuteWalkedNested keeps the show's walked runs and its place in them across text
    /// the glyph procedure shows.
    /// </summary>
    private void ExecuteType3CharProc(byte[] charProc, float penTextX)
    {
        var walker = RequireWalker();

        var afterString = walker.EnterNested(resources: null, matrix: null, fromIdentityCtm: false, startsStream: false);
        try
        {
            var a = _textState.TextMatrixA;
            var b = _textState.TextMatrixB;
            var sink = new PositionOnlySink();
            walker.Execute(new ContentOperator("Tm",
            [
                new PdfReal(a), new PdfReal(b),
                new PdfReal(_textState.TextMatrixC), new PdfReal(_textState.TextMatrixD),
                new PdfReal(_textState.TextMatrixE + penTextX * a),
                new PdfReal(_textState.TextMatrixF + penTextX * b),
            ]), ref sink);
            ExecuteWalkedNested(charProc, w => w.EnterType3Glyph());
        }
        finally
        {
            walker.ExitNested(afterString);
        }
    }

    // Folds one Type 3 glyph's collected device-space coverage into the text
    // object's pending clip. Runs AFTER the glyph's canvas save has been
    // restored, so _canvas.TotalMatrix is the same user space in which
    // AddPendingTextClipPath expresses simple-font clip glyphs — the space
    // ApplyPendingTextClipPath clips at ET.
    private void AppendType3ClipContribution(SKPath deviceSpaceCoverage)
    {
        if (deviceSpaceCoverage.IsEmpty || !_canvas.TotalMatrix.TryInvert(out var deviceToUser))
            return;

        using var userSpace = new SKPath();
        deviceSpaceCoverage.Transform(deviceToUser, userSpace);
        if (userSpace.IsEmpty)
            return;

        _pendingTextClipPath ??= new SKPath();
        _pendingTextClipPath.AddPath(userSpace, SKPathAddMode.Append);
    }

    // Type0 rendering path. Content-stream bytes are character codes; the
    // active Encoding CMap maps them to CIDs. Identity-H/Identity-V are the
    // common 2-byte no-op maps, while embedded CMap streams can remap retained
    // Unicode-ish codes onto the descendant font's CID/glyph space.
    private void RenderCidBytes(byte[] bytes)
    {
        if (!_inTextBlock || _currentFont?.Typeface == null || bytes.Length == 0)
            return;
        var currentFont = _currentFont!;

        var cids = DecodeCidRun(bytes, currentFont, out var decoded);
        if (cids.Length == 0)
            return;

        var count = cids.Length;
        // Glyph frame, same rule as RenderText: the mirroring half of a
        // negative Tf size is already in CreateTextRenderingMatrix (#970), so
        // the magnitude is what the font and the cursor want here.
        var sizeSign = GetFontSizeSign();
        var effectiveSize = Math.Abs(GetEffectiveFontSize());

        var isVertical = currentFont.CidIsVertical;
        // Tc/Tw are unscaled text-space units; local blob units carry the
        // text matrix's Y scale (effectiveSize = |Tfs|·yScale), so convert.
        // Both sides are magnitudes so the ratio stays +yScale.
        var absFontSize = Math.Abs(_textState.FontSize);
        var spacingScale = absFontSize != 0f ? effectiveSize / absFontSize : 1f;
        using var font = CreateTextFont(currentFont.Typeface!, effectiveSize);
        // Two parallel arrays: CIDs (used for /W width lookup, which is
        // keyed by CID per spec) and GIDs (what Skia actually draws). The
        // CID → GID resolution depends on the descendant font subtype:
        //   - CIDFontType2, or CIDFontType0 with a non-CID-keyed CFF, with a
        //     /CIDToGIDMap stream → CidToGidMap is the array indexed by CID
        //     (Word / NotoSans / Office subsets, LibreOffice signatures #2232).
        //   - CIDFontType0 (CFF-keyed, Adobe-Japan1 etc.) → the mapping is
        //     inside the embedded CFF charset; CffCidToGlyph holds it.
        //   - CIDFontType2 with /CIDToGIDMap = /Identity (or absent) → CID
        //     equals GID and we draw straight through.
        var gids = new ushort[count];
        var positions = new SKPoint[count];
        float[]? fallbackGlyphScales = !currentFont.HasEmbeddedProgram
            ? new float[count]
            : null;
        var cursor = 0f;
        for (int i = 0; i < count; i++)
        {
            var cid = cids[i];
            var gid = ResolveCidGlyphId(cid, decoded != null ? decoded[i].Code : cid, currentFont, font);
            gids[i] = gid;

            var pdfGlyphWidth = GetCidWidthThousandths(cid) * effectiveSize / 1000f;
            if (isVertical)
            {
                // Vertical writing (§9.7.4.3): the pen is the glyph's VERTICAL
                // origin; the outline's horizontal origin sits at pen − v.
                // In this local frame +y is down the page, so the glyph draws
                // at (−vx, cursor + vy) and the pen then advances by
                // −w1y (w1y is negative = downwards) plus Tc/Tw (§9.4.4).
                var vm = GetCidVerticalMetrics(cid);
                var vxScaled = (float)(vm.Vx * effectiveSize / 1000.0);
                var vyScaled = (float)(vm.Vy * effectiveSize / 1000.0);
                positions[i] = new SKPoint(-vxScaled, cursor + vyScaled);

                var ty = (float)(vm.W1Y * effectiveSize / 1000.0);
                var spacing = _textState.CharSpacing;
                if (decoded![i].ByteLength == 1 && decoded[i].Code == 32)
                    spacing += _textState.WordSpacing;
                cursor += -(ty + spacing * spacingScale * sizeSign);
            }
            else
            {
                if (TryWalkedCursor(i, count, sizeSign, out var walkedCursor))
                    cursor = walkedCursor;
                positions[i] = new SKPoint(cursor, 0);
            }

            if (fallbackGlyphScales != null)
            {
                using var glyphPath = font.GetGlyphPath(gid);
                var boundsWidth = glyphPath != null && !glyphPath.IsEmpty
                    ? glyphPath.Bounds.Width
                    : 0f;
                fallbackGlyphScales[i] = pdfGlyphWidth > 0f && boundsWidth > 0f
                    ? Math.Min(1f, pdfGlyphWidth / boundsWidth)
                    : 1f;
            }

            if (!isVertical)
            {
                // §9.4.4/#734: horizontal advance also gets Tc (every glyph)
                // and Tw (single-byte code 32 only, §9.3.3 — mirrors the
                // vertical branch above, which already applies this; the
                // horizontal path previously advanced by /W width alone).
                // spacingScale converts the unscaled Tc/Tw text-space units
                // into this loop's yScale-scaled local frame, same as vertical.
                var spacing = _textState.CharSpacing;
                if (decoded != null && decoded[i].ByteLength == 1 && decoded[i].Code == 32)
                    spacing += _textState.WordSpacing;
                cursor += pdfGlyphWidth + spacing * spacingScale * sizeSign;
            }
        }

        var xyRatio = GetTextMatrixXYRatio();
        var mode = _textState.RenderMode;
        var fillText = TextRenderModeFills(mode);
        var strokeText = TextRenderModeStrokes(mode);
        var clipText = TextRenderModeAddsClip(mode);
        var fillWithPattern = fillText && CurrentFillPatternName != null;
#pragma warning disable CA2000 // #2363: disposed at the end of the run
        SKPath? localFillPatternPath = fillWithPattern ? new SKPath() : null;
#pragma warning restore CA2000
        // #2229: a pattern stroke collects the glyph outlines and strokes them
        // through the pattern after the run, as a pattern fill does.
#pragma warning disable CA2000 // #2363: disposed at the end of the run
        SKPath? localStrokePatternPath = strokeText && CurrentStrokePatternName != null ? new SKPath() : null;
#pragma warning restore CA2000

        // SkiaSharp 3: SKPaint no longer carries the font or text encoding;
        // SKTextBlob (built below) embeds glyph IDs natively, so DrawText
        // doesn't need a paint-side encoding hint anymore.
        using var fillPaint = CreateTextPaint(SKPaintStyle.Fill, CurrentFillColor, CurrentFillAlpha);
        using var strokePaint = CreateTextPaint(SKPaintStyle.Stroke, CurrentStrokeColor, CurrentStrokeAlpha);
        using var measurePaint = new SKPaint { IsAntialias = _options.AntiAlias };
        using var strokeDash = CreateDashEffect();
        if (strokeDash != null)
            strokePaint.PathEffect = strokeDash;

        // Match RenderText's Tm.d-aware Y-flip — without this, all CJK text
        // and any other content authored with a browser-style flipped Tm
        // (`1 0 0 -1`) renders upside-down.
        float ySign = _textState.TextMatrixD >= 0 ? -1f : 1f;
        // Th (horizontal scaling) applies only in horizontal writing (§9.2.4).
        float drawHScale = isVertical ? 1f : _textState.HorizontalScale / 100.0f;
        var (x, y) = PenOriginWithRise();
        // Clip-only Type 3 glyph pass: coverage only, no page marks (#514).
        if (!IsOptionalContentSuppressed && !_type3ClipOnlyPass)
        {
            _canvas.Save();
            var textMatrix = CreateTextRenderingMatrix(x, y, drawHScale, ySign);
            _canvas.Concat(in textMatrix);

            // Build a glyph-id text blob — SkiaSharp 3 routes glyph IDs
            // through SKTextBlob (the v2 byte[] overload was removed). The
            // GID array was already remapped through /CIDToGIDMap (or
            // CFF charset) above, so we feed it straight in.
            if (fallbackGlyphScales != null)
            {
                if (fillText && fillWithPattern)
                {
                    using var localPath = BuildGlyphIdTextPath(gids, positions, fallbackGlyphScales, currentFont.Typeface!, font);
                    if (localPath != null && !localPath.IsEmpty)
                        localFillPatternPath!.AddPath(localPath, SKPathAddMode.Append);
                }
                else if (fillText)
                {
                    // #710: fill from the outline path, not the platform
                    // glyph mask (see FillTextUsingGlyphPath).
                    using var fillGlyphPath = BuildGlyphIdTextPath(gids, positions, fallbackGlyphScales, currentFont.Typeface!, font);
                    FillTextUsingGlyphPath(
                        fillGlyphPath, fillPaint,
                        () => DrawPositionedGlyphIds(gids, positions, fallbackGlyphScales, font, fillPaint),
                        font, () => Placed(gids, positions, fallbackGlyphScales, font));
                }
                if (strokeText && localStrokePatternPath != null)
                {
                    using var localPath = BuildGlyphIdTextPath(gids, positions, fallbackGlyphScales, currentFont.Typeface!, font);
                    if (localPath != null && !localPath.IsEmpty)
                        localStrokePatternPath.AddPath(localPath, SKPathAddMode.Append);
                }
                else if (strokeText && _canvas.IsCollecting)
                    StrokeGlyphsOnPaper(Placed(gids, positions, fallbackGlyphScales, font), font, strokePaint);
                else if (strokeText)
                    RenderWithCurrentSoftMask(
                        () => DrawPositionedGlyphIds(gids, positions, fallbackGlyphScales, font, strokePaint),
                        strokePaint);
            }
            else
            {
                using var blob = BuildPositionedGlyphBlob(gids, positions, font);
                if (blob != null)
                {
                    if (fillText && fillWithPattern)
                    {
                        using var localPath = BuildGlyphIdTextPath(gids, positions, currentFont.Typeface!, font);
                        if (localPath != null && !localPath.IsEmpty)
                            localFillPatternPath!.AddPath(localPath, SKPathAddMode.Append);
                    }
                    else if (fillText)
                    {
                        // #710: fill from the outline path, not the platform
                        // glyph mask (see FillTextUsingGlyphPath).
                        using var fillGlyphPath = BuildGlyphIdTextPath(gids, positions, currentFont.Typeface!, font);
                        var blobToFill = blob;
                        FillTextUsingGlyphPath(
                            fillGlyphPath, fillPaint,
                            () => _canvas.DrawText(blobToFill, 0, 0, fillPaint),
                            font, () => Placed(gids, positions, null, font));
                    }
                    if (strokeText && localStrokePatternPath != null)
                    {
                        using var localPath = BuildGlyphIdTextPath(gids, positions, currentFont.Typeface!, font);
                        if (localPath != null && !localPath.IsEmpty)
                            localStrokePatternPath.AddPath(localPath, SKPathAddMode.Append);
                    }
                    else if (strokeText && _canvas.IsCollecting)
                        StrokeGlyphsOnPaper(Placed(gids, positions, null, font), font, strokePaint);
                    else if (strokeText)
                        RenderWithCurrentSoftMask(
                            () => _canvas.DrawText(blob, 0, 0, strokePaint),
                            strokePaint);
                }
            }

            if (clipText)
            {
                using var localClipPath = fallbackGlyphScales != null
                    ? BuildGlyphIdTextPath(gids, positions, fallbackGlyphScales, currentFont.Typeface!, font)
                    : BuildGlyphIdTextPath(gids, positions, currentFont.Typeface!, font);
                AddPendingTextClipPath(localClipPath, x, y, drawHScale, ySign);
            }

            _canvas.Restore();
            RenderTextPatternFill(
                localFillPatternPath,
                x,
                y,
                drawHScale,
                ySign);
            RenderTextPatternStroke(localStrokePatternPath, x, y, drawHScale, ySign);
        }

        localFillPatternPath?.Dispose();
        localStrokePatternPath?.Dispose();

        if (isVertical)
        {
            // Vertical: `cursor` accumulated the full downward displacement
            // (−Σ(w1y + Tc + Tw)) in device-scaled units — move the text
            // matrix down its Y basis by it. No Th in vertical mode (§9.4.4).
            AdvanceTextMatrixY(-cursor * sizeSign);
        }
        else
        {
            // Advance by the SAME cursor accumulated while positioning glyphs
            // above — Σ(/W width + Tc + single-byte-code-32 Tw) in the local
            // yScale-scaled frame — converted to the text matrix's X-basis via
            // xyRatio (X/Y aspect of a non-uniform Tm) and Th (§9.4.4:
            // tx = ((w0/1000)·Tfs + Tc + Tw)·Th). Reusing cursor instead of
            // re-summing /W widths keeps drawn glyph positions and the pen
            // advance provably in sync. #734
            // sizeSign returns the accumulated glyph-frame cursor to the text
            // matrix's frame (#970); +1 for every ordinary document.
            var width = cursor * xyRatio * sizeSign;
            width *= _textState.HorizontalScale / 100.0f;
            AdvanceTextMatrixX(width);
        }
    }

    private static int[] DecodeIdentityCidBytes(byte[] bytes)
    {
        var count = bytes.Length / 2;
        if (count == 0)
            return Array.Empty<int>();

        var cids = new int[count];
        for (var i = 0; i < count; i++)
            cids[i] = (bytes[i * 2] << 8) | bytes[i * 2 + 1];
        return cids;
    }

    private static IReadOnlyList<(int Code, int Cid, int ByteLength)> DecodeIdentityCidBytesDetailed(byte[] bytes)
    {
        var count = bytes.Length / 2;
        if (count == 0)
            return Array.Empty<(int, int, int)>();

        var decoded = new (int Code, int Cid, int ByteLength)[count];
        for (var i = 0; i < count; i++)
        {
            var code = (bytes[i * 2] << 8) | bytes[i * 2 + 1];
            decoded[i] = (code, code, 2);
        }
        return decoded;
    }

    private static ushort ToGlyphId(int cid)
        => cid is >= 0 and <= ushort.MaxValue ? (ushort)cid : (ushort)0;

    private float GetCidWidthThousandths(int cid)
        => (float)(_currentFont?.CidMetrics?.GetWidth(cid)
            ?? Excise.Core.Fonts.CidFontWidths.SpecDefaultWidth);

    // Vertical metrics for a CID (§9.7.4.3): the /W2 entry, else the spec
    // defaults — w1y from /DW2 (default −1000, down the page) and position
    // vector v = (w0/2, DW2[0]). #515
    private Excise.Core.Fonts.CidVerticalMetrics GetCidVerticalMetrics(int cid)
        => _currentFont?.CidMetrics?.GetVerticalMetrics(cid)
            ?? new Excise.Core.Fonts.CidVerticalMetrics(
                Excise.Core.Fonts.CidFontWidths.SpecDefaultVerticalDisplacement,
                GetCidWidthThousandths(cid) / 2.0,
                Excise.Core.Fonts.CidFontWidths.SpecDefaultVerticalOriginY);

    private string DecodeTextBytes(byte[] bytes)
    {
        // If the current font has an /Encoding dictionary, use the
        // /BaseEncoding + /Differences-derived map. Without this, embedded
        // subset fonts (which remap codes like 3 → "N", 4 → "A" via
        // /Differences) decode as control characters and render invisibly.
        // No font set yet (no Tf seen) defaults to WinAnsiEncoding.
        var codeToUnicode = _currentFont?.CodeToUnicode;
        var encodingName = _currentFont?.EncodingName ?? "WinAnsiEncoding";

        // A /Differences map and ZapfDingbats leave codes unmapped ('\0'), and
        // those are dropped; WinAnsi and MacRoman map every byte, 0 included.
        var dropUnmapped = codeToUnicode != null || encodingName == "ZapfDingbatsEncoding";
        var sb = new StringBuilder(bytes.Length);
        foreach (var b in bytes)
        {
            var c = GetUnicodeForCode(b, codeToUnicode, encodingName);
            if (c != '\0' || !dropUnmapped) sb.Append(c);
        }
        return sb.ToString();
    }

    #endregion
}
