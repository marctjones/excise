namespace Excise.Core.Fonts;

/// <summary>
/// Adobe StandardEncoding (ISO 32000-2 Annex D.2), code to glyph name. It is
/// the built-in encoding of a Type 1 program that says
/// <c>/Encoding StandardEncoding def</c> and of a CFF font whose Top DICT
/// encoding is 0 (the predefined Standard encoding, CFF spec Appendix B,
/// which is the same table). #2200.
/// </summary>
internal static class StandardEncoding
{
    public static readonly IReadOnlyList<string?> Names = Build();

    private static string?[] Build()
    {
        var n = new string?[256];
        // Codes as Annex D prints them, in octal.
        void Set(int octal, string name) => n[(octal / 100 * 64) + (octal / 10 % 10 * 8) + (octal % 10)] = name;

        string[] ascii =
        [
            "space", "exclam", "quotedbl", "numbersign", "dollar", "percent", "ampersand", "quoteright",
            "parenleft", "parenright", "asterisk", "plus", "comma", "hyphen", "period", "slash",
            "zero", "one", "two", "three", "four", "five", "six", "seven",
            "eight", "nine", "colon", "semicolon", "less", "equal", "greater", "question",
            "at", "A", "B", "C", "D", "E", "F", "G", "H", "I", "J", "K", "L", "M", "N", "O",
            "P", "Q", "R", "S", "T", "U", "V", "W", "X", "Y", "Z",
            "bracketleft", "backslash", "bracketright", "asciicircum", "underscore",
            "quoteleft", "a", "b", "c", "d", "e", "f", "g", "h", "i", "j", "k", "l", "m", "n", "o",
            "p", "q", "r", "s", "t", "u", "v", "w", "x", "y", "z",
            "braceleft", "bar", "braceright", "asciitilde",
        ];
        for (var i = 0; i < ascii.Length; i++)
            n[32 + i] = ascii[i];

        Set(241, "exclamdown"); Set(242, "cent"); Set(243, "sterling"); Set(244, "fraction");
        Set(245, "yen"); Set(246, "florin"); Set(247, "section"); Set(250, "currency");
        Set(251, "quotesingle"); Set(252, "quotedblleft"); Set(253, "guillemotleft");
        Set(254, "guilsinglleft"); Set(255, "guilsinglright"); Set(256, "fi"); Set(257, "fl");
        Set(261, "endash"); Set(262, "dagger"); Set(263, "daggerdbl"); Set(264, "periodcentered");
        Set(266, "paragraph"); Set(267, "bullet"); Set(270, "quotesinglbase");
        Set(271, "quotedblbase"); Set(272, "quotedblright"); Set(273, "guillemotright");
        Set(274, "ellipsis"); Set(275, "perthousand"); Set(277, "questiondown");
        Set(301, "grave"); Set(302, "acute"); Set(303, "circumflex"); Set(304, "tilde");
        Set(305, "macron"); Set(306, "breve"); Set(307, "dotaccent"); Set(310, "dieresis");
        Set(312, "ring"); Set(313, "cedilla"); Set(315, "hungarumlaut"); Set(316, "ogonek");
        Set(317, "caron"); Set(320, "emdash"); Set(341, "AE"); Set(343, "ordfeminine");
        Set(350, "Lslash"); Set(351, "Oslash"); Set(352, "OE"); Set(353, "ordmasculine");
        Set(361, "ae"); Set(365, "dotlessi"); Set(370, "lslash"); Set(371, "oslash");
        Set(372, "oe"); Set(373, "germandbls");
        return n;
    }

    public static string?[] Copy() => [.. Names];
}
