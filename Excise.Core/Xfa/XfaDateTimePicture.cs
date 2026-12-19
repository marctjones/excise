using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Excise.Core.Xfa;

/// <summary>A canonical time (XFA 3.3 p1046): hour, minute, second, millisecond and an optional zone offset in minutes.</summary>
internal readonly record struct XfaTime(int Hour, int Minute, int Second, int Millisecond, int? ZoneMinutes);

/// <summary>Canonical date and time values (XFA 3.3 p1045-1047).</summary>
internal static class XfaDateTimeValue
{
    private static readonly Regex DatePart = new(@"^([0-9]{4})(?:(-?)([0-9]{2})(?:\2([0-9]{2}))?)?$", RegexOptions.CultureInvariant);
    private static readonly Regex TimePart = new(
        @"^([0-9]{2})(?:(:?)([0-9]{2})(?:\2([0-9]{2})(?:\.([0-9]{1,3}))?)?)?(Z|[+-][0-9]{2}(?::?[0-9]{2})?)?$",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// Reads a canonical date (<c>YYYY[-MM[-DD]]</c>, <c>YYYY[MM[DD]]</c>), time (<c>HH[:MM[:SS[.FFF]]][zone]</c>)
    /// or date-time (the two joined by <c>T</c>). A date without a month or day has none to format.
    /// </summary>
    public static bool TryParseCanonical(string text, out DateOnly? date, out XfaTime? time)
    {
        date = null;
        time = null;
        var value = text.Trim();
        if (value.Length == 0)
            return false;
        // A date-time joins the two with T; a time alone has colons; anything else is a date.
        int t = value.IndexOf('T');
        string? datePart = t >= 0 ? value[..t] : value.Contains(':', StringComparison.Ordinal) ? null : value;
        string? timePart = t >= 0 ? value[(t + 1)..] : datePart == null ? value : null;

        if (datePart != null)
        {
            var m = DatePart.Match(datePart);
            // A partial date (YYYY, YYYY-MM) has no day to format.
            if (!m.Success || !m.Groups[3].Success || !m.Groups[4].Success)
                return false;
            int year = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            int month = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            int day = int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture);
            if (year < 1 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
                return false;
            date = new DateOnly(year, month, day);
        }
        if (timePart != null)
        {
            var m = TimePart.Match(timePart);
            if (!m.Success)
                return false;
            int hour = Int(m.Groups[1]), minute = Int(m.Groups[3]), second = Int(m.Groups[4]);
            int millis = m.Groups[5].Success ? int.Parse(m.Groups[5].Value.PadRight(3, '0'), CultureInfo.InvariantCulture) : 0;
            if (hour > 24 || minute > 59 || second > 59)
                return false;
            int? zone = null;
            if (m.Groups[6].Success)
            {
                var z = m.Groups[6].Value;
                if (z == "Z")
                {
                    zone = 0;
                }
                else
                {
                    var digits = z[1..].Replace(":", string.Empty, StringComparison.Ordinal);
                    int hours = int.Parse(digits[..2], CultureInfo.InvariantCulture);
                    int minutes = digits.Length >= 4 ? int.Parse(digits[2..4], CultureInfo.InvariantCulture) : 0;
                    zone = (hours * 60 + minutes) * (z[0] == '-' ? -1 : 1);
                }
            }
            time = new XfaTime(hour % 24, minute, second, millis, zone);
        }
        return date != null || time != null;
    }

    private static int Int(Group g) => g.Success ? int.Parse(g.Value, CultureInfo.InvariantCulture) : 0;

    public static string CanonicalDate(int year, int month, int day)
        => string.Create(CultureInfo.InvariantCulture, $"{year:D4}-{month:D2}-{day:D2}");

    public static string ZoneText(int minutes, bool colon)
    {
        if (minutes == 0)
            return "Z";
        var sign = minutes < 0 ? "-" : "+";
        minutes = Math.Abs(minutes);
        return string.Create(CultureInfo.InvariantCulture, $"{sign}{minutes / 60:D2}{(colon ? ":" : string.Empty)}{minutes % 60:D2}");
    }
}

/// <summary>Date picture clauses (XFA 3.3 p1167-1172), the standard symbols only.</summary>
internal static class XfaDatePicture
{
    private const string Symbols = "DJMEeGYW";

    public static string? Check(string body)
    {
        if (!XfaPictureToken.TryTokenize(body, Symbols, string.Empty, out var tokens, out var bad))
            return $"the date picture '{body}' has the symbol '{bad}', which excise does not apply (#2019)";
        foreach (var t in tokens.Where(t => !t.IsLiteral && t.Symbol is not ('?' or '*' or '+')))
        {
            bool known = t.Symbol switch
            {
                'D' => t.Count is 1 or 2,
                'J' => t.Count is 1 or 3,
                'M' => t.Count is >= 1 and <= 4,
                'E' => t.Count is 1 or 3 or 4,
                'e' or 'G' => t.Count == 1,
                'Y' => t.Count is 2 or 4,
                _ => t.Count == 2,   // WW
            };
            if (!known)
                return $"'{new string(t.Symbol, t.Count)}' in the date picture '{body}' is not a symbol excise applies (#2019)";
        }
        return null;
    }

    public static bool TryFormat(string body, DateOnly date, XfaLocale locale, out string text)
    {
        text = string.Empty;
        if (Check(body) != null || !XfaPictureToken.TryTokenize(body, Symbols, string.Empty, out var tokens, out _))
            return false;
        var sb = new StringBuilder();
        var inv = CultureInfo.InvariantCulture;
        int weekday = (int)date.DayOfWeek;   // 0 = Sunday
        foreach (var t in tokens)
        {
            XfaPicture.Tick();
            if (t.IsLiteral)
            {
                sb.Append(t.Literal);
                continue;
            }
            sb.Append((t.Symbol, t.Count) switch
            {
                ('D', 1) => date.Day.ToString(inv),
                ('D', _) => date.Day.ToString("D2", inv),
                ('J', 1) => date.DayOfYear.ToString(inv),
                ('J', _) => date.DayOfYear.ToString("D3", inv),
                ('M', 1) => date.Month.ToString(inv),
                ('M', 2) => date.Month.ToString("D2", inv),
                ('M', 3) => locale.MonthAbbr[date.Month - 1],
                ('M', _) => locale.MonthNames[date.Month - 1],
                ('E', 1) => (weekday + 1).ToString(inv),
                ('E', 3) => locale.DayAbbr[weekday],
                ('E', _) => locale.DayNames[weekday],
                ('e', _) => (weekday == 0 ? 7 : weekday).ToString(inv),
                ('G', _) => locale.Eras[1],
                ('Y', 2) => (date.Year % 100).ToString("D2", inv),
                ('Y', _) => date.Year.ToString("D4", inv),
                ('W', _) => ISOWeek.GetWeekOfYear(date.ToDateTime(TimeOnly.MinValue)).ToString("D2", inv),
                _ => " ",   // ? * +
            });
        }
        text = sb.ToString();
        return true;
    }

    /// <summary>The parse expression; groups (prefixed) y4, y2, m, mn (a month name), d, j.</summary>
    public static string? ParsePattern(string body, XfaLocale locale, string prefix)
    {
        if (Check(body) != null || !XfaPictureToken.TryTokenize(body, Symbols, string.Empty, out var tokens, out _))
            return null;
        var sb = new StringBuilder();
        foreach (var t in tokens)
        {
            XfaPicture.Tick();
            if (t.IsLiteral)
            {
                sb.Append(Regex.Escape(t.Literal!));
                continue;
            }
            sb.Append((t.Symbol, t.Count) switch
            {
                ('D', 1) => $"(?<{prefix}d>[0-9]{{1,2}})",
                ('D', _) => $"(?<{prefix}d>[0-9]{{2}})",
                ('J', 1) => $"(?<{prefix}j>[0-9]{{1,3}})",
                ('J', _) => $"(?<{prefix}j>[0-9]{{3}})",
                ('M', 1) => $"(?<{prefix}m>[0-9]{{1,2}})",
                ('M', 2) => $"(?<{prefix}m>[0-9]{{2}})",
                ('M', 3) => $"(?<{prefix}ma>{Names(locale.MonthAbbr)})",
                ('M', _) => $"(?<{prefix}mn>{Names(locale.MonthNames)})",
                ('E', 1) or ('e', _) => "[1-7]",
                ('E', 3) => $"(?:{Names(locale.DayAbbr)})",
                ('E', _) => $"(?:{Names(locale.DayNames)})",
                ('G', _) => $"(?:{Names(locale.Eras)})",
                ('Y', 2) => $"(?<{prefix}y2>[0-9]{{2}})",
                ('Y', _) => $"(?<{prefix}y4>[0-9]{{4}})",
                ('W', _) => "[0-9]{2}",
                _ => XfaPictureToken.GlobalPattern(t.Symbol),
            });
        }
        return sb.ToString();
    }

    internal static string Names(IEnumerable<string> names)
        => string.Join('|', names.OrderByDescending(n => n.Length).Select(Regex.Escape));

    public static bool TryCanonical(Match match, string prefix, XfaLocale locale, out string canonical)
    {
        canonical = string.Empty;
        int year;
        if (match.Groups[prefix + "y4"].Success)
        {
            year = int.Parse(match.Groups[prefix + "y4"].Value, CultureInfo.InvariantCulture);
        }
        else if (match.Groups[prefix + "y2"].Success)
        {
            // p1171: the century split year is 30; 00-29 are 2000-2029, 30-99 are 1930-1999.
            int yy = int.Parse(match.Groups[prefix + "y2"].Value, CultureInfo.InvariantCulture);
            year = yy < 30 ? 2000 + yy : 1900 + yy;
        }
        else
        {
            return false;
        }

        int month, day;
        if (match.Groups[prefix + "j"].Success)
        {
            int dayOfYear = int.Parse(match.Groups[prefix + "j"].Value, CultureInfo.InvariantCulture);
            if (year < 1 || dayOfYear < 1 || dayOfYear > (DateTime.IsLeapYear(year) ? 366 : 365))
                return false;
            var d = new DateOnly(year, 1, 1).AddDays(dayOfYear - 1);
            canonical = XfaDateTimeValue.CanonicalDate(d.Year, d.Month, d.Day);
            return true;
        }
        if (match.Groups[prefix + "m"].Success)
            month = int.Parse(match.Groups[prefix + "m"].Value, CultureInfo.InvariantCulture);
        else if (match.Groups[prefix + "mn"].Success)
            month = IndexOf(locale.MonthNames, match.Groups[prefix + "mn"].Value) + 1;
        else if (match.Groups[prefix + "ma"].Success)
            month = IndexOf(locale.MonthAbbr, match.Groups[prefix + "ma"].Value) + 1;
        else
            return false;
        if (!match.Groups[prefix + "d"].Success)
            return false;
        day = int.Parse(match.Groups[prefix + "d"].Value, CultureInfo.InvariantCulture);
        if (year < 1 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
            return false;
        canonical = XfaDateTimeValue.CanonicalDate(year, month, day);
        return true;
    }

    internal static int IndexOf(IReadOnlyList<string> names, string value)
    {
        for (int i = 0; i < names.Count; i++)
        {
            if (string.Equals(names[i], value, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }
}

/// <summary>Time picture clauses (XFA 3.3 p1173-1176), the standard symbols only.</summary>
internal static class XfaTimePicture
{
    private const string Symbols = "hkHKMSFAZz";

    public static string? Check(string body)
    {
        if (!XfaPictureToken.TryTokenize(body, Symbols, string.Empty, out var tokens, out var bad))
            return $"the time picture '{body}' has the symbol '{bad}', which excise does not apply (#2019)";
        foreach (var t in tokens.Where(t => !t.IsLiteral && t.Symbol is not ('?' or '*' or '+')))
        {
            bool known = t.Symbol switch
            {
                'h' or 'k' or 'H' or 'K' or 'M' or 'S' or 'z' => t.Count is 1 or 2,
                'F' => t.Count == 3,
                _ => t.Count == 1,   // A, Z
            };
            if (!known)
                return $"'{new string(t.Symbol, t.Count)}' in the time picture '{body}' is not a symbol excise applies (#2019)";
        }
        return null;
    }

    public static bool TryFormat(string body, XfaTime time, XfaLocale locale, out string text)
    {
        text = string.Empty;
        if (Check(body) != null || !XfaPictureToken.TryTokenize(body, Symbols, string.Empty, out var tokens, out _))
            return false;
        var sb = new StringBuilder();
        var inv = CultureInfo.InvariantCulture;
        int h12 = (time.Hour + 11) % 12 + 1;
        foreach (var t in tokens)
        {
            XfaPicture.Tick();
            if (t.IsLiteral)
            {
                sb.Append(t.Literal);
                continue;
            }
            string? part = (t.Symbol, t.Count) switch
            {
                ('h', 1) => h12.ToString(inv),
                ('h', _) => h12.ToString("D2", inv),
                ('k', 1) => (time.Hour % 12).ToString(inv),
                ('k', _) => (time.Hour % 12).ToString("D2", inv),
                ('H', 1) => time.Hour.ToString(inv),
                ('H', _) => time.Hour.ToString("D2", inv),
                ('K', 1) => (time.Hour == 0 ? 24 : time.Hour).ToString(inv),
                ('K', _) => (time.Hour == 0 ? 24 : time.Hour).ToString("D2", inv),
                ('M', 1) => time.Minute.ToString(inv),
                ('M', _) => time.Minute.ToString("D2", inv),
                ('S', 1) => time.Second.ToString(inv),
                ('S', _) => time.Second.ToString("D2", inv),
                ('F', _) => time.Millisecond.ToString("D3", inv),
                ('A', _) => locale.Meridiem[time.Hour < 12 ? 0 : 1],
                // A zone is written only when the value carries one: excise has no local zone to assume.
                ('Z', _) => time.ZoneMinutes is { } z ? (z == 0 ? "GMT" : "GMT" + XfaDateTimeValue.ZoneText(z, colon: true)) : null,
                ('z', 1) => time.ZoneMinutes is { } z1 ? XfaDateTimeValue.ZoneText(z1, colon: false) : null,
                ('z', _) => time.ZoneMinutes is { } z2 ? XfaDateTimeValue.ZoneText(z2, colon: true) : null,
                _ => " ",
            };
            if (part == null)
                return false;
            sb.Append(part);
        }
        text = sb.ToString();
        return true;
    }

    /// <summary>The parse expression; groups (prefixed) h12, h24, k12, k24, mi, s, f, a (meridiem), z.</summary>
    public static string? ParsePattern(string body, XfaLocale locale, string prefix)
    {
        if (Check(body) != null || !XfaPictureToken.TryTokenize(body, Symbols, string.Empty, out var tokens, out _))
            return null;
        // p1174: an hour of the meridiem without the meridiem is invalid for input parsing.
        if (tokens.Any(t => t.Symbol is 'h' or 'k') && !tokens.Any(t => t.Symbol == 'A'))
            return null;
        var sb = new StringBuilder();
        foreach (var t in tokens)
        {
            XfaPicture.Tick();
            if (t.IsLiteral)
            {
                sb.Append(Regex.Escape(t.Literal!));
                continue;
            }
            string digits = t.Count == 1 ? "[0-9]{1,2}" : "[0-9]{2}";
            sb.Append(t.Symbol switch
            {
                'h' => $"(?<{prefix}h12>{digits})",
                'k' => $"(?<{prefix}k12>{digits})",
                'H' => $"(?<{prefix}h24>{digits})",
                'K' => $"(?<{prefix}k24>{digits})",
                'M' => $"(?<{prefix}mi>{digits})",
                'S' => $"(?<{prefix}s>{digits})",
                'F' => $"(?<{prefix}f>[0-9]{{3}})",
                'A' => $"(?<{prefix}a>{XfaDatePicture.Names(locale.Meridiem)})",
                'Z' => $"(?<{prefix}gmt>GMT|UTC)(?<{prefix}z>[+-][0-9]{{2}}:?[0-9]{{2}})?",
                'z' => $"(?<{prefix}z>Z|[+-][0-9]{{2}}(?::?[0-9]{{2}})?)",
                _ => XfaPictureToken.GlobalPattern(t.Symbol),
            });
        }
        return sb.ToString();
    }

    public static bool TryCanonical(Match match, string prefix, XfaLocale locale, out string canonical)
    {
        canonical = string.Empty;
        int Get(string name) => match.Groups[prefix + name].Success
            ? int.Parse(match.Groups[prefix + name].Value, CultureInfo.InvariantCulture) : -1;
        int hour;
        if (Get("h24") is >= 0 and var h24)
        {
            hour = h24;
        }
        else if (Get("k24") is >= 1 and var k24)
        {
            hour = k24 % 24;
        }
        else
        {
            bool pm = match.Groups[prefix + "a"].Success && XfaDatePicture.IndexOf(locale.Meridiem, match.Groups[prefix + "a"].Value) == 1;
            if (Get("h12") is >= 1 and <= 12 and var h12)
                hour = h12 % 12 + (pm ? 12 : 0);
            else if (Get("k12") is >= 0 and <= 11 and var k12)
                hour = k12 + (pm ? 12 : 0);
            else
                return false;
        }
        int minute = Math.Max(0, Get("mi")), second = Math.Max(0, Get("s"));
        if (hour > 23 || minute > 59 || second > 59)
            return false;
        var sb = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"{hour:D2}:{minute:D2}:{second:D2}"));
        if (Get("f") is >= 0 and var millis)
            sb.Append(CultureInfo.InvariantCulture, $".{millis:D3}");
        if (match.Groups[prefix + "z"].Success)
            sb.Append(match.Groups[prefix + "z"].Value);
        else if (match.Groups[prefix + "gmt"].Success)
            sb.Append('Z');
        canonical = sb.ToString();
        return true;
    }
}
