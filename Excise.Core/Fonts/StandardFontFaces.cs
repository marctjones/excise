using static Excise.Core.Graphics.PdfFont.StandardFonts;

namespace Excise.Core.Fonts;

/// <summary>The names of the standard-14 faces.</summary>
internal static class StandardFontFaces
{
    public enum Symbolic { None, Symbol, ZapfDingbats }

    /// <summary>The three families that have a bold, an italic and a bold italic face.</summary>
    public enum Family { Helvetica, Times, Courier }

    /// <summary>The <c>/BaseFont</c> of a family's face. Which family a font belongs to is for the caller to say.</summary>
    public static string Name(Family family, bool bold, bool italic) => (family, bold, italic) switch
    {
        (Family.Courier, false, false) => Courier,
        (Family.Courier, true, false) => CourierBold,
        (Family.Courier, false, true) => CourierOblique,
        (Family.Courier, true, true) => CourierBoldOblique,
        (Family.Times, false, false) => TimesRoman,
        (Family.Times, true, false) => TimesBold,
        (Family.Times, false, true) => TimesItalic,
        (Family.Times, true, true) => TimesBoldItalic,
        (_, false, false) => Helvetica,
        (_, true, false) => HelveticaBold,
        (_, false, true) => HelveticaOblique,
        (_, true, true) => HelveticaBoldOblique,
    };

    /// <summary>
    /// Which of the two symbolic faces a <c>/BaseFont</c> names, matched
    /// on the name itself (subset prefix and a <c>,Style</c> suffix removed), not a
    /// substring: "SegoeUISymbol" or "AppleSymbols" is not Symbol and must not read
    /// its codes as Greek. The encoding resolver and the metrics share it.
    /// </summary>
    public static Symbolic SymbolicFace(string? baseFont)
    {
        if (string.IsNullOrEmpty(baseFont)) return Symbolic.None;
        var name = baseFont.Length > 7 && baseFont[6] == '+' ? baseFont[7..] : baseFont;
        var comma = name.IndexOf(',');
        if (comma >= 0) name = name[..comma];

        if (name is "Symbol" or "SymbolMT" || name.StartsWith("Symbol-", StringComparison.Ordinal))
            return Symbolic.Symbol;
        if (name is "Dingbats" || name.Contains("ZapfDingbats", StringComparison.OrdinalIgnoreCase))
            return Symbolic.ZapfDingbats;
        return Symbolic.None;
    }
}
