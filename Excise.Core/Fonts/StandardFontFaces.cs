namespace Excise.Core.Fonts;

/// <summary>
/// Which of the two symbolic standard-14 faces a <c>/BaseFont</c> names, matched
/// on the name itself (subset prefix and a <c>,Style</c> suffix removed), not a
/// substring: "SegoeUISymbol" or "AppleSymbols" is not Symbol and must not read
/// its codes as Greek. The encoding resolver and the metrics share it.
/// </summary>
internal static class StandardFontFaces
{
    public enum Symbolic { None, Symbol, ZapfDingbats }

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
