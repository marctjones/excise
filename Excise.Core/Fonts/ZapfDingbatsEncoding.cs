namespace Excise.Core.Fonts;

/// <summary>
/// The built-in encoding of the standard ZapfDingbats font: code to glyph name
/// and character, from ISO 32000-2 Annex D.6, Table D.6 (its CHAR, NAME and
/// CODE columns). The names (a1, a2, ...) are not in the Adobe Glyph List, so
/// the character comes from this table. One table for extraction and drawing
/// (#2214); the renderer's private copy it replaces put codes 0x48-0x7E one
/// dingbat to the right of the spec's. Codes 0x80-0x8D, which the Adobe AFM
/// encodes and Table D.6 does not, are left unencoded, as in the spec.
/// </summary>
internal static class ZapfDingbatsEncoding
{
    public static readonly IReadOnlyList<string?> Names;
    private static readonly char[] Chars = new char[256];
    private static readonly Dictionary<string, char> NameToChar = new(StringComparer.Ordinal);

    static ZapfDingbatsEncoding()
    {
        var n = new string?[256];
        // Codes as Annex D prints them, in octal.
        void Set(int octal, string name, int unicode)
        {
            var code = (octal / 100 * 64) + (octal / 10 % 10 * 8) + (octal % 10);
            n[code] = name;
            Chars[code] = (char)unicode;
            NameToChar[name] = (char)unicode;
        }

        Set(40, "space", 0x0020); Set(41, "a1", 0x2701); Set(42, "a2", 0x2702);
        Set(43, "a202", 0x2703); Set(44, "a3", 0x2704); Set(45, "a4", 0x260E);
        Set(46, "a5", 0x2706); Set(47, "a119", 0x2707); Set(50, "a118", 0x2708);
        Set(51, "a117", 0x2709); Set(52, "a11", 0x261B); Set(53, "a12", 0x261E);
        Set(54, "a13", 0x270C); Set(55, "a14", 0x270D); Set(56, "a15", 0x270E);
        Set(57, "a16", 0x270F); Set(60, "a105", 0x2710); Set(61, "a17", 0x2711);
        Set(62, "a18", 0x2712); Set(63, "a19", 0x2713); Set(64, "a20", 0x2714);
        Set(65, "a21", 0x2715); Set(66, "a22", 0x2716); Set(67, "a23", 0x2717);
        Set(70, "a24", 0x2718); Set(71, "a25", 0x2719); Set(72, "a26", 0x271A);
        Set(73, "a27", 0x271B); Set(74, "a28", 0x271C); Set(75, "a6", 0x271D);
        Set(76, "a7", 0x271E); Set(77, "a8", 0x271F); Set(100, "a9", 0x2720);
        Set(101, "a10", 0x2721); Set(102, "a29", 0x2722); Set(103, "a30", 0x2723);
        Set(104, "a31", 0x2724); Set(105, "a32", 0x2725); Set(106, "a33", 0x2726);
        Set(107, "a34", 0x2727); Set(110, "a35", 0x2605); Set(111, "a36", 0x2729);
        Set(112, "a37", 0x272A); Set(113, "a38", 0x272B); Set(114, "a39", 0x272C);
        Set(115, "a40", 0x272D); Set(116, "a41", 0x272E); Set(117, "a42", 0x272F);
        Set(120, "a43", 0x2730); Set(121, "a44", 0x2731); Set(122, "a45", 0x2732);
        Set(123, "a46", 0x2733); Set(124, "a47", 0x2734); Set(125, "a48", 0x2735);
        Set(126, "a49", 0x2736); Set(127, "a50", 0x2737); Set(130, "a51", 0x2738);
        Set(131, "a52", 0x2739); Set(132, "a53", 0x273A); Set(133, "a54", 0x273B);
        Set(134, "a55", 0x273C); Set(135, "a56", 0x273D); Set(136, "a57", 0x273E);
        Set(137, "a58", 0x273F); Set(140, "a59", 0x2740); Set(141, "a60", 0x2741);
        Set(142, "a61", 0x2742); Set(143, "a62", 0x2743); Set(144, "a63", 0x2744);
        Set(145, "a64", 0x2745); Set(146, "a65", 0x2746); Set(147, "a66", 0x2747);
        Set(150, "a67", 0x2748); Set(151, "a68", 0x2749); Set(152, "a69", 0x274A);
        Set(153, "a70", 0x274B); Set(154, "a71", 0x25CF); Set(155, "a72", 0x274D);
        Set(156, "a73", 0x25A0); Set(157, "a74", 0x274F); Set(160, "a203", 0x2750);
        Set(161, "a75", 0x2751); Set(162, "a204", 0x2752); Set(163, "a76", 0x25B2);
        Set(164, "a77", 0x25BC); Set(165, "a78", 0x25C6); Set(166, "a79", 0x2756);
        Set(167, "a81", 0x25D7); Set(170, "a82", 0x2758); Set(171, "a83", 0x2759);
        Set(172, "a84", 0x275A); Set(173, "a97", 0x275B); Set(174, "a98", 0x275C);
        Set(175, "a99", 0x275D); Set(176, "a100", 0x275E); Set(241, "a101", 0x2761);
        Set(242, "a102", 0x2762); Set(243, "a103", 0x2763); Set(244, "a104", 0x2764);
        Set(245, "a106", 0x2765); Set(246, "a107", 0x2766); Set(247, "a108", 0x2767);
        Set(250, "a112", 0x2663); Set(251, "a111", 0x2666); Set(252, "a110", 0x2665);
        Set(253, "a109", 0x2660); Set(254, "a120", 0x2460); Set(255, "a121", 0x2461);
        Set(256, "a122", 0x2462); Set(257, "a123", 0x2463); Set(260, "a124", 0x2464);
        Set(261, "a125", 0x2465); Set(262, "a126", 0x2466); Set(263, "a127", 0x2467);
        Set(264, "a128", 0x2468); Set(265, "a129", 0x2469); Set(266, "a130", 0x2776);
        Set(267, "a131", 0x2777); Set(270, "a132", 0x2778); Set(271, "a133", 0x2779);
        Set(272, "a134", 0x277A); Set(273, "a135", 0x277B); Set(274, "a136", 0x277C);
        Set(275, "a137", 0x277D); Set(276, "a138", 0x277E); Set(277, "a139", 0x277F);
        Set(300, "a140", 0x2780); Set(301, "a141", 0x2781); Set(302, "a142", 0x2782);
        Set(303, "a143", 0x2783); Set(304, "a144", 0x2784); Set(305, "a145", 0x2785);
        Set(306, "a146", 0x2786); Set(307, "a147", 0x2787); Set(310, "a148", 0x2788);
        Set(311, "a149", 0x2789); Set(312, "a150", 0x278A); Set(313, "a151", 0x278B);
        Set(314, "a152", 0x278C); Set(315, "a153", 0x278D); Set(316, "a154", 0x278E);
        Set(317, "a155", 0x278F); Set(320, "a156", 0x2790); Set(321, "a157", 0x2791);
        Set(322, "a158", 0x2792); Set(323, "a159", 0x2793); Set(324, "a160", 0x2794);
        Set(325, "a161", 0x2192); Set(326, "a163", 0x2194); Set(327, "a164", 0x2195);
        Set(330, "a196", 0x2798); Set(331, "a165", 0x2799); Set(332, "a192", 0x279A);
        Set(333, "a166", 0x279B); Set(334, "a167", 0x279C); Set(335, "a168", 0x279D);
        Set(336, "a169", 0x279E); Set(337, "a170", 0x279F); Set(340, "a171", 0x27A0);
        Set(341, "a172", 0x27A1); Set(342, "a173", 0x27A2); Set(343, "a162", 0x27A3);
        Set(344, "a174", 0x27A4); Set(345, "a175", 0x27A5); Set(346, "a176", 0x27A6);
        Set(347, "a177", 0x27A7); Set(350, "a178", 0x27A8); Set(351, "a179", 0x27A9);
        Set(352, "a193", 0x27AA); Set(353, "a180", 0x27AB); Set(354, "a199", 0x27AC);
        Set(355, "a181", 0x27AD); Set(356, "a200", 0x27AE); Set(357, "a182", 0x27AF);
        Set(361, "a201", 0x27B1); Set(362, "a183", 0x27B2); Set(363, "a184", 0x27B3);
        Set(364, "a197", 0x27B4); Set(365, "a185", 0x27B5); Set(366, "a194", 0x27B6);
        Set(367, "a198", 0x27B7); Set(370, "a186", 0x27B8); Set(371, "a195", 0x27B9);
        Set(372, "a187", 0x27BA); Set(373, "a188", 0x27BB); Set(374, "a189", 0x27BC);
        Set(375, "a190", 0x27BD); Set(376, "a191", 0x27BE);

        Names = n;
    }

    /// <summary>The character of <paramref name="code"/>; '\0' for a code Table D.6 leaves unencoded.</summary>
    public static char Decode(int code) => code is >= 0 and < 256 ? Chars[code] : '\0';

    /// <summary>The character of a ZapfDingbats glyph name such as <c>a71</c>.</summary>
    public static bool TryGetChar(string glyphName, out char c) => NameToChar.TryGetValue(glyphName, out c);
}
