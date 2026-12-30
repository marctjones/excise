namespace Excise.Core.Fonts;

/// <summary>Steps through the PostScript text of a Type 1 font program.</summary>
internal static class Type1Text
{
    public static void SkipWhite(string text, ref int index)
    {
        while (index < text.Length && char.IsWhiteSpace(text[index]))
            index++;
    }

    /// <summary>Reads a whole number with an optional minus. Without one, <paramref name="index"/> stays.</summary>
    /// <exception cref="OverflowException">The number is too large.</exception>
    public static bool TryReadInt(string text, ref int index, out int value)
    {
        value = 0;
        var isNegative = index < text.Length && text[index] == '-';
        var start = isNegative ? index + 1 : index;
        var p = start;
        for (; p < text.Length && char.IsDigit(text[p]); p++)
            value = checked(value * 10 + (text[p] - '0'));
        if (p == start)
            return false;

        index = p;
        if (isNegative) value = -value;
        return true;
    }

    public static bool IsNameCharacter(char c) => !char.IsWhiteSpace(c) && !"/[]<>()".Contains(c);
}
