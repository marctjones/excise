using System.Text;
using Excise.Core.Primitives;

namespace Excise.Core.Fonts;

/// <summary>
/// Resolves a character code (and, under a registered encoding CMap, its CID)
/// to Unicode: the ONE cascade both content state machines decode through.
///
/// <para><b>Why it exists (#981).</b> This cascade lived privately in
/// <see cref="TextExtractor"/> and ran to nine steps.
/// <see cref="Content.ContentStreamParser"/> had its own, three steps long —
/// /ToUnicode stream, registered CID→Unicode, WinAnsi — and a comment claiming
/// it "mirrors TextExtractor.DecodeCharacter" that was the opposite of the
/// truth. Redaction matches page LETTERS (TextExtractor) against operator TEXT
/// (ContentStreamParser) in LetterFinder, so wherever the two decoded the same
/// bytes differently, the match failed and glyph-level removal degraded to
/// whole-operator removal, or missed entirely. Every font shape covered by the
/// six missing steps was affected: MacRoman-encoded Type1, /Differences-remapped
/// simple fonts, non-embedded CIDFontType2, symbolic TrueType, embedded
/// Identity-H, and /ToUnicode /Identity-H as a NAME.</para>
///
/// <para><b>The cascade, in priority order</b> — earlier steps are the
/// producer's own declarations, later ones are recovery heuristics:</para>
/// <list type="number">
/// <item>/ToUnicode CMap STREAM (§9.10.3).</item>
/// <item>/ToUnicode as the predefined CMap NAME /Identity-H|V: the 2-byte code
/// IS the UTF-16BE scalar (#715).</item>
/// <item>Registered CID→Unicode, the Adobe-&lt;Ordering&gt;-UCS2 CMap for the
/// font's /CIDSystemInfo (§9.10.2 method (b), #515). Passed IN rather than
/// built here: both callers already derive it inside their own CID machinery,
/// which also owns the codespace segmentation it comes with.</item>
/// <item>Embedded font program's own cmap read in REVERSE, for an embedded
/// Type0 + Identity-H|V with no /ToUnicode (#515 slice 3).</item>
/// <item>/Encoding &lt;&lt; /Differences &gt;&gt; glyph names, then that
/// dictionary's /BaseEncoding (#662).</item>
/// <item>/Encoding as the NAME /WinAnsiEncoding or /MacRomanEncoding.</item>
/// <item>Standard Macintosh glyph order, for a NON-embedded Identity
/// CIDFontType2 (#532).</item>
/// <item>Simple symbolic TrueType (3,0) cmap (#791).</item>
/// <item>WinAnsi, the historical default.</item>
/// </list>
///
/// <para>Immutable and derived entirely from one font dictionary, so callers
/// cache one instance per /Font resource and share it across every Tf that
/// selects it. The registered CID map is the one input that is NOT font-dict
/// state at this level, which is why it is a Decode parameter — keeping this
/// object cacheable without a second construction phase.</para>
/// </summary>
internal sealed class GlyphUnicodeDecoder
{
    /// <summary>
    /// The decoder for "no font resolved" — WinAnsi only, which is what both
    /// machines did before a /Tf named a resolvable font.
    /// </summary>
    public static readonly GlyphUnicodeDecoder None = new(null, null);

    private readonly Func<PdfObject, PdfObject>? _resolve;
    private readonly Dictionary<int, string>? _toUnicodeMap;
    private readonly bool _toUnicodeIdentity;
    private readonly Dictionary<int, string>? _embeddedCidToUnicode;
    private readonly SimpleFontEncoding? _encoding;
    private readonly bool _useStandardMacGlyphOrder;
    private readonly Dictionary<int, string>? _simpleSymbolCodeToUnicode;
    private readonly PdfDictionary? _font;

    private GlyphUnicodeDecoder(Func<PdfObject, PdfObject>? resolve, PdfDictionary? font)
    {
        _resolve = resolve;
        _font = font;
        if (resolve == null || font == null)
            return;

        // Order matters and is TextExtractor.LoadFontDerivedState's, unchanged:
        // every heuristic below the /ToUnicode stream is gated on that stream
        // being absent.
        _toUnicodeMap = LoadToUnicodeMap(font);
        _encoding = SimpleFontEncoding.Build(resolve, font);
        _toUnicodeIdentity = _toUnicodeMap == null && ToUnicodeIsIdentity(font);
        _useStandardMacGlyphOrder = _toUnicodeMap == null && UsesStandardMacGlyphOrderFallback(font);
        _embeddedCidToUnicode = _toUnicodeMap == null ? LoadEmbeddedCidToUnicodeMap(font) : null;
        _simpleSymbolCodeToUnicode = _toUnicodeMap == null ? LoadSimpleSymbolTrueTypeMap(font) : null;
    }

    /// <summary>Build the decoder for one font dictionary and object resolver.</summary>
    public static GlyphUnicodeDecoder Build(
        Func<PdfObject, PdfObject>? resolve,
        PdfDictionary? font) =>
        resolve == null || font == null ? None : new GlyphUnicodeDecoder(resolve, font);

    /// <summary>
    /// True when the font declared a /ToUnicode CMap STREAM. Callers gate their
    /// registered-CID-map lookup on this: a producer-declared stream wins
    /// outright over the ordering map (§9.10.2).
    /// </summary>
    public bool HasToUnicodeStreamMap => _toUnicodeMap != null;

    /// <summary>
    /// True when /ToUnicode is the predefined CMap NAME /Identity-H or
    /// /Identity-V rather than a stream (#715).
    /// </summary>
    public bool ToUnicodeIsIdentityName => _toUnicodeIdentity;


    /// <param name="charCode">The source character code from the content stream.</param>
    /// <param name="cid">The CID <paramref name="charCode"/> maps to — differs
    /// from the code only under a registered encoding CMap (#515); everywhere
    /// else callers pass the code itself.</param>
    public string Decode(int charCode, int cid, IReadOnlyDictionary<int, string>? registeredCidToUnicode)
    {
        // First, check ToUnicode map (highest priority)
        if (_toUnicodeMap != null && _toUnicodeMap.TryGetValue(charCode, out var unicode))
        {
            return RecoverSymbolPrivateUse(unicode);
        }

        // Predefined /ToUnicode /Identity-H|/Identity-V (a CMap NAME, so no map
        // was built above): the 2-byte code IS the UTF-16BE Unicode scalar.
        // Decode it directly — the WinAnsi default below is only identity by
        // coincidence and mis-maps codes 128–159 (#715 / #515).
        if (_toUnicodeIdentity && charCode is >= 0 and <= 0xFFFF && !char.IsSurrogate((char)charCode))
        {
            return CharToString((char)charCode);
        }

        // Registered CID→Unicode (#515 slice 2): the Adobe-<Ordering>-UCS2 CMap
        // for the font's /CIDSystemInfo ordering, keyed by CID (== code for
        // Identity-H/V; mapped through the registered encoding CMap otherwise).
        // Spec-defined (§9.10.2 method (b)), so it outranks the embedded
        // reverse-cmap and Mac-glyph-order heuristics below; CIDs the ordering
        // map doesn't cover fall through rather than inventing a mapping.
        if (registeredCidToUnicode != null && registeredCidToUnicode.TryGetValue(cid, out var orderingUnicode))
        {
            return orderingUnicode;
        }

        // Embedded Type0 + Identity-H/V + no /ToUnicode (#515 slice 3): the
        // 2-byte code is a CID whose GID lives in the EMBEDDED font program,
        // so the program's own cmap/charset — read in reverse — is the
        // authoritative GID→Unicode source (higher priority than any
        // glyph-order guess; #532's Mac-order fallback stays scoped to
        // non-embedded fonts). Codes the embedded map doesn't cover fall
        // through to the existing behavior rather than inventing a mapping.
        if (_embeddedCidToUnicode != null && _embeddedCidToUnicode.TryGetValue(charCode, out var embeddedUnicode))
        {
            return embeddedUnicode;
        }

        // The font's effective encoding (#2213, one resolver for every
        // consumer): a /Differences name for this exact code wins (#662); a
        // code whose base is a named WinAnsi or MacRoman encoding reads that
        // table, as it always has (so 0xA0 stays U+00A0). An unrecognised
        // /Differences name falls through to the steps below rather than
        // inventing a mapping.
        if (_encoding != null)
        {
            if (_encoding.IsDifference(charCode))
            {
                if (_encoding.Unicode(charCode) is { } mapped)
                    return mapped;
            }
            else if (_encoding.Base is SimpleFontEncoding.BaseKind.WinAnsi or SimpleFontEncoding.BaseKind.MacRoman
                     && _encoding.BaseUnicode(charCode) is { } named)
            {
                return named;
            }
        }

        // Non-embedded Type0/CIDFontType2, Identity-H/V, no /ToUnicode (#532):
        // the 2-byte charCode is the CID = GID (Identity), and with no embedded
        // font program there is no cmap to give GID→Unicode. Reading the GID as
        // a Latin-1 code point (the default below) garbles the text — e.g.
        // issue4722.pdf's "DESCRIPTION" came out "'(6&5,37,21" (a fixed −29
        // shift). The producing app laid the text out against a TrueType font in
        // the standard Macintosh order, so GID→name→Unicode recovers it, matching
        // mutool/pdf.js. Scoped to non-embedded so it never overrides an embedded
        // font's real (possibly subset-reordered) glyph mapping.
        if (_useStandardMacGlyphOrder && StandardMacGlyphOrder.TryGetName(charCode, out var macName))
        {
            var macUnicode = GlyphNameToUnicode(macName);
            if (macUnicode != null)
                return macUnicode;
        }

        // Simple symbolic TrueType with a (3,0) symbol cmap and no ToUnicode/no
        // Encoding (#791): the content byte selects a glyph through the embedded
        // font's (3,0)/F000 cmap, and that glyph's Unicode is recovered from its
        // post name / Unicode cmap. Consulted last so any explicit encoding above
        // still wins; only fires when the embedded program actually resolves this
        // code to a real (non-PUA) Unicode. Without it the byte is echoed through
        // WinAnsi below — the silent mis-decode that bounds redaction.
        if (_simpleSymbolCodeToUnicode != null
            && _simpleSymbolCodeToUnicode.TryGetValue(charCode, out var symbolUnicode))
        {
            return symbolUnicode;
        }

        // The built-in base (ISO 32000-2 §9.6.5, Table 112): an embedded Type 1
        // program's own encoding (#2200), Symbol's and ZapfDingbats' (#2214),
        // StandardEncoding for any other non-embedded Type 1 (#2213). Consulted
        // after the symbolic TrueType cmap above, as #2200 placed it. Names
        // with no Unicode value fall through rather than inventing one. A
        // /Differences code never reads the base: the difference replaced it
        // for that code, even when it names .notdef.
        if (_encoding != null
            && !_encoding.IsDifference(charCode)
            && _encoding.Base is not (SimpleFontEncoding.BaseKind.WinAnsi or SimpleFontEncoding.BaseKind.MacRoman)
            && _encoding.BaseUnicode(charCode) is { } builtInUnicode)
        {
            return builtInUnicode;
        }

        // A code no encoding names (.notdef, which draws nothing): the
        // historical WinAnsi reading, so extraction keeps a character for it.
        return DecodeWinAnsi(charCode);
    }

    private Dictionary<int, string>? LoadToUnicodeMap(PdfDictionary? font)
    {
        if (font == null)
            return null;

        var toUnicodeObj = font.GetOptional("ToUnicode");
        if (toUnicodeObj == null)
            return null;

        // Resolve the reference
        var resolved = _resolve!(toUnicodeObj);
        if (resolved is not PdfStream stream)
            return null;

        // If CMap parsing fails, fall back to encoding
        return ReadToUnicode(stream, out _);
    }

    /// <summary>
    /// The map of a <c>/ToUnicode</c> stream, or null when nothing of it can be read.
    /// <paramref name="damaged"/> when the stream or the map is broken, so the text of
    /// the font may not be fully read (#2574): of a broken Flate stream, the part before
    /// the damage is read, as Poppler does.
    /// </summary>
    internal static Dictionary<int, string>? ReadToUnicode(PdfStream stream, out bool damaged)
    {
        damaged = false;
        byte[]? data;
        try
        {
            data = stream.DecodedData;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            damaged = true;
            data = stream.Filters is ["FlateDecode" or "Fl"] && stream.DecodeParams.Count == 0
                ? Filters.FlateFilterDecoder.DecodeUntilDamage(stream.EncodedData, MaxDamagedToUnicodeBytes)
                : null;
            if (data is not { Length: > 0 }) return null;
        }

        try
        {
            var parser = ToUnicodeCMapParser.ParseDetailed(data);
            damaged |= parser.IsDamaged;
            return damaged && parser.Mapping.Count == 0 ? null : (Dictionary<int, string>)parser.Mapping;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            damaged = true;
            return null;
        }
    }

    private const int MaxDamagedToUnicodeBytes = 4 * 1024 * 1024;


    /// <summary>
    /// True when <paramref name="font"/> is a non-embedded Type0 font with
    /// Identity-H/V encoding — the class for which the standard Macintosh glyph
    /// order is the correct GID→Unicode fallback when there is no <c>/ToUnicode</c>
    /// CMap (see <see cref="DecodeCharacter"/>). Embedded descendants are excluded
    /// because their (often subset-reordered) glyph order is authoritative and a
    /// standard-order guess would corrupt correct output. #532.
    /// </summary>
    /// <summary>
    /// True when the font's <c>/ToUnicode</c> is the predefined-CMap name
    /// <c>/Identity-H</c> or <c>/Identity-V</c> (as opposed to a stream). Such a
    /// ToUnicode declares code == Unicode (UTF-16BE); see <see cref="DecodeCharacter"/>.
    /// #715 / #515.
    /// </summary>
    private bool ToUnicodeIsIdentity(PdfDictionary? font)
    {
        if (font == null)
            return false;
        var toUnicode = _resolve!(font.GetOptional("ToUnicode") ?? PdfNull.Instance);
        return toUnicode is PdfName name && (name.Value == "Identity-H" || name.Value == "Identity-V");
    }

    private bool UsesStandardMacGlyphOrderFallback(PdfDictionary? font)
    {
        if (font == null || font.GetNameOrNull("Subtype") != "Type0")
            return false;

        // A present /ToUnicode is the producer's own declared code→Unicode map —
        // even a predefined-CMap NAME like /Identity-H (which we don't build a
        // lookup table from) means "code == Unicode" and must not be overridden
        // by a standard-glyph-order guess. issue12418_reduced.pdf uses
        // /ToUnicode /Identity-H and extracts correctly without this fallback;
        // only fonts with no /ToUnicode at all are in scope. #532.
        if (font.GetOptional("ToUnicode") != null)
            return false;

        var enc = _resolve!(font.GetOptional("Encoding") ?? PdfNull.Instance);
        if (enc is not PdfName encName || (encName.Value != "Identity-H" && encName.Value != "Identity-V"))
            return false;

        var descObj = _resolve!(font.GetOptional("DescendantFonts") ?? PdfNull.Instance);
        var descendant = descObj switch
        {
            PdfArray arr when arr.Count > 0 => _resolve!(arr[0]) as PdfDictionary,
            PdfDictionary d => d,
            _ => null,
        };
        if (descendant == null)
            return false;

        if (_resolve!(descendant.GetOptional("FontDescriptor") ?? PdfNull.Instance)
            is not PdfDictionary fd)
            return true; // no descriptor → treat as non-embedded

        var embedded = fd.GetOptional("FontFile2") != null
            || fd.GetOptional("FontFile3") != null
            || fd.GetOptional("FontFile") != null;
        return !embedded;
    }

    /// <summary>
    /// For an EMBEDDED Type0 font with Identity-H/V encoding and no
    /// <c>/ToUnicode</c> (#515 slice 3), builds a code (CID) → Unicode map by
    /// reading the embedded font program's own character map in REVERSE:
    /// <list type="bullet">
    /// <item><c>/FontFile2</c> (CIDFontType2 TrueType): the font's cmap table is
    /// Unicode→GID; reversed it is GID→Unicode. <c>/CIDToGIDMap</c> is honored —
    /// for a stream, code→CID→GID first; for <c>/Identity</c> (or absent),
    /// CID == GID.</item>
    /// <item><c>/FontFile3</c> (CIDFontType0 CFF): a non-CID-keyed CFF names its
    /// glyphs, so GID→name→Unicode via the Adobe Glyph List (the CID is the
    /// glyph index, through a <c>/CIDToGIDMap</c> stream when there is one,
    /// #2232); a CID-keyed CFF has no glyph names, so
    /// Unicode is only recoverable from an OpenType wrapper's sfnt cmap
    /// (charset gives CID→GID).</item>
    /// </list>
    /// Returns null when the font is out of scope (non-Type0, has /ToUnicode,
    /// non-Identity encoding, not embedded) or the embedded program yields no
    /// mappings — callers then fall through to the pre-existing behavior.
    /// Scope mirrors #532's guards exactly, on the opposite (embedded) side.
    /// </summary>
    private Dictionary<int, string>? LoadEmbeddedCidToUnicodeMap(PdfDictionary? font)
    {
        if (font == null || font.GetNameOrNull("Subtype") != "Type0")
            return null;

        // A present /ToUnicode (stream or predefined name) is the producer's
        // declared map and wins; this path is only for fonts with none at all.
        if (font.GetOptional("ToUnicode") != null)
            return null;

        var enc = _resolve!(font.GetOptional("Encoding") ?? PdfNull.Instance);
        if (enc is not PdfName encName || (encName.Value != "Identity-H" && encName.Value != "Identity-V"))
            return null;

        Dictionary<int, string>? map = null;
        try
        {
            var descObj = _resolve!(font.GetOptional("DescendantFonts") ?? PdfNull.Instance);
            var descendant = descObj switch
            {
                PdfArray arr when arr.Count > 0 => _resolve!(arr[0]) as PdfDictionary,
                PdfDictionary d => d,
                _ => null,
            };
            if (descendant != null
                && _resolve!(descendant.GetOptional("FontDescriptor") ?? PdfNull.Instance)
                    is PdfDictionary fd)
            {
                // Re-keyed by CID through the /CIDToGIDMap stream with the
                // renderer's rule, so text that draws also extracts (#2251).
                // An unreadable stream is identity, as the renderer draws it,
                // not a reason to drop the program's map (#2261).
                CidToGidMapPolicy.TryReadApplicableStreamMap(descendant, _resolve!, out var cidToGid);
                if (_resolve!(fd.GetOptional("FontFile2") ?? PdfNull.Instance) is PdfStream ff2)
                    map = RekeyByCid(BuildGidToUnicodeFromTrueType(ff2.DecodedData), cidToGid);
                else if (_resolve!(fd.GetOptional("FontFile3") ?? PdfNull.Instance) is PdfStream ff3)
                    map = RekeyByCid(BuildCidToUnicodeFromCff(ff3.DecodedData), cidToGid);
            }
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            // Malformed/truncated embedded program — fall back to existing
            // behavior rather than failing extraction.
            map = null;
        }

        if (map is { Count: 0 })
            map = null;
        return map;
    }

    /// <summary>
    /// Builds code→Unicode for a SIMPLE (non-Type0) SYMBOLIC TrueType font that
    /// carries a Microsoft-Symbol <c>(3,0)</c> cmap subtable and no
    /// <c>/ToUnicode</c> / no <c>/Encoding</c> (#791). The content byte selects a
    /// glyph through the embedded program's (3,0) cmap (F000-offset per ISO
    /// 32000-2 §9.6.6.4); that glyph's Unicode is recovered from the program's
    /// <c>post</c> glyph names (or a Unicode cmap subtable, if present). Returns
    /// null when out of scope, so the existing WinAnsi fallback is untouched for
    /// every other simple font — keeping the change off the extraction-parity
    /// corpus except where a real (3,0) symbol font would otherwise mis-decode.
    /// </summary>
    private Dictionary<int, string>? LoadSimpleSymbolTrueTypeMap(PdfDictionary? font)
    {
        if (font == null || font.GetNameOrNull("Subtype") != "TrueType")
            return null;
        // Scope to symbolic fonts with no producer-declared encoding — those are
        // the fonts the WinAnsi fallback silently mis-decodes. A present
        // /ToUnicode or /Encoding is the producer's own map and is handled above.
        if (font.GetOptional("ToUnicode") != null || font.GetOptional("Encoding") != null)
            return null;

        Dictionary<int, string>? map = null;
        try
        {
            if (_resolve!(font.GetOptional("FontDescriptor") ?? PdfNull.Instance)
                    is PdfDictionary fd
                && (fd.GetInt("Flags", 0) & 0x4) != 0 // bit 3: Symbolic
                && _resolve!(fd.GetOptional("FontFile2") ?? PdfNull.Instance) is PdfStream ff2)
            {
                var ttf = TrueTypeFontFile.Parse(ff2.DecodedData);
                if (ttf.HasSymbolCmap)
                    map = BuildSymbolCodeToUnicode(ttf);
            }
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            map = null; // malformed embedded program — keep existing behavior
        }

        if (map is { Count: 0 })
            map = null;
        return map;
    }

    /// <summary>
    /// code (0..255) → Unicode for a symbolic TrueType: symbol-cmap code→gid, then
    /// gid→Unicode from the program's own Unicode cmap (non-PUA) or post glyph
    /// names. Skips codes whose only recovery is a Private-Use scalar — those are
    /// genuinely unrecoverable and must fall through rather than emit PUA garbage.
    /// The <see cref="Redaction.HiddenTextDetector"/> audit calls it for the
    /// fonts this decoder skips, those WITH an <c>/Encoding</c> (#796).
    /// </summary>
    internal static Dictionary<int, string> BuildSymbolCodeToUnicode(TrueTypeFontFile ttf)
    {
        // gid → non-PUA Unicode from a Unicode cmap subtable, if the font has one.
        var gidToCp = ReverseCmap(ttf.Cmap);
        var result = new Dictionary<int, string>();
        for (int code = 0; code <= 0xFF; code++)
        {
            int gid = ttf.GidForSymbolByte(code);
            if (gid == 0) continue;

            string? unicode = null;
            if (gidToCp.TryGetValue(gid, out var cp) && !IsPrivateUse(cp))
                unicode = char.ConvertFromUtf32(cp);
            if (unicode == null)
            {
                var name = ttf.GlyphName(gid);
                if (name != null) unicode = GlyphNameToUnicode(name);
            }
            if (unicode is { Length: > 0 } && !IsPrivateUse(char.ConvertToUtf32(unicode, 0)))
                result[code] = unicode;
        }
        return result;
    }

    /// <summary>
    /// GID→Unicode for an embedded TrueType program (reverse of its cmap).
    /// Returns null when the program has no usable cmap (common for subsets
    /// that drop it — exactly the case where no mapping should be invented).
    /// </summary>
    private static Dictionary<int, string>? BuildGidToUnicodeFromTrueType(byte[] fontData)
    {
        TrueTypeFontFile ttf;
        try
        {
            ttf = TrueTypeFontFile.Parse(fontData);
        }
        catch (NotSupportedException)
        {
            return null; // no cmap table / unsupported flavor
        }

        var gidToCodepoint = ReverseCmap(ttf.Cmap);
        if (gidToCodepoint.Count == 0)
            return null;

        var byGid = new Dictionary<int, string>(gidToCodepoint.Count);
        foreach (var (gid, cp) in gidToCodepoint)
            byGid[gid] = char.ConvertFromUtf32(cp);
        return byGid;
    }

    /// <summary>
    /// Re-keys a GID-keyed map by CID through a <c>/CIDToGIDMap</c> stream that
    /// <see cref="CidToGidMapPolicy"/> says applies: any CIDFontType2, or a
    /// non-CID-keyed CFF under a CIDFontType0 (#2232). The renderer's rule: an
    /// in-range entry is the glyph (GID 0 maps nothing), and a CID beyond the
    /// stream is its own glyph index, as mutool, poppler and Ghostscript draw
    /// it (#2251).
    /// </summary>
    private static Dictionary<int, string>? RekeyByCid(Dictionary<int, string>? byGid, ushort[]? cidToGid)
    {
        if (byGid == null || cidToGid == null)
            return byGid;
        var byCid = new Dictionary<int, string>();
        for (int cid = 0; cid < cidToGid.Length; cid++)
        {
            if (cidToGid[cid] != 0 && byGid.TryGetValue(cidToGid[cid], out var unicode))
                byCid[cid] = unicode;
        }
        foreach (var (gid, unicode) in byGid)
        {
            if (gid >= cidToGid.Length)
                byCid[gid] = unicode;
        }
        return byCid;
    }

    /// <summary>
    /// CID→Unicode for an embedded /FontFile3 program: raw CFF (Subtype
    /// /Type1C or /CIDFontType0C) or OpenType-wrapped CFF (Subtype /OpenType).
    /// </summary>
    private static Dictionary<int, string>? BuildCidToUnicodeFromCff(byte[] fontData)
    {
        // OpenType wrapper: its sfnt cmap is a direct Unicode→GID map (reverse
        // it), and the raw CFF table inside carries the charset/CID data.
        Dictionary<int, int>? gidToCodepoint = null;
        byte[]? cff = fontData;
        if (fontData.Length >= 4 && IsSfnt(ReadU32(fontData, 0)))
        {
            try
            {
                gidToCodepoint = ReverseCmap(TrueTypeFontFile.Parse(fontData).Cmap);
            }
            catch (NotSupportedException)
            {
                gidToCodepoint = null;
            }
            cff = ExtractSfntTable(fontData, "CFF ");
        }

        var info = cff != null ? CffParser.Parse(cff) : null;
        var result = new Dictionary<int, string>();

        if (info is { IsCidKeyed: true })
        {
            // CID-keyed CFF: charset gives CID→GID, but glyphs have no names —
            // Unicode is only recoverable via an sfnt cmap (OpenType wrapper).
            if (gidToCodepoint == null || info.CidToGlyph == null)
                return null;
            foreach (var (cid, gid) in info.CidToGlyph)
            {
                if (gid != 0 && gidToCodepoint.TryGetValue(gid, out var cp))
                    result[cid] = char.ConvertFromUtf32(cp);
            }
            return result;
        }

        if (info != null && info.GlyphNames.Length > 0)
        {
            // Non-CID-keyed CFF as a CIDFontType0 descendant: the CID is the
            // glyph index, through /CIDToGIDMap when it is a stream (the
            // caller re-keys, #2232). GID→name→Unicode via
            // the AGL / uniXXXX convention; sfnt cmap as a secondary source.
            for (int gid = 1; gid < info.GlyphNames.Length; gid++)
            {
                var name = info.GlyphNames[gid];
                if (!string.IsNullOrEmpty(name))
                {
                    var unicode = GlyphNameToUnicode(name);
                    if (unicode != null)
                    {
                        result[gid] = unicode;
                        continue;
                    }
                }
                if (gidToCodepoint != null && gidToCodepoint.TryGetValue(gid, out var cp))
                    result[gid] = char.ConvertFromUtf32(cp);
            }
            return result;
        }

        // No usable CFF info; fall back to the sfnt cmap alone (CID == GID).
        if (gidToCodepoint != null)
        {
            foreach (var (gid, cp) in gidToCodepoint)
                result[gid] = char.ConvertFromUtf32(cp);
            return result;
        }
        return null;
    }

    /// <summary>
    /// Reverses a font cmap (Unicode codepoint → GID) into GID → codepoint.
    /// When several codepoints share a GID, a non-Private-Use codepoint beats a
    /// Private-Use one, then the smaller codepoint wins — deterministic, and
    /// avoids emitting PUA garbage when a subset also maps a real character.
    /// </summary>
    private static Dictionary<int, int> ReverseCmap(IReadOnlyDictionary<int, int> unicodeToGid)
    {
        var gidToCodepoint = new Dictionary<int, int>();
        foreach (var (cp, gid) in unicodeToGid)
        {
            if (gid == 0 || cp <= 0 || cp > 0x10FFFF || (cp >= 0xD800 && cp <= 0xDFFF))
                continue;
            if (!gidToCodepoint.TryGetValue(gid, out var existing) || PreferCodepoint(cp, existing))
                gidToCodepoint[gid] = cp;
        }
        return gidToCodepoint;
    }

    private static bool PreferCodepoint(int candidate, int existing)
    {
        bool candidatePua = IsPrivateUse(candidate);
        bool existingPua = IsPrivateUse(existing);
        if (candidatePua != existingPua)
            return existingPua; // prefer the non-PUA codepoint
        return candidate < existing;
    }

    private static bool IsPrivateUse(int cp) =>
        (cp >= 0xE000 && cp <= 0xF8FF) || cp >= 0xF0000;

    private static bool IsSfnt(int sfntVersion) =>
        sfntVersion == 0x4F54544F   // 'OTTO' (CFF-based OpenType)
        || sfntVersion == 0x00010000
        || sfntVersion == 0x74727565; // 'true'

    /// <summary>Extracts a table's bytes from an sfnt (OpenType) container, or null.</summary>
    private static byte[]? ExtractSfntTable(byte[] data, string tag)
    {
        if (data.Length < 12 || tag.Length != 4)
            return null;
        int numTables = (data[4] << 8) | data[5];
        for (int i = 0, p = 12; i < numTables && p + 16 <= data.Length; i++, p += 16)
        {
            if (data[p] == tag[0] && data[p + 1] == tag[1] && data[p + 2] == tag[2] && data[p + 3] == tag[3])
            {
                int offset = ReadU32(data, p + 8);
                int length = ReadU32(data, p + 12);
                if (offset < 0 || length <= 0 || (long)offset + length > data.Length)
                    return null;
                var table = new byte[length];
                Array.Copy(data, offset, table, 0, length);
                return table;
            }
        }
        return null;
    }

    private static int ReadU32(byte[] data, int offset) =>
        (data[offset] << 24) | (data[offset + 1] << 16) | (data[offset + 2] << 8) | data[offset + 3];

    /// <summary>A PostScript glyph name's Unicode value (<see cref="GlyphNames.ToUnicode"/>).</summary>
    private static string? GlyphNameToUnicode(string glyphName) => GlyphNames.ToUnicode(glyphName);

    /// <summary>
    /// Symbol fonts often write <c>/ToUnicode</c> as U+F000 plus the Symbol code
    /// (#2802). Those private-use characters are not what a reader copies: the
    /// Symbol encoding names the real character, so U+F02B is + and U+F03D is =.
    /// </summary>
    private string RecoverSymbolPrivateUse(string unicode)
    {
        // The character first: this runs for every glyph, and looking up the font's name is the slow part.
        if (unicode.Length != 1 || unicode[0] is < '\uF020' or > '\uF0FF')
            return unicode;
        if (_font == null || _resolve == null || !IsSymbolFont(_font))
            return unicode;

        var name = SymbolEncoding.Names[unicode[0] - 0xF000];
        var recovered = name == null ? null : GlyphNameToUnicode(name);
        return recovered is { Length: > 0 } && !IsPrivateUse(char.ConvertToUtf32(recovered, 0))
            ? recovered
            : unicode;
    }

    private bool IsSymbolFont(PdfDictionary font)
    {
        if (NamesSymbol(font.GetNameOrNull("BaseFont")))
            return true;
        if (_resolve!(font.GetOptional("DescendantFonts") ?? PdfNull.Instance) is not PdfArray descendants || descendants.Count == 0)
            return false;
        return _resolve(descendants[0]) is PdfDictionary descendant && NamesSymbol(descendant.GetNameOrNull("BaseFont"));
    }

    private static bool NamesSymbol(string? baseFont)
    {
        if (string.IsNullOrEmpty(baseFont))
            return false;
        var bare = baseFont.Length > 7 && baseFont[6] == '+' ? baseFont[7..] : baseFont;
        return bare.Contains("Symbol", StringComparison.OrdinalIgnoreCase);
    }

    private static string DecodeWinAnsi(int charCode) => CharToString(WinAnsiEncoding.Decode(charCode));

    // Single-character string cache (#600, widened to the BMP by #1485): the
    // decode fallbacks (DecodeWinAnsi/identity) allocated a
    // fresh one-char string per glyph, and every /ToUnicode map re-parsed per
    // page held its own copy of each value, so a retained letter model kept
    // tens of thousands of equal one-char strings alive. Cached instances are
    // value-equal to what ToString() produced; Letter.Value is only ever
    // compared by value. Blocks of 256 are allocated on first use, so the
    // table is bounded at 65,536 strings however hostile the document.
    private static readonly string?[]?[] SingleCharStringBlocks = new string?[]?[256];

    private static string CharToString(char c)
    {
        var block = SingleCharStringBlocks[c >> 8];
        if (block is null)
        {
            Interlocked.CompareExchange(ref SingleCharStringBlocks[c >> 8], new string?[256], null);
            block = SingleCharStringBlocks[c >> 8]!;
        }
        // A race stores two equal strings into the same slot; either is correct.
        return block[c & 0xFF] ??= c.ToString();
    }

    /// <summary>
    /// The shared instance for a one-character <paramref name="value"/>, or
    /// <paramref name="value"/> itself when it is longer or empty. Value-equal
    /// either way; lets a sink that RETAINS decoded text (the letter model)
    /// hold one string per character instead of one per glyph (#1485).
    /// </summary>
    internal static string ShareSingleChar(string value) =>
        value.Length == 1 ? CharToString(value[0]) : value;
}
