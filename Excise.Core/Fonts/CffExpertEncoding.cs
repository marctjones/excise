namespace Excise.Core.Fonts;

/// <summary>
/// The predefined Expert encoding of a CFF font (Technical Note #5176, Appendix B), code to glyph name: small
/// capitals, old-style figures and fractions. Its codes differ from those of MacExpertEncoding.
/// </summary>
internal static class CffExpertEncoding
{
    private static readonly string?[] Names = Build();

    public static string?[] Copy() => [.. Names];

    private static string?[] Build()
    {
        var names = new string?[256];
        void Set(int first, params ReadOnlySpan<string> run)
        {
            foreach (var name in run)
                names[first++] = name;
        }

        Set(32, "space", "exclamsmall", "Hungarumlautsmall");
        Set(36, "dollaroldstyle", "dollarsuperior", "ampersandsmall", "Acutesmall", "parenleftsuperior",
            "parenrightsuperior", "twodotenleader", "onedotenleader", "comma", "hyphen", "period", "fraction",
            "zerooldstyle", "oneoldstyle", "twooldstyle", "threeoldstyle", "fouroldstyle", "fiveoldstyle",
            "sixoldstyle", "sevenoldstyle", "eightoldstyle", "nineoldstyle", "colon", "semicolon", "commasuperior",
            "threequartersemdash", "periodsuperior", "questionsmall");
        Set(65, "asuperior", "bsuperior", "centsuperior", "dsuperior", "esuperior");
        Set(73, "isuperior");
        Set(76, "lsuperior", "msuperior", "nsuperior", "osuperior");
        Set(82, "rsuperior", "ssuperior", "tsuperior");
        Set(86, "ff", "fi", "fl", "ffi", "ffl", "parenleftinferior");
        Set(93, "parenrightinferior", "Circumflexsmall", "hyphensuperior", "Gravesmall", "Asmall", "Bsmall",
            "Csmall", "Dsmall", "Esmall", "Fsmall", "Gsmall", "Hsmall", "Ismall", "Jsmall", "Ksmall", "Lsmall",
            "Msmall", "Nsmall", "Osmall", "Psmall", "Qsmall", "Rsmall", "Ssmall", "Tsmall", "Usmall", "Vsmall",
            "Wsmall", "Xsmall", "Ysmall", "Zsmall", "colonmonetary", "onefitted", "rupiah", "Tildesmall");
        Set(161, "exclamdownsmall", "centoldstyle", "Lslashsmall");
        Set(166, "Scaronsmall", "Zcaronsmall", "Dieresissmall", "Brevesmall", "Caronsmall");
        Set(172, "Dotaccentsmall");
        Set(175, "Macronsmall");
        Set(178, "figuredash", "hypheninferior");
        Set(182, "Ogoneksmall", "Ringsmall", "Cedillasmall");
        Set(188, "onequarter", "onehalf", "threequarters", "questiondownsmall", "oneeighth", "threeeighths",
            "fiveeighths", "seveneighths", "onethird", "twothirds");
        Set(200, "zerosuperior", "onesuperior", "twosuperior", "threesuperior", "foursuperior", "fivesuperior",
            "sixsuperior", "sevensuperior", "eightsuperior", "ninesuperior", "zeroinferior", "oneinferior",
            "twoinferior", "threeinferior", "fourinferior", "fiveinferior", "sixinferior", "seveninferior",
            "eightinferior", "nineinferior", "centinferior", "dollarinferior", "periodinferior", "commainferior",
            "Agravesmall", "Aacutesmall", "Acircumflexsmall", "Atildesmall", "Adieresissmall", "Aringsmall",
            "AEsmall", "Ccedillasmall", "Egravesmall", "Eacutesmall", "Ecircumflexsmall", "Edieresissmall",
            "Igravesmall", "Iacutesmall", "Icircumflexsmall", "Idieresissmall", "Ethsmall", "Ntildesmall",
            "Ogravesmall", "Oacutesmall", "Ocircumflexsmall", "Otildesmall", "Odieresissmall", "OEsmall",
            "Oslashsmall", "Ugravesmall", "Uacutesmall", "Ucircumflexsmall", "Udieresissmall", "Yacutesmall",
            "Thornsmall", "Ydieresissmall");
        return names;
    }
}
