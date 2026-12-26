using System.Globalization;
using System.Numerics;

namespace Excise.XfaJavaScript;

/// <summary>Numbers as text and back, by the rules of ECMAScript 5.1 sections 9.3.1, 9.8.1 and 15.7.4.</summary>
internal static class JsNumberText
{
    /// <summary>The shortest text that reads back as the same number, written the way JavaScript writes it.</summary>
    public static string Format(double d)
    {
        if (double.IsNaN(d)) return "NaN";
        if (double.IsInfinity(d)) return d > 0 ? "Infinity" : "-Infinity";
        if (d == 0) return "0";

        // "E16" would round; "R" gives the shortest digits in some layout, and only the digits are kept.
        var text = Math.Abs(d).ToString("R", CultureInfo.InvariantCulture);
        var exponent = 0;
        if (text.IndexOf('E') is >= 0 and var e)
        {
            exponent = int.Parse(text.AsSpan(e + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            text = text[..e];
        }
        var point = text.IndexOf('.');
        var pointAt = (point < 0 ? text.Length : point) + exponent;
        var digits = point < 0 ? text : text.Remove(point, 1);
        var leading = digits.Length - digits.TrimStart('0').Length;
        pointAt -= leading;
        digits = digits.Trim('0');

        var sign = d < 0 ? "-" : "";
        if (pointAt is > 0 and <= 21)
        {
            return digits.Length <= pointAt
                ? sign + digits.PadRight(pointAt, '0')
                : $"{sign}{digits[..pointAt]}.{digits[pointAt..]}";
        }
        if (pointAt is > -6 and <= 0)
            return $"{sign}0.{new string('0', -pointAt)}{digits}";

        var power = pointAt - 1;
        var mantissa = digits.Length == 1 ? digits : $"{digits[0]}.{digits[1..]}";
        return string.Create(CultureInfo.InvariantCulture, $"{sign}{mantissa}e{(power < 0 ? "-" : "+")}{Math.Abs(power)}");
    }

    /// <summary><c>toFixed</c>: decides on the number's exact value, so 1.005 gives "1.00" and 2.5 gives "3".</summary>
    public static string ToFixed(double d, int places)
    {
        if (!double.IsFinite(d) || Math.Abs(d) >= 1e21) return Format(d);

        var bits = BitConverter.DoubleToInt64Bits(Math.Abs(d));
        var biased = (int)(bits >> 52);
        var mantissa = new BigInteger((bits & 0xFFFFFFFFFFFFF) | (biased == 0 ? 0 : 1L << 52));
        var shift = Math.Max(biased, 1) - 1075;

        var scaled = mantissa * BigInteger.Pow(10, places);
        scaled = shift >= 0
            ? scaled << shift
            : (scaled + (BigInteger.One << (-shift - 1))) >> -shift;

        var text = scaled.ToString(CultureInfo.InvariantCulture).PadLeft(places + 1, '0');
        if (places > 0) text = text.Insert(text.Length - places, ".");
        return d < 0 ? "-" + text : text;
    }

    /// <summary>A whole number in another base. False when the number has a fraction or is too large to be exact.</summary>
    public static bool TryFormatWhole(double d, int radix, out string text)
    {
        text = "";
        if (d != Math.Floor(d) || Math.Abs(d) > 9007199254740991) return false;
        Span<char> buffer = stackalloc char[64];
        var at = buffer.Length;
        var rest = (long)Math.Abs(d);
        do
        {
            buffer[--at] = "0123456789abcdefghijklmnopqrstuvwxyz"[(int)(rest % radix)];
            rest /= radix;
        }
        while (rest > 0);
        if (d < 0) buffer[--at] = '-';
        text = new string(buffer[at..]);
        return true;
    }

    /// <summary><c>Number(text)</c>: the whole text has to be a number, and no text is 0.</summary>
    public static double Parse(string text)
    {
        var s = TrimSpace(text.AsSpan());
        if (s.IsEmpty) return 0;
        if (s.Length > 2 && s[0] == '0' && s[1] is 'x' or 'X')
        {
            foreach (var c in s[2..])
                if (!char.IsAsciiHexDigit(c)) return double.NaN;
            return ParseDigits(s[2..], 16);
        }
        return DecimalLength(s) == s.Length ? ParseDecimal(s) : double.NaN;
    }

    /// <summary><c>parseFloat</c>: the longest number the text starts with.</summary>
    public static double ParseLeading(string text)
    {
        var s = TrimSpace(text.AsSpan());
        var length = DecimalLength(s);
        return length == 0 ? double.NaN : ParseDecimal(s[..length]);
    }

    /// <summary><c>parseInt</c>.</summary>
    public static double ParseWhole(string text, int radix)
    {
        var s = TrimSpace(text.AsSpan());
        var negative = false;
        if (s.Length > 0 && s[0] is '+' or '-')
        {
            negative = s[0] == '-';
            s = s[1..];
        }
        if (radix is 0 or 16 && s.Length > 1 && s[0] == '0' && s[1] is 'x' or 'X')
        {
            s = s[2..];
            radix = 16;
        }
        if (radix == 0) radix = 10;
        if (radix is < 2 or > 36) return double.NaN;

        var length = 0;
        while (length < s.Length && DigitValue(s[length]) < radix) length++;
        if (length == 0) return double.NaN;
        var value = ParseDigits(s[..length], radix);
        return negative ? -value : value;
    }

    /// <summary>Digits already known to be valid in <paramref name="radix"/>, rounded once.</summary>
    public static double ParseDigits(ReadOnlySpan<char> digits, int radix)
    {
        digits = digits.TrimStart('0');
        if (digits.IsEmpty) return 0;
        if (radix == 10) return double.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture);
        if (digits.Length > 1024) return double.PositiveInfinity;
        var value = BigInteger.Zero;
        foreach (var c in digits) value = value * radix + DigitValue(c);
        // BigInteger's own conversion cuts off instead of rounding.
        return double.Parse(value.ToString(CultureInfo.InvariantCulture), NumberStyles.None, CultureInfo.InvariantCulture);
    }

    /// <summary>JavaScript's white space and line ends, which differ from .NET's in two characters.</summary>
    public static bool IsSpace(char c) => c == '\uFEFF' || (char.IsWhiteSpace(c) && c != '\u0085');

    public static ReadOnlySpan<char> TrimSpace(ReadOnlySpan<char> s)
    {
        var start = 0;
        while (start < s.Length && IsSpace(s[start])) start++;
        var end = s.Length;
        while (end > start && IsSpace(s[end - 1])) end--;
        return s[start..end];
    }

    private static int DigitValue(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'z' => c - 'a' + 10,
        >= 'A' and <= 'Z' => c - 'A' + 10,
        _ => 99,
    };

    /// <summary>How much of the start of <paramref name="s"/> is a decimal number, sign and exponent included.</summary>
    private static int DecimalLength(ReadOnlySpan<char> s)
    {
        var i = s.Length > 0 && s[0] is '+' or '-' ? 1 : 0;
        if (s[i..].StartsWith("Infinity", StringComparison.Ordinal)) return i + "Infinity".Length;

        var digits = SkipDigits(s, ref i);
        if (i < s.Length && s[i] == '.')
        {
            var afterPoint = i + 1;
            var decimals = SkipDigits(s, ref afterPoint);
            if (digits + decimals > 0) i = afterPoint;
            digits += decimals;
        }
        if (digits == 0) return 0;
        if (i < s.Length && s[i] is 'e' or 'E')
        {
            var afterE = i + 1;
            if (afterE < s.Length && s[afterE] is '+' or '-') afterE++;
            if (SkipDigits(s, ref afterE) > 0) i = afterE;
        }
        return i;
    }

    private static int SkipDigits(ReadOnlySpan<char> s, ref int i)
    {
        var from = i;
        while (i < s.Length && char.IsAsciiDigit(s[i])) i++;
        return i - from;
    }

    private static double ParseDecimal(ReadOnlySpan<char> s)
    {
        if (s.EndsWith("Infinity", StringComparison.Ordinal))
            return s[0] == '-' ? double.NegativeInfinity : double.PositiveInfinity;
        return double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
    }
}
