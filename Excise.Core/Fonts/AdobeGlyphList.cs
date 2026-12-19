namespace Excise.Core.Fonts;

/// <summary>
/// PostScript glyph name → Unicode lookup, following the Adobe Glyph List (AGL)
/// convention (https://github.com/adobe-type-tools/agl-aglfn — public-domain
/// reference data, not the copyrighted font program). Used to decode a simple
/// font's <c>/Encoding &lt;&lt; /Differences [...] &gt;&gt;</c> array
/// (ISO 32000-2 §9.6.6.2) when there is no <c>/ToUnicode</c> CMap to consult
/// directly — see issue #662.
/// </summary>
/// <remarks>
/// A curated table covers StandardEncoding, WinAnsiEncoding, MacRomanEncoding,
/// and common Symbol-font and ZapfDingbats names; the full AGL
/// (<c>Resources/AGL/glyphlist.txt</c>, BSD-3-Clause) supplies every other
/// name, such as TeX's <c>asteriskmath</c> and math operators, which decoded
/// to nothing before and were dropped from rendering and extraction (#2205).
/// The two agree on every name they share. The renderer
/// resolves glyph names through this table too, so the glyph it draws and the
/// text extraction reads cannot come from different tables (#1831). The full AGL
/// also defines an algorithmic convention for names not in this table
/// (<c>uniXXXX</c> / <c>uXXXX[XX[XX]]</c>), which is handled separately in
/// <see cref="TextExtractor"/> before this table is consulted.
/// </remarks>
internal static class AdobeGlyphList
{
    /// <summary>
    /// Maps a PostScript glyph name to its Unicode string. Returns null if the
    /// name is not recognized (including any suffix after a "." glyph-variant
    /// separator, e.g. "A.sc" → try "A").
    /// </summary>
    public static string? ToUnicode(string glyphName)
    {
        if (string.IsNullOrEmpty(glyphName))
            return null;

        if (NameToUnicode.TryGetValue(glyphName, out var direct))
            return direct;

        // Glyph variant suffix convention, e.g. "A.sc", "one.oldstyle" — look
        // up the base name before the first '.'.
        var dot = glyphName.IndexOf('.');
        var baseName = dot > 0 ? glyphName.Substring(0, dot) : glyphName;
        if (dot > 0 && NameToUnicode.TryGetValue(baseName, out var direct2))
            return direct2;

        // AGL "component-joined" convention: a ligature or diacritic-combination
        // name built by joining component glyph names with '_' (e.g. "f_i" for
        // an fi ligature, "s_s_t" for sst) — look up each component individually
        // and concatenate. Emitting the DECOMPOSED string ("f"+"i" -> "fi")
        // rather than a precomposed ligature codepoint matches how independent
        // extractors (mutool) read the same glyph, which both text-extraction
        // parity and substring-match redaction depend on (#1423). Only when
        // EVERY component maps — a partial match would silently drop a
        // character, which is worse than no match at all.
        if (baseName.IndexOf('_') > 0)
        {
            var parts = baseName.Split('_');
            var sb = new System.Text.StringBuilder();
            foreach (var part in parts)
            {
                if (part.Length == 0 || !NameToUnicode.TryGetValue(part, out var component))
                    return null;
                sb.Append(component);
            }
            return sb.ToString();
        }

        return null;
    }

    /// <summary>
    /// #1148 — the reverse of <see cref="ToUnicode"/>: a Unicode code point → the
    /// PostScript glyph name that produces it, for the CFF width rung which must
    /// turn a decoded code point into a name to look up in the font's
    /// <c>charset</c> (a CFF carries no cmap). Returns null when the code point is
    /// not in the AGL subset; the caller then tries the algorithmic
    /// <c>uniXXXX</c> convention before giving up.
    /// </summary>
    /// <remarks>
    /// The failure direction is safe: a wrong or missing name makes the font's
    /// name→gid lookup miss, which falls through to <c>uniXXXX</c> and then to a
    /// 0 advance (no rung) — never to a confidently-wrong width. The map is built
    /// deterministically (ordinal name order, first name wins per code point) so
    /// a code point that several AGL names share resolves to the same name across
    /// runs; only single-code-point AGL values are inverted.
    /// </remarks>
    public static string? ToGlyphName(int codePoint) =>
        UnicodeToName.TryGetValue(codePoint, out var name) ? name : null;

    private static Dictionary<int, string> BuildReverse()
    {
        // The curated table only: the reverse feeds the CFF width rung, and the
        // full AGL (#2205) is for decoding names, so widths stay as they were.
        var map = new Dictionary<int, string>();
        foreach (var kv in Curated.OrderBy(kv => kv.Key, System.StringComparer.Ordinal))
        {
            var s = kv.Value;
            if (string.IsNullOrEmpty(s))
                continue;
            // Only invert values that are a single Unicode code point — a
            // surrogate pair (length 2 with a high surrogate lead) is still one.
            var single = char.IsHighSurrogate(s[0]) ? s.Length == 2 : s.Length == 1;
            if (!single)
                continue;
            var cp = char.ConvertToUtf32(s, 0);
            if (!map.ContainsKey(cp))
                map[cp] = kv.Key;
        }
        return map;
    }

    private static readonly Dictionary<string, string> Curated = new()
    {
        // ASCII punctuation / digits / letters (StandardEncoding & WinAnsiEncoding agree here)
        ["space"] = " ",
        ["exclam"] = "!",
        ["quotedbl"] = "\"",
        ["numbersign"] = "#",
        ["dollar"] = "$",
        ["percent"] = "%",
        ["ampersand"] = "&",
        ["quotesingle"] = "'",
        ["quoteright"] = "’",
        ["parenleft"] = "(",
        ["parenright"] = ")",
        ["asterisk"] = "*",
        ["plus"] = "+",
        ["comma"] = ",",
        ["hyphen"] = "-",
        ["minus"] = "−",
        ["period"] = ".",
        ["slash"] = "/",
        ["zero"] = "0",
        ["one"] = "1",
        ["two"] = "2",
        ["three"] = "3",
        ["four"] = "4",
        ["five"] = "5",
        ["six"] = "6",
        ["seven"] = "7",
        ["eight"] = "8",
        ["nine"] = "9",
        ["colon"] = ":",
        ["semicolon"] = ";",
        ["less"] = "<",
        ["equal"] = "=",
        ["greater"] = ">",
        ["question"] = "?",
        ["at"] = "@",
        ["A"] = "A",
        ["B"] = "B",
        ["C"] = "C",
        ["D"] = "D",
        ["E"] = "E",
        ["F"] = "F",
        ["G"] = "G",
        ["H"] = "H",
        ["I"] = "I",
        ["J"] = "J",
        ["K"] = "K",
        ["L"] = "L",
        ["M"] = "M",
        ["N"] = "N",
        ["O"] = "O",
        ["P"] = "P",
        ["Q"] = "Q",
        ["R"] = "R",
        ["S"] = "S",
        ["T"] = "T",
        ["U"] = "U",
        ["V"] = "V",
        ["W"] = "W",
        ["X"] = "X",
        ["Y"] = "Y",
        ["Z"] = "Z",
        ["bracketleft"] = "[",
        ["backslash"] = "\\",
        ["bracketright"] = "]",
        ["asciicircum"] = "^",
        ["underscore"] = "_",
        ["grave"] = "`",
        ["quoteleft"] = "‘",
        ["a"] = "a",
        ["b"] = "b",
        ["c"] = "c",
        ["d"] = "d",
        ["e"] = "e",
        ["f"] = "f",
        ["g"] = "g",
        ["h"] = "h",
        ["i"] = "i",
        ["j"] = "j",
        ["k"] = "k",
        ["l"] = "l",
        ["m"] = "m",
        ["n"] = "n",
        ["o"] = "o",
        ["p"] = "p",
        ["q"] = "q",
        ["r"] = "r",
        ["s"] = "s",
        ["t"] = "t",
        ["u"] = "u",
        ["v"] = "v",
        ["w"] = "w",
        ["x"] = "x",
        ["y"] = "y",
        ["z"] = "z",
        ["braceleft"] = "{",
        ["bar"] = "|",
        ["braceright"] = "}",
        ["asciitilde"] = "~",

        // Latin-1 punctuation / letters (WinAnsiEncoding / MacRomanEncoding high range)
        ["nbspace"] = " ",
        ["exclamdown"] = "¡",
        ["cent"] = "¢",
        ["sterling"] = "£",
        ["currency"] = "¤",
        ["yen"] = "¥",
        ["brokenbar"] = "¦",
        ["section"] = "§",
        ["dieresis"] = "¨",
        ["copyright"] = "©",
        ["ordfeminine"] = "ª",
        ["guillemotleft"] = "«",
        ["logicalnot"] = "¬",
        ["registered"] = "®",
        ["macron"] = "¯",
        ["degree"] = "°",
        ["plusminus"] = "±",
        ["twosuperior"] = "²",
        ["threesuperior"] = "³",
        ["acute"] = "´",
        ["mu"] = "µ",
        ["paragraph"] = "¶",
        ["periodcentered"] = "·",
        ["cedilla"] = "¸",
        ["onesuperior"] = "¹",
        ["ordmasculine"] = "º",
        ["guillemotright"] = "»",
        ["onequarter"] = "¼",
        ["onehalf"] = "½",
        ["threequarters"] = "¾",
        ["questiondown"] = "¿",
        ["Agrave"] = "À",
        ["Aacute"] = "Á",
        ["Acircumflex"] = "Â",
        ["Atilde"] = "Ã",
        ["Adieresis"] = "Ä",
        ["Aring"] = "Å",
        ["AE"] = "Æ",
        ["Ccedilla"] = "Ç",
        ["Egrave"] = "È",
        ["Eacute"] = "É",
        ["Ecircumflex"] = "Ê",
        ["Edieresis"] = "Ë",
        ["Igrave"] = "Ì",
        ["Iacute"] = "Í",
        ["Icircumflex"] = "Î",
        ["Idieresis"] = "Ï",
        ["Eth"] = "Ð",
        ["Ntilde"] = "Ñ",
        ["Ograve"] = "Ò",
        ["Oacute"] = "Ó",
        ["Ocircumflex"] = "Ô",
        ["Otilde"] = "Õ",
        ["Odieresis"] = "Ö",
        ["multiply"] = "×",
        ["Oslash"] = "Ø",
        ["Ugrave"] = "Ù",
        ["Uacute"] = "Ú",
        ["Ucircumflex"] = "Û",
        ["Udieresis"] = "Ü",
        ["Yacute"] = "Ý",
        ["Thorn"] = "Þ",
        ["germandbls"] = "ß",
        ["agrave"] = "à",
        ["aacute"] = "á",
        ["acircumflex"] = "â",
        ["atilde"] = "ã",
        ["adieresis"] = "ä",
        ["aring"] = "å",
        ["ae"] = "æ",
        ["ccedilla"] = "ç",
        ["egrave"] = "è",
        ["eacute"] = "é",
        ["ecircumflex"] = "ê",
        ["edieresis"] = "ë",
        ["igrave"] = "ì",
        ["iacute"] = "í",
        ["icircumflex"] = "î",
        ["idieresis"] = "ï",
        ["eth"] = "ð",
        ["ntilde"] = "ñ",
        ["ograve"] = "ò",
        ["oacute"] = "ó",
        ["ocircumflex"] = "ô",
        ["otilde"] = "õ",
        ["odieresis"] = "ö",
        ["divide"] = "÷",
        ["oslash"] = "ø",
        ["ugrave"] = "ù",
        ["uacute"] = "ú",
        ["ucircumflex"] = "û",
        ["udieresis"] = "ü",
        ["yacute"] = "ý",
        ["thorn"] = "þ",
        ["ydieresis"] = "ÿ",

        // Typographic symbols (WinAnsiEncoding 128-159 range names)
        ["Euro"] = "€",
        ["quotesinglbase"] = "‚",
        ["florin"] = "ƒ",
        ["quotedblbase"] = "„",
        ["ellipsis"] = "…",
        ["dagger"] = "†",
        ["daggerdbl"] = "‡",
        ["circumflex"] = "ˆ",
        ["perthousand"] = "‰",
        ["Scaron"] = "Š",
        ["guilsinglleft"] = "‹",
        ["OE"] = "Œ",
        ["Zcaron"] = "Ž",
        ["quotedblleft"] = "“",
        ["quotedblright"] = "”",
        ["bullet"] = "•",
        ["endash"] = "–",
        ["emdash"] = "—",
        ["tilde"] = "˜",
        ["trademark"] = "™",
        ["scaron"] = "š",
        ["guilsinglright"] = "›",
        ["oe"] = "œ",
        ["zcaron"] = "ž",
        ["Ydieresis"] = "Ÿ",

        // Common ligatures
        ["fi"] = "ﬁ",
        ["fl"] = "ﬂ",
        ["ff"] = "ﬀ",
        ["ffi"] = "ﬃ",
        ["ffl"] = "ﬄ",

        // Symbol-font Greek letters (common in math/technical /Differences arrays)
        ["Alpha"] = "Α",
        ["Beta"] = "Β",
        ["Gamma"] = "Γ",
        ["Epsilon"] = "Ε",
        ["Zeta"] = "Ζ",
        ["Eta"] = "Η",
        ["Theta"] = "Θ",
        ["Iota"] = "Ι",
        ["Kappa"] = "Κ",
        ["Lambda"] = "Λ",
        ["Mu"] = "Μ",
        ["Nu"] = "Ν",
        ["Xi"] = "Ξ",
        ["Omicron"] = "Ο",
        ["Pi"] = "Π",
        ["Rho"] = "Ρ",
        ["Sigma"] = "Σ",
        ["Tau"] = "Τ",
        ["Upsilon"] = "Υ",
        ["Phi"] = "Φ",
        ["Chi"] = "Χ",
        ["Psi"] = "Ψ",
        ["Omega"] = "\u2126", // AGL Omega;2126 (ohm). U+03A9 is Omegagreek.
        ["alpha"] = "α",
        ["beta"] = "β",
        ["gamma"] = "γ",
        ["delta"] = "δ",
        ["epsilon"] = "ε",
        ["zeta"] = "ζ",
        ["eta"] = "η",
        ["theta"] = "θ",
        ["iota"] = "ι",
        ["kappa"] = "κ",
        ["lambda"] = "λ",
        ["nu"] = "ν",
        ["xi"] = "ξ",
        ["omicron"] = "ο",
        ["pi"] = "π",
        ["rho"] = "ρ",
        ["sigma"] = "σ",
        ["tau"] = "τ",
        ["upsilon"] = "υ",
        ["phi"] = "φ",
        ["chi"] = "χ",
        ["psi"] = "ψ",
        ["omega"] = "ω",

        // Common math symbols (Symbol-font /Differences arrays)
        ["infinity"] = "∞",
        ["summation"] = "∑",
        ["product"] = "∏",
        ["radical"] = "√",
        ["partialdiff"] = "∂",
        ["nabla"] = "∇",
        ["element"] = "∈",
        ["notelement"] = "∉",
        ["universal"] = "∀",
        ["existential"] = "∃",
        ["emptyset"] = "∅",
        ["notequal"] = "≠",
        ["lessequal"] = "≤",
        ["greaterequal"] = "≥",
        ["approxequal"] = "≈",
        ["congruent"] = "≅",
        ["arrowright"] = "→",
        ["arrowleft"] = "←",
        ["arrowup"] = "↑",
        ["arrowdown"] = "↓",
        ["arrowboth"] = "↔",
        ["Delta"] = "\u2206", // AGL Delta;2206 (increment). U+0394 is Deltagreek.
        ["integral"] = "∫",
        ["lozenge"] = "◊",
        ["fraction"] = "⁄",

        // Spacing accents and Latin Extended-A (StandardEncoding / MacRomanEncoding names)
        ["breve"] = "˘",
        ["caron"] = "ˇ",
        ["dotaccent"] = "˙",
        ["hungarumlaut"] = "˝",
        ["ogonek"] = "˛",
        ["ring"] = "˚",
        ["Lslash"] = "Ł",
        ["lslash"] = "ł",
        ["Lcaron"] = "Ľ",
        ["lcaron"] = "ľ",
        ["dotlessi"] = "ı",

        // ZapfDingbats names (Annex D.6), which PDFs use in /Differences
        ["a109"] = "♠",
        ["a110"] = "♥",
        ["a111"] = "♦",
        ["a112"] = "♣",
    };

    // Curated names first, then every AGL name the curated table lacks. Declared
    // AFTER Curated, and UnicodeToName after this, because static initializers
    // run in textual order.
    private static readonly Dictionary<string, string> NameToUnicode = WithFullAgl(Curated);

    private static readonly Dictionary<int, string> UnicodeToName = BuildReverse();

    private static Dictionary<string, string> WithFullAgl(Dictionary<string, string> curated)
    {
        var map = new Dictionary<string, string>(curated, System.StringComparer.Ordinal);
        using var stream = typeof(AdobeGlyphList).Assembly.GetManifestResourceStream("AGL/glyphlist.txt")
            ?? throw new System.InvalidOperationException("Embedded resource AGL/glyphlist.txt is missing.");
        using var reader = new System.IO.StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            // "name;XXXX" or "name;XXXX YYYY" (a sequence of code points).
            if (line.Length == 0 || line[0] == '#')
                continue;
            var semi = line.IndexOf(';');
            if (semi <= 0)
                continue;
            var name = line[..semi];
            if (map.ContainsKey(name))
                continue;
            var sb = new System.Text.StringBuilder();
            foreach (var hex in line[(semi + 1)..].Split(' ', System.StringSplitOptions.RemoveEmptyEntries))
                sb.Append(char.ConvertFromUtf32(int.Parse(hex, System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture)));
            map[name] = sb.ToString();
        }
        return map;
    }
}
