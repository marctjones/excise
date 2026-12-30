using Excise.Core.Document;
using Excise.Core.Fonts;
using Excise.Core.Primitives;
using Excise.Core.Text;

namespace Excise.Rendering.Fonts;

/// <summary>
/// What each one-byte code of a font means: its character and its glyph name.
/// The maps are null for a font that needs neither: its codes decode by
/// <paramref name="EncodingName"/>, or are read two bytes at a time (Type 0).
/// </summary>
internal sealed record FontEncodingMaps(
    string EncodingName,
    char[]? CodeToUnicode = null,
    string?[]? CodeToGlyphName = null,
    Dictionary<char, byte>? UnicodeToCode = null)
{
    /// <summary>
    /// True for a simple font on its built-in StandardEncoding, with no
    /// <c>/Differences</c>. The bundled faces cover that encoding (#2191).
    /// </summary>
    public bool IsPlainStandardEncoding { get; private init; }

    /// <summary>
    /// The maps of <paramref name="font"/>.
    ///
    /// /Encoding can be either a Name (e.g. /WinAnsiEncoding) or a Dictionary
    /// with /BaseEncoding and /Differences. The dictionary form is how embedded
    /// subset fonts remap small character codes to specific glyphs — without
    /// handling it, text decodes as control characters and renders invisibly.
    /// </summary>
    internal static FontEncodingMaps Build(PdfDocument document, ResolvedPdfFont font)
    {
        // The font's effective encoding, from the one Core resolver extraction
        // and the walker read (ISO 32000-2 §9.6.5; #2210-#2214). It drives every
        // Type 1 font, embedded or not (a Type 1 code selects a glyph by NAME,
        // §9.6.5.2, #2212), and every non-embedded TrueType (drawn in a
        // substitute by the character its name means). Embedded TrueType and
        // OpenType programs select through their own cmap and keep the routes
        // below; Type 3 keeps its CharProcs lookup.
        var simpleEncoding = !font.IsType0 && !font.IsType3
            ? SimpleFontEncoding.Build(document.Resolve, font.Dictionary)
            : null;
        return MapsOf(document, font, simpleEncoding) with
        {
            IsPlainStandardEncoding =
                simpleEncoding is { Base: SimpleFontEncoding.BaseKind.Standard, HasDifferences: false },
        };
    }

    private static FontEncodingMaps MapsOf(PdfDocument document, ResolvedPdfFont font, SimpleFontEncoding? simpleEncoding)
    {
        var selection = GlyphSelectionOf(document, font);
        if (simpleEncoding != null && selection != GlyphSelection.ByCmap)
            return FromEncoding(simpleEncoding, font.EncodingName, markNotdef: selection == GlyphSelection.NotEmbedded);
        if (font.EncodingDictionary != null)
            return FromDifferences(document, font.EncodingDictionary, font.EncodingName);
        if (font.IsType3)
        {
            var map = BuildBaseEncodingTable(font.EncodingName);
            return new FontEncodingMaps(
                font.EncodingName, map, BuildBaseEncodingGlyphNameTable(map), BuildUnicodeToCodeMap(map));
        }

        return new FontEncodingMaps(font.EncodingName);
    }

    /// <summary>
    /// For a substitute of an embedded font that can't be used: without an /Encoding only that font knew what
    /// its codes stand for, often 1, 2, 3 for its first letters. /ToUnicode says it too.
    /// </summary>
    internal FontEncodingMaps ForLostProgram(ResolvedPdfFont font)
    {
        if (font.ToUnicodeMap is not { Count: > 0 } toUnicode || font.Dictionary?.ContainsKey("Encoding") != false
            || font.FontDescriptor is not { } descriptor
            || !(descriptor.ContainsKey("FontFile") || descriptor.ContainsKey("FontFile2") || descriptor.ContainsKey("FontFile3")))
        {
            return this;
        }

        var map = new char[256];
        for (var code = 0; code < map.Length; code++)
        {
            map[code] = toUnicode.TryGetValue(code, out var text) && text.Length == 1
                ? text[0]
                : GetUnicodeForCode((byte)code, CodeToUnicode, EncodingName);
        }
        return this with { CodeToUnicode = map, UnicodeToCode = BuildUnicodeToCodeMap(map) };
    }

    /// <summary>The glyph names, or those of the named base encoding when the font has no maps.</summary>
    internal string?[] GlyphNamesOrBaseEncoding()
        => CodeToGlyphName ?? BuildBaseEncodingGlyphNameTable(BuildBaseEncodingTable(EncodingName));

    /// <summary>How a simple font's embedded program finds the glyph of a code.</summary>
    private enum GlyphSelection
    {
        /// <summary>Nothing is embedded.</summary>
        NotEmbedded,

        /// <summary>A <c>/FontFile</c> or <c>/FontFile3 /Type1C</c> program.</summary>
        ByName,

        /// <summary>A TrueType or OpenType program.</summary>
        ByCmap,
    }

    private static GlyphSelection GlyphSelectionOf(PdfDocument document, ResolvedPdfFont font)
    {
        if (font.FontDescriptor is not { } descriptor)
            return GlyphSelection.NotEmbedded;
        if (descriptor.GetOptional("FontFile") != null)
            return GlyphSelection.ByName;
        if (descriptor.ResolveStream(document, "FontFile3") is { } program)
            return program.ResolveName(document, "Subtype") == "Type1C" ? GlyphSelection.ByName : GlyphSelection.ByCmap;
        return descriptor.GetOptional("FontFile2") != null ? GlyphSelection.ByCmap : GlyphSelection.NotEmbedded;
    }

    // Decode a raw PDF character code to its Unicode char under a font's
    // encoding. Prefers the /Differences-derived map when present, otherwise
    // falls back to the named base encoding (WinAnsi/MacRoman). Takes the
    // encoding as parameters (rather than reading CurrentFont) so it can be
    // called both mid-resolution — while codeToUnicode/encodingName are still
    // being built, not yet packed into a
    // ResolvedRenderFont — and post-resolution from render-time call sites,
    // which pass CurrentFont's values explicitly.
    internal static char GetUnicodeForCode(byte code, char[]? codeToUnicode, string encodingName)
    {
        if (codeToUnicode != null)
            return codeToUnicode[code];
        return encodingName switch
        {
            "ZapfDingbatsEncoding" => ZapfDingbatsEncoding.Decode(code),
            "MacRomanEncoding" => MacRomanEncoding.Decode(code),
            _ => WinAnsiEncoding.Decode(code),
        };
    }

    // Build code→Unicode (and inverse) tables for a font whose /Encoding is a
    // dictionary. Seeds from the named base encoding (WinAnsi/MacRoman), then
    // overlays entries from the /Differences array. Per PDF spec 9.6.5:
    // Differences is a sequence of numbers (starting code) and names (glyph
    // names), e.g. [32 /space /exclam /quotedbl 39 /quoteright].
    private static FontEncodingMaps FromDifferences(
        PdfDocument document, PdfDictionary encodingDict, string baseEncoding)
    {
        var map = BuildBaseEncodingTable(baseEncoding);
        var glyphNames = BuildBaseEncodingGlyphNameTable(map);

        foreach (var (code, name, _) in EncodingDifferences.Read(document.Resolve, encodingDict).Entries)
        {
            if (code is < 0 or > 255) continue;
            glyphNames[code] = name;
            map[code] = AdobeGlyphList.TryGet(name, out var ch) ? ch : '\0';
        }

        return new FontEncodingMaps(baseEncoding, map, glyphNames, BuildUnicodeToCodeMap(map));
    }

    /// <summary>The .notdef marker a non-embedded font's unnamed code decodes to; never drawn (#2208).</summary>
    private const char NotdefMarker = '\uFFFD';

    /// <summary>
    /// Code → character and code → glyph name from the font's effective
    /// encoding. A code with no name is .notdef: for a substitute face it gets
    /// <see cref="NotdefMarker"/>, which keeps the string aligned with its bytes
    /// and draws nothing.
    /// </summary>
    private static FontEncodingMaps FromEncoding(
        SimpleFontEncoding encoding, string encodingName, bool markNotdef)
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

        return new FontEncodingMaps(encodingName, map, glyphNames, BuildUnicodeToCodeMap(map));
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

    internal static char[] BuildBaseEncodingTable(string encodingName)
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

    internal static bool HasAnyGlyphNames(string?[]? names)
        => names != null && names.Any(static name => !string.IsNullOrEmpty(name));
}
