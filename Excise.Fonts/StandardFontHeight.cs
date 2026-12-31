namespace Excise.Fonts;

/// <summary>
/// How far the characters of Helvetica, Times and Courier can reach above the baseline when the font is not in the file.
/// Every reader has its own version of them, so this is a height that none of the usual ones passes: Adobe's, Arial,
/// Times New Roman, Courier New, Nimbus, Liberation and Bitstream's.
/// </summary>
internal static class StandardFontHeight
{
    private static readonly string[] Families = ["Helvetica", "Arial", "Times-", "TimesNewRoman", "Courier"];

    /// <returns>Ems above the baseline; null for another font or anything but ASCII.</returns>
    public static double? Of(string? baseFont, string? character)
    {
        if (baseFont is null || character is not [(>= ' ' and <= '~' or '\u00A0') and var c]) return null;
        var name = baseFont.Length > 7 && baseFont[6] == '+' ? baseFont[7..] : baseFont;
        name = name.Replace(" ", "", StringComparison.Ordinal);
        if (!Families.Any(family => name.StartsWith(family, StringComparison.OrdinalIgnoreCase))) return null;
        if (c is ' ' or '\u00A0') return 0;
        return c is '$' or '|' or '\\' or '/' or '(' or ')' or '[' or ']' or '{' or '}' or '@' ? 0.84 : 0.75;
    }
}
