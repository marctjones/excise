using Excise.Core.Document;
using Excise.Fonts;
using Excise.Objects.Primitives;
using SkiaSharp;

namespace Excise.Rendering.Fonts;

/// <summary>
/// A typeface loaded from the PDF's own embedded font program, so glyphs render
/// in the face the PDF actually specifies, with the widths and kerning the
/// PDF's /Widths table was authored against, and how codes find its glyphs.
/// </summary>
/// <param name="Typeface">Owned by whoever loaded it: the render, or the kept fonts.</param>
/// <param name="ByteToGlyph">
/// Code → glyph id for a font that cannot be drawn by Unicode, or null when it
/// can. Without it such text would shape to all-.notdef and the page would
/// render blank, although the parser extracts its Unicode via /ToUnicode.
/// </param>
/// <param name="CidToGlyph">CID → glyph id of a CID-keyed CFF program.</param>
/// <param name="IsRawType1">
/// The program is a raw Type 1 /FontFile (PFA/PFB), as opposed to TrueType or
/// CFF/OpenType. Fill-mode text for these faces must keep the pre-#710 DrawText
/// (glyph mask) path: see RenderContext.FillText.
/// </param>
internal sealed record EmbeddedFont(
    SKTypeface Typeface,
    ushort[]? ByteToGlyph,
    Dictionary<int, int>? CidToGlyph = null,
    bool IsRawType1 = false)
{
    /// <summary>
    /// Loads the program <paramref name="font"/> embeds, or returns null for the
    /// substitute font: nothing usable is embedded, or the font backend refuses
    /// it. <paramref name="notes"/> gets what the user should know about that.
    /// </summary>
    internal static EmbeddedFont? Load(
        PdfDocument document, ResolvedPdfFont font, FontEncodingMaps encoding, List<string> notes)
    {
        if (font.Dictionary is not { } fontDict || EmbeddedFontProgram.Find(document, font) is not { } program)
            return null;

        return program.Kind switch
        {
            EmbeddedFontProgram.Format.Type1 => LoadType1(document, program, font, fontDict, encoding),
            EmbeddedFontProgram.Format.BareCff => LoadBareCff(document, program, font, fontDict, encoding, notes),
            _ => LoadSfnt(document, program, font, fontDict, encoding),
        };
    }

    private static EmbeddedFont? LoadType1(
        PdfDocument document, EmbeddedFontProgram program, ResolvedPdfFont font, PdfDictionary fontDict, FontEncodingMaps encoding)
    {
        if (LoadTypeface(program.Bytes) is not { } typeface)
            return null;

        return new EmbeddedFont(
            typeface,
            GlyphNameMap.TryBuildFromOpenTypeCharset(program.Bytes, encoding.CodeToGlyphName)
                ?? Type1GlyphMap.TryBuild(document, program.Bytes, fontDict, encoding, typeface)
                ?? TrueTypeByteCmap.ResolveByteCodeCmap(document, typeface, fontDict, font.ToUnicodeMap, program.Bytes, program.Descriptor)
                ?? GlyphNameMap.TryBuildFromNumericNames(encoding.CodeToGlyphName, typeface),
            IsRawType1: true);
    }

    private static EmbeddedFont? LoadSfnt(
        PdfDocument document, EmbeddedFontProgram program, ResolvedPdfFont font, PdfDictionary fontDict, FontEncodingMaps encoding)
    {
        // A loca not in glyph order hides outlines from the backend (#2179).
        // Null, and the program untouched, for every well-formed font.
        if (LoadTypeface(TrueTypeOverlapFlags.Clear(TrueTypeLocaRepair.TryRepair(program.Bytes) ?? program.Bytes)) is not { } typeface)
            return null;

        return new EmbeddedFont(
            typeface,
            GlyphNameMap.TryBuildFromOpenTypeCharset(program.Bytes, encoding.CodeToGlyphName)
                ?? TrueTypeByteCmap.ResolveByteCodeCmap(document, typeface, fontDict, font.ToUnicodeMap, program.Bytes, program.Descriptor)
                ?? GlyphNameMap.TryBuildFromNumericNames(encoding.CodeToGlyphName, typeface)
                ?? TryBuildCmaplessTrueTypeMap(document, fontDict, program.Bytes, encoding),
            CharsetOfCidFont(document, program, font));
    }

    /// <summary>
    /// CID → glyph id for a CIDFontType0 whose OpenType program holds a CID-keyed CFF; null for any other
    /// font. Its charset picks the glyph, as in a bare CFF program (ISO 32000-2, 9.7.4.2).
    /// </summary>
    private static Dictionary<int, int>? CharsetOfCidFont(PdfDocument document, EmbeddedFontProgram program, ResolvedPdfFont font)
        => PdfFontResolver.ResolveDescendantFont(font, document)?.ResolveName(document, "Subtype") == "CIDFontType0"
            && SfntTables.IsFont(program.Bytes)
            && SfntTables.Read(program.Bytes).Copy("CFF ") is { } cff
            && CffParser.Parse(cff) is { IsCidKeyed: true } info
                ? info.CidToGlyph
                : null;

    // For raw CFF (Type1C / CIDFontType0C), synthesize an OpenType container
    // so Skia can load it. The wrapper's cmap has been independently verified
    // (CffWrapperTests.Wrapped_CffSkiaCanResolveKnownGlyphs) — Skia resolves
    // every Unicode char to the correct CFF glyph index.
    // For CID-keyed CFF (Adobe-Japan1 etc.) the wrapper produces a minimal
    // cmap and CidToGlyph carries the CID → glyph index map, so RenderCidBytes
    // can dispatch glyph IDs directly.
    private static EmbeddedFont? LoadBareCff(
        PdfDocument document,
        EmbeddedFontProgram program,
        ResolvedPdfFont font,
        PdfDictionary fontDict,
        FontEncodingMaps encoding,
        List<string> notes)
    {
        var cff = CffParser.Parse(program.Bytes);
        var wrapped = cff != null ? WrapCff(document, program, cff, font, encoding) : null;
        var typeface = LoadTypeface(wrapped ?? program.Bytes);
        if (typeface == null && CffPrivateDictRepair.TryRepair(program.Bytes) is { } repaired)
        {
            // Bad hint data makes the macOS backend refuse a font whose outlines are fine (#1937).
            cff = CffParser.Parse(repaired);
            wrapped = cff != null ? WrapCff(document, program with { Bytes = repaired }, cff, font, encoding) : null;
            if (wrapped != null)
                typeface = LoadTypeface(wrapped);
        }

        if (typeface == null)
        {
            notes.Add("Embedded CFF program was rejected by the native font backend; falling back to a system typeface. Glyph shapes may differ.");
            return null;
        }

        // Sanity-probe the wrapped font — for some CFF subsets (most commonly
        // dingbat fonts produced by the XEP toolchain) Skia loads our wrapper
        // and resolves the cmap, but its CFF interpreter finds no charstring
        // outlines and silently draws nothing. Detect that and fall back to
        // the system-font path so the user at least sees *some* glyph for the
        // codepoint instead of empty whitespace.
        if (!ProducesGlyphOutlines(typeface))
        {
            notes.Add("Embedded CFF program produced no glyph outlines; falling back to a system typeface.");
            typeface.Dispose();
            return null;
        }

        return new EmbeddedFont(
            typeface,
            CffByteToGlyph(cff, encoding)
                ?? TrueTypeByteCmap.ResolveByteCodeCmap(document, typeface, fontDict, font.ToUnicodeMap, program.Bytes, program.Descriptor)
                ?? GlyphNameMap.TryBuildFromNumericNames(encoding.CodeToGlyphName, typeface),
            cff is { IsCidKeyed: true } ? cff.CidToGlyph : null);
    }

    /// <summary>
    /// The charset map of a name-keyed CFF program. The charset of a CID-keyed one
    /// stores CIDs, not glyph names.
    /// </summary>
    private static ushort[]? CffByteToGlyph(CffParser.CffFontInfo? cff, FontEncodingMaps encoding)
        => cff is { IsCidKeyed: false } ? GlyphNameMap.TryBuildFromCharset(cff, encoding.CodeToGlyphName) : null;

    /// <summary>
    /// Last resort for a simple TrueType font whose program has no <c>cmap</c>
    /// (#2177): the code's glyph name under the font's encoding, looked up in
    /// the program's <c>post</c> table. The name table is built here, not
    /// upstream, because a non-null <c>codeToGlyphName</c> changes which route
    /// every other font takes.
    /// </summary>
    private static ushort[]? TryBuildCmaplessTrueTypeMap(
        PdfDocument document,
        PdfDictionary fontDict,
        byte[] fontBytes,
        FontEncodingMaps encoding)
    {
        if (fontDict.ResolveName(document, "Subtype") == "Type0") return null;
        return CmaplessTrueTypeGlyphMap.TryBuild(fontBytes, encoding.GlyphNamesOrBaseEncoding());
    }

    /// <summary>The typeface of a font program, or null when the backend refuses it.</summary>
    private static SKTypeface? LoadTypeface(byte[] program)
    {
        lock (FontManagerLock.Instance)
        {
            try
            {
                using var data = SKData.CreateCopy(program);
                return SKTypeface.FromData(data);
            }
            catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex)) { return null; }
        }
    }

    private static bool ProducesGlyphOutlines(SKTypeface typeface)
    {
        lock (FontManagerLock.Instance)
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
    }

    private static byte[]? WrapCff(
        PdfDocument document,
        EmbeddedFontProgram program,
        CffParser.CffFontInfo cffInfo,
        ResolvedPdfFont font,
        FontEncodingMaps encoding)
    {
        var descriptor = program.Descriptor;

        // CID-keyed CFF (Adobe-Japan1 / Adobe-CNS1 / Adobe-Korea1). The
        // CFF charset stores CIDs, not glyph names, so the AdobeGlyphList
        // path doesn't apply — there's no Unicode → name → glyph chain
        // to walk. Skip cmap construction and rely on the renderer
        // dispatching glyphs via SKTextEncoding.GlyphId; CFF glyph
        // ordering is preserved by the wrapper, so the OpenType glyph
        // index Skia ultimately uses == the CFF glyph index ==
        // CidToGlyph[cid] from the descendant font's CFF.
        var (unicodeToGlyph, glyphWidths) = cffInfo.IsCidKeyed
            ? ([], [])
            : CffCmapAndWidths(cffInfo, font, encoding);

        // The program's own box is in its font units; the rest of what the PDF says is in thousandths of the em.
        short Thousandths(short units) => (short)(units * 1000 / cffInfo.UnitsPerEm);
        short xMin = Thousandths(cffInfo.XMin), yMin = Thousandths(cffInfo.YMin);
        short xMax = Thousandths(cffInfo.XMax), yMax = Thousandths(cffInfo.YMax);
        var bbox = PdfFontResolver.ResolveArray(document, descriptor, "FontBBox");
        if (bbox != null && bbox.Count >= 4)
        {
            xMin = (short)bbox.NumberAt(0, document);
            yMin = (short)bbox.NumberAt(1, document);
            xMax = (short)bbox.NumberAt(2, document);
            yMax = (short)bbox.NumberAt(3, document);
        }

        var info = new CffToOpenType.PdfFontInfo
        {
            PsName = descriptor.ResolveName(document, "FontName")
                     ?? font.Dictionary!.ResolveName(document, "BaseFont")
                     ?? "Unknown",
            UnitsPerEm = (ushort)cffInfo.UnitsPerEm,
            XMin = xMin,
            YMin = yMin,
            XMax = xMax,
            YMax = yMax,
            Ascent = (short)descriptor.ResolveNumber(document, "Ascent", 800),
            Descent = (short)descriptor.ResolveNumber(document, "Descent", -200),
            WeightClass = (ushort)Math.Clamp((int)descriptor.ResolveNumber(document, "FontWeight", 400), 1, 1000),
            UnicodeToGlyph = unicodeToGlyph,
            GlyphWidths = glyphWidths.Count > 0 ? glyphWidths : null,
        };

        return CffToOpenType.Wrap(program.Bytes, cffInfo.NumGlyphs, info);
    }

    private static (Dictionary<char, int> UnicodeToGlyph, Dictionary<int, ushort> GlyphWidths) CffCmapAndWidths(
        CffParser.CffFontInfo cffInfo, ResolvedPdfFont font, FontEncodingMaps encoding)
    {
        var unicodeToGlyph = new Dictionary<char, int>(256);
        var glyphWidths = new Dictionary<int, ushort>(256);

        // Build Unicode → glyph-index map and glyph-index → PDF-width map.
        // Both derive from walking the PDF's character codes 0..255, resolving
        // each to (Unicode, glyph name) and then looking up the glyph index in
        // the CFF charset.
        for (int code = 0; code < 256; code++)
        {
            char unicode = FontEncodingMaps.GetUnicodeForCode((byte)code, encoding.CodeToUnicode, encoding.EncodingName);
            if (unicode == '\0') continue;
            if (!AdobeGlyphList.TryGetName(unicode, out var glyphName)) continue;
            if (!cffInfo.GlyphNameToIndex.TryGetValue(glyphName, out var glyphIndex)) continue;

            if (!unicodeToGlyph.ContainsKey(unicode))
                unicodeToGlyph[unicode] = glyphIndex;

            // If /Widths covers this code, use it as the per-glyph hmtx width.
            if (WidthOf(font, code) is { } width)
                glyphWidths[glyphIndex] = width;
        }

        if (CffByteToGlyph(cffInfo, encoding) is { } byteToGlyph)
        {
            for (int code = 0; code < byteToGlyph.Length; code++)
            {
                if (byteToGlyph[code] != 0 && WidthOf(font, code) is { } width)
                    glyphWidths[byteToGlyph[code]] = width;
            }
        }

        return (unicodeToGlyph, glyphWidths);
    }

    /// <summary>The <c>/Widths</c> entry of <paramref name="code"/> as an hmtx width, or null when it has none.</summary>
    private static ushort? WidthOf(ResolvedPdfFont font, int code)
    {
        int idx = code - font.FirstChar;
        return font.Widths != null && idx >= 0 && idx < font.Widths.Length
            ? (ushort)Math.Clamp(font.Widths[idx], 0, 65535)
            : null;
    }
}
