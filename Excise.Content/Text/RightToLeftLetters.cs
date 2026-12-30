namespace Excise.Content.Text;

/// <summary>
/// Which characters are strongly right to left: Hebrew, Arabic, Syriac, Thaana, N'Ko and their neighbours,
/// the Hebrew and Arabic presentation forms, and the scripts above U+FFFF, such as Adlam. The Arabic
/// digits are not: numbers read from left to right.
/// </summary>
/// <remarks>This asks for a range of characters. The order of a line is <see cref="BidiReorderer"/>'s work.</remarks>
internal static class RightToLeftLetters
{
    /// <summary>Half of a pair that stands for one character is never right to left.</summary>
    public static bool Is(int codePoint) =>
        codePoint >= 0x0590 && codePoint is (<= 0x08FF and not (>= 0x0660 and <= 0x0669) and not (>= 0x06F0 and <= 0x06F9))
            or (>= 0xFB1D and <= 0xFDFF)
            or (>= 0xFE70 and <= 0xFEFF)
            or (>= 0x10800 and <= 0x10FFF)
            or (>= 0x1E800 and <= 0x1EFFF);

    /// <summary>Whether <paramref name="text"/> holds such a character.</summary>
    public static bool AreIn(string? text)
    {
        for (var i = 0; i < (text?.Length ?? 0); i++)
        {
            if (text![i] < 0x0590)
                continue;
            if (Is(char.IsSurrogatePair(text, i) ? char.ConvertToUtf32(text, i++) : text[i]))
                return true;
        }
        return false;
    }
}
