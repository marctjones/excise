using System.Globalization;
using System.IO.Compression;
using System.Text;
using Excise.Core.Document;
using Excise.Core.Filters;
using Excise.Core.Fonts;
using Excise.Core.Primitives;

namespace Excise.Core.Graphics;

/// <summary>
/// An embedded TrueType or OpenType font drawn as a PDF <b>Type0 / Identity-H</b> composite
/// font. Unlike the base-14 <see cref="PdfFont"/>, this embeds the actual font
/// program so arbitrary Unicode (CJK, Arabic, accented Latin, …) renders, and
/// attaches a ToUnicode CMap so the text stays selectable/extractable.
///
/// <para><see cref="EncodeString"/> emits 2-byte glyph ids (Identity-H). For TrueType
/// (glyf) fonts, <see cref="BuildFontDictionary"/> installs a CIDFontType2 / FontFile2.
/// For CFF-based OpenType ('OTTO'), it installs a CIDFontType0 / FontFile3 with /Subtype
/// /Type1C, embedding a retain-GID CFF subset. Both use Identity cmap and ToUnicode for
/// extraction.</para>
/// </summary>
internal sealed class PdfTrueTypeFont : PdfFont
{
    private readonly TrueTypeFontFile _ttf;
    private readonly double _scale;            // font units -> text space at 1 pt
    private readonly HashSet<int> _usedGids;   // accumulated as text is drawn (#393)
    private readonly ToUnicodeState _toUnicode; // shared with _usedGids by every WithSize instance

    internal override bool PreferIndirectFontDictionary => true;

    // #1445: WithSize instances share this glyph set (and the parsed program), so
    // they are one embedded font. Two separate FromTrueType parses of the same
    // bytes each track their own glyphs; sharing one subset between them would
    // drop the other's glyphs, so they deliberately do not share.
    internal override object? FontProgramIdentity => _usedGids;

    public PdfTrueTypeFont(byte[] fontData, double size)
        : this(TrueTypeFontFile.Parse(fontData), new HashSet<int> { 0 }, new ToUnicodeState(), size)
    {
    }

    // Shares the parsed font + used-glyph set so the same typeface at different
    // sizes (via WithSize) embeds/subsets as ONE font with one glyph set (#398).
    private PdfTrueTypeFont(TrueTypeFontFile ttf, HashSet<int> usedGids, ToUnicodeState toUnicode, double size)
        : base("F1", SafeBaseName(ttf.PostScriptName), size)
    {
        _ttf = ttf;
        _usedGids = usedGids;
        _toUnicode = toUnicode;
        _scale = 1.0 / _ttf.UnitsPerEm;
    }

    /// <summary>
    /// The same embedded typeface at a different point size — shares the parsed
    /// font and accumulated glyph set so all sizes embed as one subsetted font.
    /// </summary>
    public override PdfFont WithSize(double size) => new PdfTrueTypeFont(_ttf, _usedGids, _toUnicode, size);

    public override double MeasureWidth(string text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        long units = 0;
        foreach (var cp in Codepoints(text))
            units += _ttf.AdvanceWidth(_ttf.GidForCodepoint(cp));
        return units * _scale * Size;
    }

    public override double Ascender => _ttf.Ascent * _scale * Size;
    public override double Descender => -_ttf.Descent * _scale * Size;
    public override double LineHeight => (_ttf.Ascent - _ttf.Descent) * _scale * Size;

    /// <summary>
    /// True when the font program has a glyph for every character (#1671). The
    /// base answer is the WinAnsi one, which is wrong here: this font is
    /// Identity-H and draws any code point its cmap covers, and it silently
    /// draws .notdef (gid 0) for one it does not — the same lossy shape as the
    /// base font's <c>?</c>. Line-break and tab characters are not glyphs and
    /// never were checked.
    /// </summary>
    public override bool CanEncodeFully(string text)
    {
        if (string.IsNullOrEmpty(text)) return true;
        foreach (var cp in Codepoints(text))
        {
            if (cp is '\n' or '\r' or '\t') continue;
            if (_ttf.GidForCodepoint(cp) == 0) return false;
        }
        return true;
    }

    internal override IReadOnlyList<string> FindUnencodableCharacters(string text)
    {
        var found = new List<string>();
        if (string.IsNullOrEmpty(text)) return found;
        foreach (var cp in Codepoints(text))
        {
            if (cp is '\n' or '\r' or '\t') continue;
            if (_ttf.GidForCodepoint(cp) != 0) continue;
            var s = cp is >= 0xD800 and <= 0xDFFF ? ((char)cp).ToString() : char.ConvertFromUtf32(cp);
            if (!found.Contains(s)) found.Add(s);
        }
        return found;
    }

    /// <summary>Encode as a hex string of 2-byte glyph ids: <c>&lt;00410042&gt;</c>.</summary>
    public override string EncodeString(string text)
    {
        var sb = new StringBuilder(text.Length * 4 + 2);
        sb.Append('<');
        bool added = false;
        foreach (var cp in Codepoints(text))
        {
            int gid = _ttf.GidForCodepoint(cp) & 0xFFFF;
            added |= _usedGids.Add(gid);
            sb.Append(gid.ToString("X4", CultureInfo.InvariantCulture));
        }
        sb.Append('>');
        if (added)
            RefreshToUnicode();
        return sb.ToString();
    }

    /// <summary>
    /// Keep <paramref name="text"/>'s glyphs in the subset even though nothing
    /// encodes them into a content stream we write — a viewer generating a form
    /// field's appearance from the field's <c>/DA</c> font picks the glyphs
    /// itself, and a subset built only from what WE drew would leave those
    /// characters as .notdef (#1435).
    /// </summary>
    internal override void ReserveGlyphs(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        bool added = false;
        foreach (var cp in Codepoints(text))
            added |= _usedGids.Add(_ttf.GidForCodepoint(cp) & 0xFFFF);
        if (added)
            RefreshToUnicode();
    }

    /// <summary>
    /// The ToUnicode streams of the font dictionaries built from this glyph set, and the
    /// glyph-to-code-point map they are written from (built once: a CJK font's cmap has
    /// tens of thousands of entries).
    /// </summary>
    private sealed class ToUnicodeState
    {
        public List<(WeakReference<PdfDocument> Document, PdfStream Stream)> Streams { get; } = new();

        public Dictionary<int, int>? GlyphToCodepoint { get; set; }
    }

    /// <summary>
    /// Keep every built ToUnicode CMap readable in memory and current with the glyphs
    /// drawn so far. Without this the CMap stayed an empty placeholder until save and was
    /// then stored encoded only, so in-memory extraction, search and text redaction of a
    /// document excise had drawn into could not read this font's text at all: an XFA form
    /// laid out at open (#1577) showed a value that redaction reported as not found.
    /// </summary>
    private void RefreshToUnicode()
    {
        if (_toUnicode.Streams.Count == 0)
            return;
        byte[] cmap = Encoding.ASCII.GetBytes(BuildToUnicodeCMap());
        byte[] comp = Deflate(cmap);
        foreach (var (owner, stream) in _toUnicode.Streams)
        {
            if (owner.TryGetTarget(out var document))
                document.UpdateEmbeddedFontObject(_usedGids,
                    () => stream.ReplaceEncoding(comp, cmap, "FlateDecode"));
            else
                stream.ReplaceEncoding(comp, cmap, "FlateDecode");
        }
    }

    internal override PdfDictionary BuildFontDictionary(PdfDocument document)
    {
        double toGlyphSpace = 1000.0 / _ttf.UnitsPerEm;   // PDF glyph space = 1000/em
        int Scale(int fontUnits) => (int)Math.Round(fontUnits * toGlyphSpace);

        // 1. Font program stream: FontFile2 for TrueType (glyf), FontFile3 for CFF.
        //    Stored as it is: FinalizeSubset compresses what a save writes, so compressing here only
        //    cost time, every time a form with fallback text was laid out again (#2629).
        PdfStream fontFileStream;
        PdfReference fontFileRef;

        if (_ttf.IsCff)
        {
            // CFF/OpenType ('OTTO'): start with the full wrapper; pre-save
            // replaces it with a retain-GID bare CFF subset once the used glyph
            // set is complete (#908).
            var ff3Dict = new PdfDictionary();
            ff3Dict.SetName("Subtype", "OpenType");
            ff3Dict.SetInt("Length", _ttf.Data.Length);
            fontFileStream = new PdfStream(ff3Dict, _ttf.Data);
            fontFileRef = document.AddIndirectObject(fontFileStream);
        }
        else
        {
            // TrueType (glyf): FontFile2, full font now; pre-save action replaces with subset.
            var ff2Dict = new PdfDictionary();
            ff2Dict.SetInt("Length1", _ttf.Data.Length);
            ff2Dict.SetInt("Length", _ttf.Data.Length);
            fontFileStream = new PdfStream(ff2Dict, _ttf.Data);
            fontFileRef = document.AddIndirectObject(fontFileStream);
        }

        // 2. FontDescriptor.
        var fd = new PdfDictionary();
        fd.SetName("Type", "FontDescriptor");
        fd.SetName("FontName", BaseFont);
        fd.SetInt("Flags", 4); // Symbolic — safe for an embedded CID font
        var bbox = new PdfArray();
        bbox.Add(Scale(_ttf.XMin)); bbox.Add(Scale(_ttf.YMin));
        bbox.Add(Scale(_ttf.XMax)); bbox.Add(Scale(_ttf.YMax));
        fd["FontBBox"] = bbox;
        fd.SetInt("ItalicAngle", 0);
        fd.SetInt("Ascent", Scale(_ttf.Ascent));
        fd.SetInt("Descent", Scale(_ttf.Descent));
        fd.SetInt("CapHeight", Scale(_ttf.Ascent));
        fd.SetInt("StemV", _ttf.IsBold ? 140 : 80);

        // Use correct font program reference based on outline format.
        if (_ttf.IsCff)
            fd["FontFile3"] = fontFileRef;
        else
            fd["FontFile2"] = fontFileRef;
        var fdRef = document.AddIndirectObject(fd);

        // CIDSet — PDF/A-1b §6.3.5 requires it for an embedded subset CID font (a
        // bitmap of which CIDs are present). Only for TrueType (glyf): that is the
        // path PDF/A-1 permits and that we genuinely subset. For CFF we embed the
        // full font, and CIDSet is optional in PDF/A-2; emitting an incomplete one
        // would FAIL PDF/A-2 §6.2.11.4.2, so we omit it. Placeholder now; the
        // pre-save action fills it once the used-CID set is final.
        PdfStream? cidSetStream = null;
        if (!_ttf.IsCff)
        {
            cidSetStream = new PdfStream(new PdfDictionary(), Array.Empty<byte>());
            fd["CIDSet"] = document.AddIndirectObject(cidSetStream);
        }

        // 3. /W advance widths for every glyph: [0 [w0 w1 w2 …]].
        var widths = new PdfArray();
        for (int g = 0; g < _ttf.GlyphCount; g++)
            widths.Add(Scale(_ttf.AdvanceWidth(g)));
        var wArr = new PdfArray();
        wArr.Add(0);
        wArr.Add((PdfObject)widths);

        // 4. CID descendant font: CIDFontType0 for CFF, CIDFontType2 for TrueType.
        var cid = new PdfDictionary();
        cid.SetName("Type", "Font");
        cid.SetName("Subtype", _ttf.IsCff ? "CIDFontType0" : "CIDFontType2");
        cid.SetName("BaseFont", BaseFont);
        var csi = new PdfDictionary();
        csi.SetString("Registry", "Adobe");
        csi.SetString("Ordering", "Identity");
        csi.SetInt("Supplement", 0);
        cid["CIDSystemInfo"] = csi;
        cid["FontDescriptor"] = fdRef;
        cid.SetName("CIDToGIDMap", "Identity");
        cid["W"] = wArr;
        var cidRef = document.AddIndirectObject(cid);

        // 5. ToUnicode CMap (placeholder; filled with only the used glyphs,
        //    compressed, by the pre-save action).
        var tu = new PdfStream(new PdfDictionary(), Array.Empty<byte>());
        var tuRef = document.AddIndirectObject(tu);
        _toUnicode.Streams.Add((new WeakReference<PdfDocument>(document), tu));
        RefreshToUnicode();

        // 6. Type0 root (returned; AddFont stores it inline in /Font).
        var type0 = new PdfDictionary();
        type0.SetName("Type", "Font");
        type0.SetName("Subtype", "Type0");
        type0.SetName("BaseFont", BaseFont);
        type0.SetName("Encoding", "Identity-H");
        var descendants = new PdfArray();
        descendants.Add((PdfObject)cidRef);
        type0["DescendantFonts"] = descendants;
        type0["ToUnicode"] = tuRef;

        // Defer subsetting to save time (when _usedGids is complete).
        document.RegisterPreSaveAction(() => document.UpdateEmbeddedFontObject(_usedGids,
            () => FinalizeSubset(fontFileStream, fd, cid, type0, tu, cidSetStream, toGlyphSpace)));
        return type0;
    }

    /// <summary>
    /// At save time: for TrueType, replace FontFile2 with a glyph subset; for CFF,
    /// replace the OTTO wrapper with a retain-GID Type1C CFF subset. Fill the ToUnicode CMap for the used glyphs (compressed),
    /// trim /W to used glyphs, and apply a 6-letter subset tag to the font names.
    /// Idempotent.
    /// </summary>
    private void FinalizeSubset(PdfStream fontFileStream, PdfDictionary fd, PdfDictionary cid,
        PdfDictionary type0, PdfStream toUnicode, PdfStream? cidSet, double toGlyphSpace)
    {
        byte[] subset = _ttf.IsCff
            ? SubsetCffOpenTypeRetainingGlyphIds()
            : TrueTypeSubsetter.Subset(_ttf.Data, _usedGids);
        byte[] comp = Deflate(subset);
        fontFileStream.ReplaceEncoding(comp, subset, "FlateDecode");

        // Only set Length1 for FontFile2 (TrueType); FontFile3 doesn't use it.
        if (!_ttf.IsCff)
            fontFileStream.SetInt("Length1", subset.Length);
        else if (SfntTableReader.ExtractTable(_ttf.Data, "CFF ") != null)
            fontFileStream.SetName("Subtype", "Type1C");

        // ToUnicode for just the used glyphs, FlateDecode-compressed.
        // Encoded for the file, decoded for in-memory readers (extraction, redaction).
        byte[] plain = Encoding.ASCII.GetBytes(BuildToUnicodeCMap());
        toUnicode.ReplaceEncoding(Deflate(plain), plain, "FlateDecode");

        // Subset tag: 6 uppercase letters derived from the used-gid set.
        string tagged = SubsetTag() + "+" + BaseFont;
        fd.SetName("FontName", tagged);
        cid.SetName("BaseFont", tagged);
        type0.SetName("BaseFont", tagged);

        // Trim /W to only used glyphs: [ gid [w] gid2 [w2] … ].
        int Scale(int fu) => (int)Math.Round(fu * toGlyphSpace);
        var w = new PdfArray();
        foreach (int g in _usedGids.Where(g => g > 0).OrderBy(g => g))
        {
            w.Add(g);
            var one = new PdfArray();
            one.Add(Scale(_ttf.AdvanceWidth(g)));
            w.Add((PdfObject)one);
        }
        cid["W"] = w;

        // CIDSet bitmap: bit i (MSB-first) set when CID i is present. We subset
        // "retain-gid" (CIDToGIDMap Identity, numGlyphs unchanged), so every glyph
        // index 0..numGlyphs-1 is still an addressable slot in the embedded
        // program — non-retained ones are valid empty glyphs. PDF/A-2 §6.2.11.4.2
        // requires the CIDSet to list ALL glyphs present in the program, so we set
        // every bit up to numGlyphs (an incomplete CIDSet from just the used set
        // is rejected).
        if (cidSet != null)
        {
            int n = _ttf.GlyphCount;
            var bits = new byte[(n + 7) / 8];
            for (int i = 0; i < n; i++)
                bits[i / 8] |= (byte)(0x80 >> (i % 8));
            byte[] cidSetComp = Deflate(bits);
            cidSet.SetEncodedData(cidSetComp);
            cidSet.SetName("Filter", "FlateDecode");
            cidSet.SetInt("Length", cidSetComp.Length);
        }
    }

    private byte[] SubsetCffOpenTypeRetainingGlyphIds()
    {
        var cff = SfntTableReader.ExtractTable(_ttf.Data, "CFF ");
        return cff == null
            ? _ttf.Data
            : CffSubsetter.SubsetRetainingGlyphIds(cff, _usedGids);
    }

    /// <summary>Deterministic 6-uppercase-letter subset tag from the used glyphs.</summary>
    private string SubsetTag()
    {
        unchecked
        {
            uint h = 2166136261;
            foreach (int g in _usedGids.OrderBy(x => x)) { h = (h ^ (uint)g) * 16777619; }
            var c = new char[6];
            for (int i = 0; i < 6; i++) { c[i] = (char)('A' + (int)(h % 26)); h /= 26; }
            return new string(c);
        }
    }

    /// <summary>Build a ToUnicode CMap mapping each <em>used</em> glyph id to a codepoint.</summary>
    private string BuildToUnicodeCMap()
    {
        // Reverse the cmap (cp -> gid) once, then map only the glyphs we drew.
        var reverse = _toUnicode.GlyphToCodepoint;
        if (reverse == null)
        {
            reverse = new Dictionary<int, int>();
            foreach (var (cp, gid) in _ttf.Cmap)
                if (gid <= 0xFFFF && !reverse.ContainsKey(gid))
                    reverse[gid] = cp;
            _toUnicode.GlyphToCodepoint = reverse;
        }
        var gidToCp = new SortedDictionary<int, int>();
        foreach (int g in _usedGids)
            if (g > 0 && g <= 0xFFFF && reverse.TryGetValue(g, out var cp))
                gidToCp[g] = cp;

        var sb = new StringBuilder();
        sb.Append("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n");
        sb.Append("/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n");
        sb.Append("/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n");
        sb.Append("1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n");

        var entries = gidToCp.ToList();
        for (int i = 0; i < entries.Count; i += 100)
        {
            int n = Math.Min(100, entries.Count - i);
            sb.Append(n).Append(" beginbfchar\n");
            for (int j = i; j < i + n; j++)
            {
                sb.Append('<').Append(entries[j].Key.ToString("X4", CultureInfo.InvariantCulture)).Append("> <")
                  .Append(Utf16BeHex(entries[j].Value)).Append(">\n");
            }
            sb.Append("endbfchar\n");
        }

        sb.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n");
        return sb.ToString();
    }

    private static string Utf16BeHex(int codepoint)
    {
        if (codepoint <= 0xFFFF)
            return codepoint.ToString("X4", CultureInfo.InvariantCulture);
        // Surrogate pair for supplementary planes.
        int v = codepoint - 0x10000;
        int hi = 0xD800 + (v >> 10), lo = 0xDC00 + (v & 0x3FF);
        return hi.ToString("X4", CultureInfo.InvariantCulture) + lo.ToString("X4", CultureInfo.InvariantCulture);
    }

    private static IEnumerable<int> Codepoints(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                yield return char.ConvertToUtf32(text[i], text[i + 1]);
                i++;
            }
            else
            {
                yield return text[i];
            }
        }
    }

    private static byte[] Deflate(byte[] data)
        => BasicStreamFilters.EncodeFlate(data, CompressionLevel.SmallestSize);

    // PDF names can't contain spaces; PostScript names normally don't, but be safe.
    private static string SafeBaseName(string psName) =>
        string.IsNullOrWhiteSpace(psName) ? "EmbeddedFont" : psName.Replace(' ', '-');
}
