namespace Excise.Core.Fonts;

/// <summary>
/// The built-in encoding of the standard Symbol font, code to glyph name:
/// ISO 32000-2 Annex D.5, Table D.5. A non-embedded Symbol font with no
/// <c>/Encoding</c> (or a <c>/Differences</c> without <c>/BaseEncoding</c>)
/// means these glyphs: 0x61 is alpha, 0xB7 bullet, 0xA3 lessequal (#2214).
/// </summary>
internal static class SymbolEncoding
{
    public static readonly IReadOnlyList<string?> Names = Build();

    private static string?[] Build()
    {
        var n = new string?[256];
        // Codes as Annex D prints them, in octal.
        void Set(int octal, string name) => n[(octal / 100 * 64) + (octal / 10 % 10 * 8) + (octal % 10)] = name;

        Set(40, "space"); Set(41, "exclam"); Set(42, "universal"); Set(43, "numbersign");
        Set(44, "existential"); Set(45, "percent"); Set(46, "ampersand"); Set(47, "suchthat");
        Set(50, "parenleft"); Set(51, "parenright"); Set(52, "asteriskmath"); Set(53, "plus");
        Set(54, "comma"); Set(55, "minus"); Set(56, "period"); Set(57, "slash");
        Set(60, "zero"); Set(61, "one"); Set(62, "two"); Set(63, "three");
        Set(64, "four"); Set(65, "five"); Set(66, "six"); Set(67, "seven");
        Set(70, "eight"); Set(71, "nine"); Set(72, "colon"); Set(73, "semicolon");
        Set(74, "less"); Set(75, "equal"); Set(76, "greater"); Set(77, "question");
        Set(100, "congruent"); Set(101, "Alpha"); Set(102, "Beta"); Set(103, "Chi");
        Set(104, "Delta"); Set(105, "Epsilon"); Set(106, "Phi"); Set(107, "Gamma");
        Set(110, "Eta"); Set(111, "Iota"); Set(112, "theta1"); Set(113, "Kappa");
        Set(114, "Lambda"); Set(115, "Mu"); Set(116, "Nu"); Set(117, "Omicron");
        Set(120, "Pi"); Set(121, "Theta"); Set(122, "Rho"); Set(123, "Sigma");
        Set(124, "Tau"); Set(125, "Upsilon"); Set(126, "sigma1"); Set(127, "Omega");
        Set(130, "Xi"); Set(131, "Psi"); Set(132, "Zeta"); Set(133, "bracketleft");
        Set(134, "therefore"); Set(135, "bracketright"); Set(136, "perpendicular"); Set(137, "underscore");
        Set(140, "radicalex"); Set(141, "alpha"); Set(142, "beta"); Set(143, "chi");
        Set(144, "delta"); Set(145, "epsilon"); Set(146, "phi"); Set(147, "gamma");
        Set(150, "eta"); Set(151, "iota"); Set(152, "phi1"); Set(153, "kappa");
        Set(154, "lambda"); Set(155, "mu"); Set(156, "nu"); Set(157, "omicron");
        Set(160, "pi"); Set(161, "theta"); Set(162, "rho"); Set(163, "sigma");
        Set(164, "tau"); Set(165, "upsilon"); Set(166, "omega1"); Set(167, "omega");
        Set(170, "xi"); Set(171, "psi"); Set(172, "zeta"); Set(173, "braceleft");
        Set(174, "bar"); Set(175, "braceright"); Set(176, "similar"); Set(240, "Euro");
        Set(241, "Upsilon1"); Set(242, "minute"); Set(243, "lessequal"); Set(244, "fraction");
        Set(245, "infinity"); Set(246, "florin"); Set(247, "club"); Set(250, "diamond");
        Set(251, "heart"); Set(252, "spade"); Set(253, "arrowboth"); Set(254, "arrowleft");
        Set(255, "arrowup"); Set(256, "arrowright"); Set(257, "arrowdown"); Set(260, "degree");
        Set(261, "plusminus"); Set(262, "second"); Set(263, "greaterequal"); Set(264, "multiply");
        Set(265, "proportional"); Set(266, "partialdiff"); Set(267, "bullet"); Set(270, "divide");
        Set(271, "notequal"); Set(272, "equivalence"); Set(273, "approxequal"); Set(274, "ellipsis");
        Set(275, "arrowvertex"); Set(276, "arrowhorizex"); Set(277, "carriagereturn"); Set(300, "aleph");
        Set(301, "Ifraktur"); Set(302, "Rfraktur"); Set(303, "weierstrass"); Set(304, "circlemultiply");
        Set(305, "circleplus"); Set(306, "emptyset"); Set(307, "intersection"); Set(310, "union");
        Set(311, "propersuperset"); Set(312, "reflexsuperset"); Set(313, "notsubset"); Set(314, "propersubset");
        Set(315, "reflexsubset"); Set(316, "element"); Set(317, "notelement"); Set(320, "angle");
        Set(321, "gradient"); Set(322, "registerserif"); Set(323, "copyrightserif"); Set(324, "trademarkserif");
        Set(325, "product"); Set(326, "radical"); Set(327, "dotmath"); Set(330, "logicalnot");
        Set(331, "logicaland"); Set(332, "logicalor"); Set(333, "arrowdblboth"); Set(334, "arrowdblleft");
        Set(335, "arrowdblup"); Set(336, "arrowdblright"); Set(337, "arrowdbldown"); Set(340, "lozenge");
        Set(341, "angleleft"); Set(342, "registersans"); Set(343, "copyrightsans"); Set(344, "trademarksans");
        Set(345, "summation"); Set(346, "parenlefttp"); Set(347, "parenleftex"); Set(350, "parenleftbt");
        Set(351, "bracketlefttp"); Set(352, "bracketleftex"); Set(353, "bracketleftbt"); Set(354, "bracelefttp");
        Set(355, "braceleftmid"); Set(356, "braceleftbt"); Set(357, "braceex"); Set(361, "angleright");
        Set(362, "integral"); Set(363, "integraltp"); Set(364, "integralex"); Set(365, "integralbt");
        Set(366, "parenrighttp"); Set(367, "parenrightex"); Set(370, "parenrightbt"); Set(371, "bracketrighttp");
        Set(372, "bracketrightex"); Set(373, "bracketrightbt"); Set(374, "bracerighttp"); Set(375, "bracerightmid");
        Set(376, "bracerightbt");
        return n;
    }
}
