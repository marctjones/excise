using System.Collections.Generic;

namespace Excise.Core.Fonts;

/// <summary>
/// WinAnsi (CP1252) — the encoding a simple PDF font almost always uses, and
/// the one a string drawn with such a font must be written in.
///
/// <para><b>Why this is its own type (#1644).</b> The mapping existed, privately,
/// inside <c>PdfFont</c>'s string escaper, where #426 put it after decimal
/// escapes rendered "é", "—" and "·" as garbage. Nothing else could reach it,
/// so <c>RestoredCopyBuilder</c> grew a cruder rule —
/// <c>c is >= ' ' and &lt;= '~' ? c : '?'</c> — and a reconstruction of a
/// redaction leak printed <c>?conceded?</c> where the recovered text was
/// <c>"conceded"</c>. The JSON was right and the PDF was wrong, in an artifact
/// whose stated purpose is what a reviewer hands a court.</para>
///
/// <para><b>What it can and cannot represent.</b> ASCII and Latin-1 high map to
/// their own byte; CP1252's 0x80–0x9F block holds the curly quotes, the dashes
/// and the ellipsis that Word and InDesign emit constantly. Nothing else fits —
/// CJK, Cyrillic, Greek, Hebrew and U+0100+ Latin have no WinAnsi byte at all,
/// and no amount of mapping invents one. Those need an embedded font, which is
/// the half of #1644 that stays open.</para>
///
/// <para>⚠️ So a caller must handle <see cref="TryMap"/> returning false as
/// DATA LOSS and say so, rather than substituting a character and moving on.
/// Silently printing '?' is what made the reconstruction misstate its own
/// findings.</para>
/// </summary>
internal static class WinAnsiEncoding
{
    /// <summary>
    /// The CP1252 0x80–0x9F block, which is where WinAnsi and Latin-1 differ.
    /// Outside it, ASCII (0x20–0x7E) and Latin-1 (0xA0–0xFF) are their own byte.
    /// </summary>
    private static readonly Dictionary<char, byte> HighMap = new()
    {
        ['€'] = 0x80,
        ['‚'] = 0x82,
        ['ƒ'] = 0x83,
        ['„'] = 0x84,
        ['…'] = 0x85,
        ['†'] = 0x86,
        ['‡'] = 0x87,
        ['ˆ'] = 0x88,
        ['‰'] = 0x89,
        ['Š'] = 0x8A,
        ['‹'] = 0x8B,
        ['Œ'] = 0x8C,
        ['Ž'] = 0x8E,
        ['‘'] = 0x91,
        ['’'] = 0x92,
        ['“'] = 0x93,
        ['”'] = 0x94,
        ['•'] = 0x95,
        ['–'] = 0x96,
        ['—'] = 0x97,
        ['˜'] = 0x98,
        ['™'] = 0x99,
        ['š'] = 0x9A,
        ['›'] = 0x9B,
        ['œ'] = 0x9C,
        ['ž'] = 0x9E,
        ['Ÿ'] = 0x9F,
    };

    // HighMap inverted. ISO 32000-2 Annex D, Table D.2 note 3: "In
    // WinAnsiEncoding, all unused codes greater than 40 [octal] map to the
    // bullet character", so the five codes CP1252 leaves undefined here (and
    // 0x7F) are bullets, as mutool, Ghostscript and pdftotext read them (#2215).
    // Encoding is unaffected: TryMap still writes a bullet as 0x95, its one
    // assigned code.
    private static readonly char[] HighDecode = BuildHighDecode();

    private static char[] BuildHighDecode()
    {
        var table = new char[0x20];
        for (var i = 0; i < table.Length; i++) table[i] = Bullet;
        foreach (var (c, b) in HighMap) table[b - 0x80] = c;
        return table;
    }

    private const char Bullet = '\u2022';

    /// <summary>
    /// The character for <paramref name="code"/>. 0x7F and the unused codes of
    /// 0x80–0x9F are bullets (Table D.2 note 3); any other code outside
    /// 0x80–0x9F decodes as itself.
    /// </summary>
    public static char Decode(int code) => code switch
    {
        >= 0x80 and <= 0x9F => HighDecode[code - 0x80],
        0x7F => Bullet,
        _ => (char)code,
    };

    /// <summary>
    /// WinAnsiEncoding as glyph names (Annex D, Table D.2 and its notes 3, 5
    /// and 6): ASCII by its standard names but quotesingle (39) and grave
    /// (96), 0xA0 space, 0xAD hyphen, every unused code above 040 octal
    /// bullet. Codes 0–31 name no glyph (.notdef).
    /// </summary>
    public static readonly IReadOnlyList<string?> Names = BuildNames();

    private static string?[] BuildNames()
    {
        var n = new string?[256];
        for (var code = 32; code < 127; code++)
            n[code] = StandardEncoding.Names[code];
        n[39] = "quotesingle";
        n[96] = "grave";
        for (var code = 127; code < 256; code++)
            n[code] = "bullet"; // note 3; the assigned codes below overwrite it
        n[128] = "Euro"; n[130] = "quotesinglbase"; n[131] = "florin"; n[132] = "quotedblbase";
        n[133] = "ellipsis"; n[134] = "dagger"; n[135] = "daggerdbl"; n[136] = "circumflex";
        n[137] = "perthousand"; n[138] = "Scaron"; n[139] = "guilsinglleft"; n[140] = "OE";
        n[142] = "Zcaron"; n[145] = "quoteleft"; n[146] = "quoteright"; n[147] = "quotedblleft";
        n[148] = "quotedblright"; n[149] = "bullet"; n[150] = "endash"; n[151] = "emdash";
        n[152] = "tilde"; n[153] = "trademark"; n[154] = "scaron"; n[155] = "guilsinglright";
        n[156] = "oe"; n[158] = "zcaron"; n[159] = "Ydieresis"; n[160] = "space";
        n[161] = "exclamdown"; n[162] = "cent"; n[163] = "sterling"; n[164] = "currency";
        n[165] = "yen"; n[166] = "brokenbar"; n[167] = "section"; n[168] = "dieresis";
        n[169] = "copyright"; n[170] = "ordfeminine"; n[171] = "guillemotleft"; n[172] = "logicalnot";
        n[173] = "hyphen"; n[174] = "registered"; n[175] = "macron"; n[176] = "degree";
        n[177] = "plusminus"; n[178] = "twosuperior"; n[179] = "threesuperior"; n[180] = "acute";
        n[181] = "mu"; n[182] = "paragraph"; n[183] = "periodcentered"; n[184] = "cedilla";
        n[185] = "onesuperior"; n[186] = "ordmasculine"; n[187] = "guillemotright"; n[188] = "onequarter";
        n[189] = "onehalf"; n[190] = "threequarters"; n[191] = "questiondown"; n[192] = "Agrave";
        n[193] = "Aacute"; n[194] = "Acircumflex"; n[195] = "Atilde"; n[196] = "Adieresis";
        n[197] = "Aring"; n[198] = "AE"; n[199] = "Ccedilla"; n[200] = "Egrave";
        n[201] = "Eacute"; n[202] = "Ecircumflex"; n[203] = "Edieresis"; n[204] = "Igrave";
        n[205] = "Iacute"; n[206] = "Icircumflex"; n[207] = "Idieresis"; n[208] = "Eth";
        n[209] = "Ntilde"; n[210] = "Ograve"; n[211] = "Oacute"; n[212] = "Ocircumflex";
        n[213] = "Otilde"; n[214] = "Odieresis"; n[215] = "multiply"; n[216] = "Oslash";
        n[217] = "Ugrave"; n[218] = "Uacute"; n[219] = "Ucircumflex"; n[220] = "Udieresis";
        n[221] = "Yacute"; n[222] = "Thorn"; n[223] = "germandbls"; n[224] = "agrave";
        n[225] = "aacute"; n[226] = "acircumflex"; n[227] = "atilde"; n[228] = "adieresis";
        n[229] = "aring"; n[230] = "ae"; n[231] = "ccedilla"; n[232] = "egrave";
        n[233] = "eacute"; n[234] = "ecircumflex"; n[235] = "edieresis"; n[236] = "igrave";
        n[237] = "iacute"; n[238] = "icircumflex"; n[239] = "idieresis"; n[240] = "eth";
        n[241] = "ntilde"; n[242] = "ograve"; n[243] = "oacute"; n[244] = "ocircumflex";
        n[245] = "otilde"; n[246] = "odieresis"; n[247] = "divide"; n[248] = "oslash";
        n[249] = "ugrave"; n[250] = "uacute"; n[251] = "ucircumflex"; n[252] = "udieresis";
        n[253] = "yacute"; n[254] = "thorn"; n[255] = "ydieresis";
        return n;
    }

    /// <summary>The WinAnsi byte for <paramref name="c"/>, if it has one.</summary>
    public static bool TryMap(char c, out byte b)
    {
        if (c >= 0x20 && c <= 0x7E) { b = (byte)c; return true; }   // ASCII
        if (c >= 0xA0 && c <= 0xFF) { b = (byte)c; return true; }   // Latin-1 high == WinAnsi
        return HighMap.TryGetValue(c, out b);                       // CP1252 specials
    }

    /// <summary>
    /// Encode <paramref name="text"/> for drawing with a WinAnsi simple font.
    /// </summary>
    /// <param name="substitute">The byte written for a character with no WinAnsi form.</param>
    /// <param name="lost">
    /// How many characters had no WinAnsi form. ⚠️ A caller that ignores this is
    /// printing a string it knows to be wrong — see the type summary.
    /// </param>
    public static byte[] Encode(string text, out int lost, byte substitute = (byte)'?')
    {
        lost = 0;
        var bytes = new byte[text.Length];
        for (var i = 0; i < text.Length; i++)
        {
            if (TryMap(text[i], out var b)) bytes[i] = b;
            else { bytes[i] = substitute; lost++; }
        }
        return bytes;
    }
}
