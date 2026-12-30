using System.Globalization;
using System.Text;

namespace Excise.Forms.Calculation;

/// <summary>
/// Dates and times in the masks of <c>AFDate_FormatEx</c> and <c>AFTime_FormatEx</c> (#2369): <c>m</c> month,
/// <c>d</c> day, <c>y</c> year, <c>H</c> and <c>h</c> hours, <c>M</c> minutes, <c>s</c> seconds, <c>t</c>
/// am or pm, <c>\</c> before a literal letter. Month and day names are English, as in the masks' own functions.
/// </summary>
internal static class FormDates
{
    /// <summary>The masks <c>AFDate_Format(n)</c> numbers.</summary>
    internal static readonly string[] DateMasks =
    [
        "m/d", "m/d/yy", "mm/dd/yy", "mm/yy", "d-mmm", "d-mmm-yy", "dd-mmm-yy", "yy-mm-dd", "mmm-yy",
        "mmmm-yy", "mmm d, yyyy", "mmmm d, yyyy", "m/d/yy h:MM tt", "m/d/yy HH:MM",
    ];

    /// <summary>The masks <c>AFTime_Format(n)</c> numbers.</summary>
    internal static readonly string[] TimeMasks = ["HH:MM", "h:MM tt", "HH:MM:ss", "h:MM:ss tt"];

    private static readonly CultureInfo English = CultureInfo.InvariantCulture;

    /// <summary>A run of one mask letter, or (<see cref="Letter"/> 0) a literal.</summary>
    private readonly record struct Token(char Letter, int Length, string Literal);

    private static List<Token> Tokenize(string mask)
    {
        var tokens = new List<Token>();
        for (var i = 0; i < mask.Length;)
        {
            var c = mask[i];
            if (c == '\\' && i + 1 < mask.Length)
            {
                tokens.Add(new Token('\0', 1, mask[i + 1].ToString()));
                i += 2;
                continue;
            }
            var longest = c switch { 'm' or 'd' or 'y' => 4, 'H' or 'h' or 'M' or 's' or 't' => 2, _ => 0 };
            var length = 1;
            while (length < longest && i + length < mask.Length && mask[i + length] == c) length++;
            if (c == 'y' && length < 4) length = Math.Min(length, 2);
            tokens.Add(longest == 0 || (c == 'y' && length < 2)
                ? new Token('\0', length, new string(c, length))
                : new Token(c, length, ""));
            i += length;
        }
        return tokens;
    }

    internal static string Format(DateTime value, string mask)
    {
        var text = new StringBuilder();
        foreach (var token in Tokenize(mask))
        {
            text.Append((token.Letter, token.Length) switch
            {
                ('m', 4) => English.DateTimeFormat.GetMonthName(value.Month),
                ('m', 3) => English.DateTimeFormat.GetAbbreviatedMonthName(value.Month),
                ('m', _) => Number(value.Month, token.Length),
                ('d', 4) => English.DateTimeFormat.GetDayName(value.DayOfWeek),
                ('d', 3) => English.DateTimeFormat.GetAbbreviatedDayName(value.DayOfWeek),
                ('d', _) => Number(value.Day, token.Length),
                ('y', 4) => Number(value.Year, 4),
                ('y', _) => Number(value.Year % 100, 2),
                ('H', _) => Number(value.Hour, token.Length),
                ('h', _) => Number((value.Hour + 11) % 12 + 1, token.Length),
                ('M', _) => Number(value.Minute, token.Length),
                ('s', _) => Number(value.Second, token.Length),
                ('t', 2) => value.Hour < 12 ? "am" : "pm",
                ('t', _) => value.Hour < 12 ? "a" : "p",
                _ => token.Literal,
            });
        }
        return text.ToString();

        static string Number(int n, int width) => n.ToString("D" + width.ToString(English), English);
    }

    /// <summary>
    /// The date a person means by <paramref name="text"/> in a field with this mask: its numbers in the
    /// mask's order whatever the separators, a month by name, or a year-first ISO date. Null when it names no
    /// date: February 31 is refused, not moved into March.
    /// </summary>
    internal static DateTime? Parse(string text, string mask, DateTime today)
    {
        var tokens = Tokenize(mask);
        var literals = string.Concat(tokens.Select(t => t.Letter == '\0' ? t.Literal : " "));
        var order = tokens.Where(t => t.Letter != '\0' && !(t is { Letter: 'd', Length: > 2 })).Select(t => t.Letter).ToList();
        if (!Scan(text, literals, out var numbers, out var month, out var afternoon) || (numbers.Count == 0 && month == 0))
            return null;

        var timeOnly = !order.Exists(c => c is 'm' or 'd' or 'y');
        int year = today.Year, day = timeOnly ? today.Day : 1, minute = 0, second = 0;
        int? hour = null;
        if (timeOnly && (month != 0 || text.Contains('/')))
            return null;
        if (timeOnly)
            month = today.Month;

        // Which part of the date each number is: the mask's order, unless what was typed says otherwise.
        var slots = order.Where(c => c != 't').ToList();
        if (!timeOnly)
        {
            var date = slots.Where(c => c is 'm' or 'd' or 'y').ToList();
            if (month != 0)
            {
                date.Remove('m');
                if (numbers.Count >= 2)
                    date = [.. numbers[0].Digits > 2 ? "yd" : "dy"];
            }
            else if (numbers.Count >= 3)
            {
                if (numbers[0].Digits == 4)
                    date = ['y', 'm', 'd'];
                else if (date.Count < 3 || (date[0] == 'y' && numbers[2].Digits == 4)) // a full date typed into "mmm-yy" or "yy-mm-dd"
                    date = [.. date[0] == 'd' ? "dmy" : "mdy"];
                if (date is ['d', 'm', ..] && numbers[1].Value is > 12 and <= 31) // 3/15/2024 can only be March 15
                    date = ['m', 'd', .. date[2..]];
            }
            slots = [.. date, .. slots.Where(c => c is not ('m' or 'd' or 'y'))];
        }
        // A time typed beside a date, or seconds beside a time, that the mask has no place for.
        var hasTime = slots.Exists(c => c is 'H' or 'h' or 'M' or 's');
        if (text.Contains(':') && !hasTime)
            slots.AddRange("HMs");
        else if (timeOnly && slots.Count == 2)
            slots.Add('s');
        if (numbers.Count > slots.Count)
            return null;

        for (var i = 0; i < numbers.Count; i++)
        {
            var (n, digits) = numbers[i];
            switch (slots[i])
            {
                case 'm': month = n; break;
                case 'd': day = n; break;
                case 'y': year = digits > 2 ? n : n < 50 ? 2000 + n : 1900 + n; break;
                case 'M': minute = n; break;
                case 's': second = n; break;
                default: hour = n; break;
            }
        }

        // A mask that asks for a day and gets none ("March") is an unfinished date, but a missing year is
        // this year's.
        if (!timeOnly && slots.Contains('d') && numbers.Count <= slots.IndexOf('d'))
            return null;
        if (month == 0)
            month = order.Contains('m') ? 0 : 1;
        if (afternoon is { } pm)
        {
            if (hour is not (>= 1 and <= 12))
                return null;
            hour = hour % 12 + (pm ? 12 : 0);
        }
        // A date without a time is noon: no reader's time zone then moves it to another day.
        var h = hour ?? 12;
        if (!hasTime)
            (h, minute, second) = (12, 0, 0);
        return year is >= 1 and <= 9999 && month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month)
            && h <= 23 && minute <= 59 && second <= 59
            ? new DateTime(year, month, day, h, minute, second, DateTimeKind.Unspecified)
            : null;
    }

    /// <summary>The numbers, month name and am/pm of a typed date; false when it holds any other word but the mask's own.</summary>
    private static bool Scan(string text, string literals, out List<(int Value, int Digits)> numbers, out int month, out bool? afternoon)
    {
        numbers = [];
        month = 0;
        afternoon = null;
        for (var i = 0; i < text.Length;)
        {
            var start = i;
            if (char.IsAsciiDigit(text[i]))
            {
                while (i < text.Length && char.IsAsciiDigit(text[i])) i++;
                if (i - start > 4)
                    return false;
                numbers.Add((int.Parse(text.AsSpan(start, i - start), NumberStyles.None, English), i - start));
            }
            else if (char.IsLetter(text[i]))
            {
                while (i < text.Length && char.IsLetter(text[i])) i++;
                var word = text[start..i];
                if (word.ToUpperInvariant() is "AM" or "A" or "PM" or "P")
                    afternoon = char.ToUpperInvariant(word[0]) == 'P';
                else if (month == 0 && NameIndex(word, English.DateTimeFormat.MonthNames) is var m and > 0)
                    month = m;
                else if (NameIndex(word, English.DateTimeFormat.DayNames) == 0
                    && word.ToUpperInvariant() is not ("ST" or "ND" or "RD" or "TH" or "T")
                    && !literals.Contains(word, StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            else
            {
                i++;
            }
        }
        return true;

        static int NameIndex(string word, string[] names) => word.Length < 3
            ? 0
            : Array.FindIndex(names, n => n.StartsWith(word, StringComparison.OrdinalIgnoreCase)) + 1;
    }
}
