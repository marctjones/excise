using System.Globalization;
using System.Text;

namespace Excise.Forms.Calculation;

/// <summary>
/// How the standard form functions read and write numbers (#2369). A field stores a plain number with a
/// point (<c>-1234.5</c>); its format decides only what is shown.
/// </summary>
internal static class FormNumbers
{
    /// <summary>
    /// The number a calculation reads from a field's value, or null when it holds none.
    /// <c>AFMakeNumber</c> takes a comma as the decimal mark and stops at the first character that is not
    /// part of the number, so it reads "1,234.50" as 1.234. A value with well-formed thousands groups AND a
    /// decimal mark can only mean one number, and is read as that number here.
    /// </summary>
    internal static double? Read(string? value)
    {
        if (value == null)
            return null;
        var text = value.Trim();
        if (text.Contains(',') && text.Contains('.')
            && (Normalize(text, commaDecimal: false) ?? Normalize(text, commaDecimal: true)) is { } grouped)
            return Parse(grouped);

        var comma = text.IndexOf(',');
        if (comma >= 0)
            text = string.Concat(text.AsSpan(0, comma), ".", text.AsSpan(comma + 1));
        return Parse(text[..NumberPrefixLength(text)]);
    }

    private static double? Parse(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)
            ? number
            : null;

    /// <summary>The length of the number <paramref name="s"/> starts with; 0 when it starts with none.</summary>
    private static int NumberPrefixLength(string s)
    {
        var at = s.Length > 0 && s[0] is '+' or '-' ? 1 : 0;
        var digits = 0;
        while (at < s.Length && char.IsAsciiDigit(s[at])) { at++; digits++; }
        if (at < s.Length && s[at] == '.')
        {
            at++;
            while (at < s.Length && char.IsAsciiDigit(s[at])) { at++; digits++; }
        }
        if (digits == 0)
            return 0;
        if (at < s.Length && s[at] is 'e' or 'E')
        {
            var exponent = at + 1;
            if (exponent < s.Length && s[exponent] is '+' or '-') exponent++;
            if (exponent < s.Length && char.IsAsciiDigit(s[exponent]))
            {
                while (exponent < s.Length && char.IsAsciiDigit(s[exponent])) exponent++;
                at = exponent;
            }
        }
        return at;
    }

    /// <summary>
    /// What a person typed as the plain number a field stores, or null when it is not one number.
    /// Accepts the thousands separators of the notation in use, so "1,234.50" is 1234.50, and an accountant's
    /// "(5.00)" as -5.00. Keeps the digits as typed: nothing is rounded.
    /// </summary>
    internal static string? Normalize(string text, bool commaDecimal)
    {
        text = text.Trim();
        var negative = false;
        if (text.Length > 2 && text[0] == '(' && text[^1] == ')')
        {
            negative = true;
            text = text[1..^1].Trim();
        }
        else if (text.Length > 0 && text[0] is '-' or '+' or '\u2212')
        {
            negative = text[0] != '+';
            text = text[1..].Trim();
        }

        var (whole, fraction) = Split(text, commaDecimal ? ',' : '.');
        var digits = Ungroup(whole, commaDecimal ? '.' : ',');
        if (digits == null && commaDecimal)
        {
            // "1234.5" in a comma notation: a point that cannot be a thousands separator is a decimal point.
            (whole, fraction) = Split(text, '.');
            digits = AllDigits(whole) ? whole : null;
        }
        if (digits == null || !AllDigits(fraction) || digits.Length + fraction.Length == 0)
            return null;

        digits = digits.TrimStart('0');
        var result = (digits.Length == 0 ? "0" : digits) + (fraction.Length > 0 ? "." + fraction : "");
        return negative ? "-" + result : result;

        static (string Whole, string Fraction) Split(string s, char mark) =>
            s.IndexOf(mark) is >= 0 and var at ? (s[..at], s[(at + 1)..]) : (s, "");
    }

    /// <summary>The digits of a whole part without its thousands separators; null when they are misplaced.</summary>
    private static string? Ungroup(string whole, char separator)
    {
        if (AllDigits(whole))
            return whole;
        foreach (var mark in new[] { separator, '\'', '\u2019', ' ', '\u00A0', '\u202F' })
        {
            var groups = whole.Split(mark);
            if (groups.Length > 1 && groups[0].Length is >= 1 and <= 3 && groups[0][0] != '0' && groups.All(AllDigits)
                && groups.Skip(1).All(g => g.Length == 3))
                return string.Concat(groups);
        }
        return null;
    }

    private static bool AllDigits(string s) => s.All(char.IsAsciiDigit);

    /// <summary>
    /// A calculated number as the text a field stores: the shortest digits that read back as the same number,
    /// without an exponent up to 21 digits, which is how every script-running reader writes it.
    /// </summary>
    internal static string ToText(double value)
    {
        if (value == 0)
            return "0";
        var text = value.ToString("R", CultureInfo.InvariantCulture);
        var e = text.IndexOf('E');
        if (e < 0 || Math.Abs(value) is >= 1e21 or < 1e-7)
            return text;

        var exponent = int.Parse(text.AsSpan(e + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        var negative = text[0] == '-';
        var mantissa = text[(negative ? 1 : 0)..e];
        var digits = mantissa.Replace(".", "");
        var point = 1 + exponent; // the mantissa has one digit before its point
        var plain = point <= 0
            ? "0." + new string('0', -point) + digits
            : digits.Length <= point
                ? digits.PadRight(point, '0')
                : digits[..point] + "." + digits[point..];
        return negative ? "-" + plain : plain;
    }

    /// <summary>
    /// The number with <paramref name="decimals"/> decimals and the separators of an Acrobat
    /// <c>sepStyle</c>: 0 is 1,234.56; 1 is 1234.56; 2 is 1.234,56; 3 is 1234,56; 4 is 1'234.56.
    /// </summary>
    internal static string ToDisplay(double value, int decimals, int separatorStyle)
    {
        var (group, mark) = separatorStyle switch
        {
            0 => (",", "."),
            1 => ("", "."),
            2 => (".", ","),
            3 => ("", ","),
            _ => ("'", "."),
        };
        var plain = RoundHalfUp(Math.Abs(value), decimals);
        var point = plain.IndexOf('.');
        var whole = point < 0 ? plain : plain[..point];

        var text = new StringBuilder();
        if (value < 0)
            text.Append('-');
        for (var i = 0; i < whole.Length; i++)
        {
            if (i > 0 && (whole.Length - i) % 3 == 0)
                text.Append(group);
            text.Append(whole[i]);
        }
        if (point >= 0)
            text.Append(mark).Append(plain, point + 1, plain.Length - point - 1);
        return text.ToString();
    }

    /// <summary>
    /// The digits of <paramref name="value"/> with an exact half rounded up, as the form functions round:
    /// 1234.5 to 1235. .NET's own "F0" writes 1234.
    /// </summary>
    private static string RoundHalfUp(double value, int decimals)
    {
        const int guard = 25; // digits beyond the rounding place; a half shows as 5 and zeros
        var exact = value.ToString("F" + (decimals + guard).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        var kept = exact[..^guard].TrimEnd('.').ToCharArray();
        if (exact[^guard] < '5')
            return new string(kept);
        for (var i = kept.Length - 1; i >= 0; i--)
        {
            if (kept[i] == '.')
                continue;
            if (kept[i] != '9')
            {
                kept[i]++;
                return new string(kept);
            }
            kept[i] = '0';
        }
        return "1" + new string(kept);
    }

    /// <summary>
    /// The sum rounded once: Neumaier's compensation keeps the cents that repeated addition of decimal
    /// fractions loses.
    /// </summary>
    internal static double Sum(IEnumerable<double> values)
    {
        double sum = 0, lost = 0;
        foreach (var value in values)
        {
            var next = sum + value;
            lost += Math.Abs(sum) >= Math.Abs(value) ? sum - next + value : value - next + sum;
            sum = next;
        }
        return sum + lost;
    }
}
