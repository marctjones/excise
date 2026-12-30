namespace Excise.Core.Fonts;

/// <summary>
/// MacRomanEncoding, ISO 32000-2 Annex D, Table D.2: the one table the text
/// extractor and the renderer both decode it through (#1831).
/// </summary>
/// <remarks>
/// Codes below 0x80 are ASCII. Code 0xDB is <c>currency</c> (U+00A4): Apple
/// moved it to the euro, and Annex D note 1 says MacRomanEncoding did not. The
/// fifteen high codes Table D.2 leaves unassigned keep their Mac OS Roman
/// characters (≠ ∞ ≤ ≥ ∂ ∑ ∏ π ∫ Ω √ ≈ ∆ ◊ and the Apple logo, U+F8FF), which is
/// how poppler decodes them.
/// </remarks>
internal static class MacRomanEncoding
{
    private const string High =
        "ÄÅÇÉÑÖÜáàâäãåçéè" + // 0x80
        "êëíìîïñóòôöõúùûü" + // 0x90
        "†°¢£§•¶ß®©™´¨≠ÆØ" + // 0xA0
        "∞±≤≥¥µ∂∑∏π∫ªºΩæø" + // 0xB0
        "¿¡¬√ƒ≈∆«»… ÀÃÕŒœ" + // 0xC0
        "–—“”‘’÷◊ÿŸ⁄¤‹›ﬁﬂ" + // 0xD0
        "‡·‚„‰ÂÊÁËÈÍÎÏÌÓÔ" + // 0xE0
        "ÒÚÛÙıˆ˜¯˘˙˚¸˝˛ˇ"; // 0xF0

    /// <summary>The character for <paramref name="code"/>; a code outside 0x80–0xFF decodes as itself.</summary>
    public static char Decode(int code) => code is >= 0x80 and <= 0xFF ? High[code - 0x80] : (char)code;

    /// <summary>
    /// MacRomanEncoding as glyph names, Annex D Table D.2 (and note 6: 0xCA is
    /// space). ASCII by its standard names but quotesingle (39) and grave (96).
    /// The fifteen high codes Table D.2 leaves unassigned name no glyph.
    /// </summary>
    public static readonly IReadOnlyList<string?> Names = BuildNames();

    private static string?[] BuildNames()
    {
        var n = new string?[256];
        for (var code = 32; code < 127; code++)
            n[code] = StandardEncoding.Names[code];
        n[39] = "quotesingle";
        n[96] = "grave";
        // Codes as Annex D prints them, in octal.
        void Set(int octal, string name) => n[(octal / 100 * 64) + (octal / 10 % 10 * 8) + (octal % 10)] = name;

        Set(200, "Adieresis"); Set(201, "Aring"); Set(202, "Ccedilla"); Set(203, "Eacute");
        Set(204, "Ntilde"); Set(205, "Odieresis"); Set(206, "Udieresis"); Set(207, "aacute");
        Set(210, "agrave"); Set(211, "acircumflex"); Set(212, "adieresis"); Set(213, "atilde");
        Set(214, "aring"); Set(215, "ccedilla"); Set(216, "eacute"); Set(217, "egrave");
        Set(220, "ecircumflex"); Set(221, "edieresis"); Set(222, "iacute"); Set(223, "igrave");
        Set(224, "icircumflex"); Set(225, "idieresis"); Set(226, "ntilde"); Set(227, "oacute");
        Set(230, "ograve"); Set(231, "ocircumflex"); Set(232, "odieresis"); Set(233, "otilde");
        Set(234, "uacute"); Set(235, "ugrave"); Set(236, "ucircumflex"); Set(237, "udieresis");
        Set(240, "dagger"); Set(241, "degree"); Set(242, "cent"); Set(243, "sterling");
        Set(244, "section"); Set(245, "bullet"); Set(246, "paragraph"); Set(247, "germandbls");
        Set(250, "registered"); Set(251, "copyright"); Set(252, "trademark"); Set(253, "acute");
        Set(254, "dieresis"); Set(256, "AE"); Set(257, "Oslash"); Set(261, "plusminus");
        Set(264, "yen"); Set(265, "mu"); Set(273, "ordfeminine"); Set(274, "ordmasculine");
        Set(276, "ae"); Set(277, "oslash"); Set(300, "questiondown"); Set(301, "exclamdown");
        Set(302, "logicalnot"); Set(304, "florin"); Set(307, "guillemotleft"); Set(310, "guillemotright");
        Set(311, "ellipsis"); Set(312, "space"); Set(313, "Agrave"); Set(314, "Atilde");
        Set(315, "Otilde"); Set(316, "OE"); Set(317, "oe"); Set(320, "endash");
        Set(321, "emdash"); Set(322, "quotedblleft"); Set(323, "quotedblright"); Set(324, "quoteleft");
        Set(325, "quoteright"); Set(326, "divide"); Set(330, "ydieresis"); Set(331, "Ydieresis");
        Set(332, "fraction"); Set(333, "currency"); Set(334, "guilsinglleft"); Set(335, "guilsinglright");
        Set(336, "fi"); Set(337, "fl"); Set(340, "daggerdbl"); Set(341, "periodcentered");
        Set(342, "quotesinglbase"); Set(343, "quotedblbase"); Set(344, "perthousand"); Set(345, "Acircumflex");
        Set(346, "Ecircumflex"); Set(347, "Aacute"); Set(350, "Edieresis"); Set(351, "Egrave");
        Set(352, "Iacute"); Set(353, "Icircumflex"); Set(354, "Idieresis"); Set(355, "Igrave");
        Set(356, "Oacute"); Set(357, "Ocircumflex"); Set(361, "Ograve"); Set(362, "Uacute");
        Set(363, "Ucircumflex"); Set(364, "Ugrave"); Set(365, "dotlessi"); Set(366, "circumflex");
        Set(367, "tilde"); Set(370, "macron"); Set(371, "breve"); Set(372, "dotaccent");
        Set(373, "ring"); Set(374, "cedilla"); Set(375, "hungarumlaut"); Set(376, "ogonek");
        Set(377, "caron");
        return n;
    }
}
