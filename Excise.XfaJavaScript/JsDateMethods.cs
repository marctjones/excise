using System.Globalization;

namespace Excise.XfaJavaScript;

/// <summary>
/// The <c>Date</c> of ECMAScript 5.1. It reads the clock and the time zone and nothing else of the computer, so
/// what depends on the computer's language (<c>toLocaleDateString</c> and its like) is left out.
/// </summary>
internal sealed class JsDateMethods(JsConvert convert, JsBudget budget)
{
    private static readonly string[] Months = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];
    private static readonly string[] WeekDays = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];

    private TimeZoneInfo Zone => budget.Limits.Clock.LocalTimeZone;

    private double Local(double time) => time + JsCalendar.Offset(Zone, time);

    private double ToUtc(double local) => JsCalendar.ToUtc(Zone, local);

    public double Now()
    {
        budget.ClockReads++;
        return budget.Limits.Clock.GetUtcNow().ToUnixTimeMilliseconds();
    }

    /// <summary><c>new Date(...)</c>.</summary>
    public JsDateValue Make(IReadOnlyList<object?> args)
    {
        if (args.Count == 0) return new JsDateValue(Now());
        if (args.Count > 1) return new JsDateValue(JsCalendar.Clip(ToUtc(FromParts(args))));
        if (args[0] is JsDateValue same) return new JsDateValue(same.Time);
        return new JsDateValue(convert.ToPrimitive(args[0]) is string text ? Parse(text) : JsCalendar.Clip(convert.ToNumber(args[0])));
    }

    /// <summary><c>Date.now</c>, <c>Date.parse</c> and <c>Date.UTC</c>.</summary>
    public object CallStatic(string name, IReadOnlyList<object?> args) => name switch
    {
        "now" => Now(),
        "parse" => Parse(convert.ToText(args.Count > 0 ? args[0] : JsUndefined.Value)),
        _ => args.Count < 2 ? throw new JsRefuseException("Date.UTC with less than a month") : JsCalendar.Clip(FromParts(args)),
    };

    private double FromParts(IReadOnlyList<object?> args)
    {
        double[] parts = [0, 0, 1, 0, 0, 0, 0];
        for (var i = 0; i < Math.Min(args.Count, 7); i++) parts[i] = convert.ToNumber(args[i]);
        // A year of two digits is one of the 1900s.
        if (Math.Truncate(parts[0]) is >= 0 and <= 99) parts[0] = 1900 + Math.Truncate(parts[0]);
        return JsCalendar.Make(parts);
    }

    /// <summary>The year, month from 0, day and time of day here at a time.</summary>
    public double[] LocalParts(double time) => JsCalendar.Split(Local(time)).Parts;

    /// <summary>The time of a year, month from 1, day and time of day here; null when there is no such date.</summary>
    public double? FromLocal(ReadOnlySpan<double> given)
    {
        double[] parts = [.. given];
        if (parts[1] is < 1 or > 12 || parts[2] is < 1 or > 31 || parts[3] > 23 || parts[4] > 59 || parts[5] > 59) return null;
        parts[1]--;
        var made = JsCalendar.Make(parts);
        return JsCalendar.Split(made).Parts[1] == parts[1] ? JsCalendar.Clip(ToUtc(made)) : null;   // the 31st of February
    }

    /// <summary>Which of the parts a method reads or writes, from the year; -1 when it is no such method.</summary>
    private static int PartOf(string name) => name switch
    {
        "FullYear" => 0,
        "Month" => 1,
        "Date" => 2,
        "Hours" => 3,
        "Minutes" => 4,
        "Seconds" => 5,
        "Milliseconds" => 6,
        _ => -1,
    };

    private static bool IsPart(string name, out bool isSet, out bool isUtc, out int part)
    {
        isSet = name.StartsWith("set", StringComparison.Ordinal);
        isUtc = false;
        part = -1;
        if (!isSet && !name.StartsWith("get", StringComparison.Ordinal)) return false;
        var rest = name.AsSpan(3);
        isUtc = rest.StartsWith("UTC", StringComparison.Ordinal);
        part = PartOf(rest[(isUtc ? 3 : 0)..].ToString());
        return part >= 0;
    }

    public static bool Has(string name) => IsPart(name, out _, out _, out _) || name is "getDay" or "getUTCDay" or "getYear" or "setYear"
        or "getTime" or "setTime" or "valueOf" or "getTimezoneOffset" or "toString" or "toDateString" or "toTimeString" or "toUTCString"
        or "toGMTString" or "toISOString" or "toJSON";

    public static bool Changes(string name) => name.StartsWith("set", StringComparison.Ordinal);

    public object? Call(JsDateValue date, string name, IReadOnlyList<object?> args)
    {
        if (IsPart(name, out var isSet, out var isUtc, out var part))
        {
            if (isSet) return SetFrom(date, part, isUtc, args);
            return double.IsNaN(date.Time) ? double.NaN : JsCalendar.Split(isUtc ? date.Time : Local(date.Time)).Parts[part];
        }
        var first = args.Count > 0 ? args[0] : JsUndefined.Value;
        switch (name)
        {
            case "getTime" or "valueOf":
                return date.Time;
            case "setTime":
                return date.Time = JsCalendar.Clip(convert.ToNumber(first));
            case "setYear":
                var year = Math.Truncate(convert.ToNumber(first));
                return SetFrom(date, 0, isUtc: false, [year is >= 0 and <= 99 ? 1900 + year : year]);
            case "toISOString" when double.IsNaN(date.Time):
                throw JsThrownException.RangeError("Invalid time value");
            case "toJSON" when double.IsNaN(date.Time):
                return null;
            case "toString" or "toDateString" or "toTimeString" or "toUTCString" or "toGMTString" when double.IsNaN(date.Time):
                return "Invalid Date";
            case "toString" or "toDateString" or "toTimeString" or "toUTCString" or "toGMTString" or "toISOString" or "toJSON":
                budget.ReserveString(40);
                return Text(date.Time, name);
        }
        if (double.IsNaN(date.Time)) return double.NaN;
        return name switch
        {
            "getDay" => (double)JsCalendar.Split(Local(date.Time)).WeekDay,
            "getUTCDay" => (double)JsCalendar.Split(date.Time).WeekDay,
            "getYear" => JsCalendar.Split(Local(date.Time)).Parts[0] - 1900,
            "getTimezoneOffset" => 0 - JsCalendar.Offset(Zone, date.Time) / 60_000,
            _ => throw new JsRefuseException($"Date method '{name}'"),
        };
    }

    /// <summary>Set one part and, with more arguments, those after it: <c>setHours(8, 30)</c>.</summary>
    private double SetFrom(JsDateValue date, int part, bool isUtc, IReadOnlyList<object?> args)
    {
        // A time can be set down to its milliseconds, and a day only down to the day.
        var last = part < 3 ? 2 : 6;
        var given = new double[Math.Clamp(args.Count, 1, last - part + 1)];
        for (var i = 0; i < given.Length; i++) given[i] = i < args.Count ? convert.ToNumber(args[i]) : double.NaN;

        var time = date.Time;
        if (double.IsNaN(time))
        {
            if (part != 0) return double.NaN;
            time = 0;   // a year makes a date of what was none
        }
        else if (!isUtc)
        {
            time = Local(time);
        }
        var parts = JsCalendar.Split(time).Parts;
        given.CopyTo(parts, part);
        var made = JsCalendar.Make(parts);
        return date.Time = JsCalendar.Clip(isUtc ? made : ToUtc(made));
    }

    /// <summary>
    /// The text of a time. After the offset, other engines add the zone's name in their own way, and the standard
    /// leaves this text to each engine; here it ends with the offset.
    /// </summary>
    public string Text(double time, string method = "toString")
    {
        if (double.IsNaN(time)) return "Invalid Date";
        var isUtc = method is "toISOString" or "toJSON" or "toUTCString" or "toGMTString";
        var (p, weekDay) = JsCalendar.Split(isUtc ? time : Local(time));
        var clock = string.Create(CultureInfo.InvariantCulture, $"{p[3]:00}:{p[4]:00}:{p[5]:00}");
        if (method is "toISOString" or "toJSON")
        {
            var full = p[0] is >= 0 and <= 9999 ? p[0].ToString("0000", CultureInfo.InvariantCulture) : p[0].ToString("+000000;-000000", CultureInfo.InvariantCulture);
            return string.Create(CultureInfo.InvariantCulture, $"{full}-{p[1] + 1:00}-{p[2]:00}T{clock}.{p[6]:000}Z");
        }
        var year = p[0].ToString("0000;-0000", CultureInfo.InvariantCulture);
        if (isUtc) return string.Create(CultureInfo.InvariantCulture, $"{WeekDays[weekDay]}, {p[2]:00} {Months[(int)p[1]]} {year} {clock} GMT");

        var day = string.Create(CultureInfo.InvariantCulture, $"{WeekDays[weekDay]} {Months[(int)p[1]]} {p[2]:00} {year}");
        if (method == "toDateString") return day;
        var minutes = (int)(JsCalendar.Offset(Zone, time) / 60_000);
        var zone = string.Create(CultureInfo.InvariantCulture, $"GMT{(minutes < 0 ? '-' : '+')}{Math.Abs(minutes) / 60:00}{Math.Abs(minutes) % 60:00}");
        return method == "toTimeString" ? $"{clock} {zone}" : $"{day} {clock} {zone}";
    }

    // Reading text -------------------------------------------------------------------------------

    /// <summary>
    /// The time a text says. Besides the standard's own form this reads the forms that engines agree on: 12/31/2020,
    /// 2020/12/31, December 31, 2020 and 31 December 2020, with or without a time, and what <c>toString</c>
    /// writes. A text without a digit is no date. Engines differ about all others, so those end the script.
    /// </summary>
    private double Parse(string text)
    {
        budget.Work(text.Length);
        text = text.Trim();
        if (!text.AsSpan().ContainsAnyInRange('0', '9')) return double.NaN;
        if (text.Length <= 100 && (TryStandard(text, out var time) || TryCommon(text, out time))) return time;
        throw new JsRefuseException($"a date written as '{(text.Length > 40 ? text[..40] + "…" : text)}'");
    }

    /// <summary>YYYY, YYYY-MM or YYYY-MM-DD, which are in UTC, and a time after it with its zone.</summary>
    private static bool TryStandard(string text, out double time)
    {
        time = double.NaN;
        var at = 0;
        double[] parts = [0, 1, 1, 0, 0, 0, 0];
        var sign = text[0] is '+' or '-' ? text[at++] : ' ';
        if (!Digits(text, ref at, sign == ' ' ? 4 : 6, out parts[0])) return false;
        if (sign == '-') parts[0] = -parts[0];
        for (var i = 1; i < 3 && at < text.Length && text[at] == '-'; i++)
        {
            at++;
            if (!Digits(text, ref at, 2, out parts[i])) return false;
        }
        double offset = 0;
        if (at < text.Length)
        {
            if (text[at++] != 'T' || !Digits(text, ref at, 2, out parts[3]) || !Skip(text, ref at, ':') || !Digits(text, ref at, 2, out parts[4])) return false;
            if (Skip(text, ref at, ':') && !Digits(text, ref at, 2, out parts[5])) return false;
            if (Skip(text, ref at, '.'))
            {
                var start = at;
                while (at < text.Length && char.IsAsciiDigit(text[at])) at++;
                if (at == start) return false;
                parts[6] = double.Parse(text[start..Math.Min(at, start + 3)].PadRight(3, '0'), CultureInfo.InvariantCulture);
            }
            // Without a zone, version 5.1 of the standard means UTC and later ones the local time.
            if (at == text.Length) return false;
            if (!Skip(text, ref at, 'Z'))
            {
                var east = text[at] == '+';
                if (text[at++] is not ('+' or '-') || !Digits(text, ref at, 2, out var hours) || !Skip(text, ref at, ':')
                    || !Digits(text, ref at, 2, out var minutes) || hours > 23 || minutes > 59) return false;
                offset = (hours * 60 + minutes) * (east ? 60_000 : -60_000);
            }
            if (at != text.Length) return false;
        }
        parts[1]--;
        if (!IsTime(parts) || parts[1] is < 0 or > 11 || parts[2] < 1) return true;
        var made = JsCalendar.Make(parts);
        // The 31st of February: the parts come back different.
        if (parts[2] > 28 && JsCalendar.Split(JsCalendar.Make([parts[0], parts[1], parts[2], 0, 0, 0, 0])).Parts[1] != parts[1]) return true;
        time = JsCalendar.Clip(made - offset);
        return true;
    }

    private static bool IsTime(double[] parts) => parts[4] <= 59 && parts[5] <= 59
        && (parts[3] <= 23 || (parts[3] == 24 && parts[4] == 0 && parts[5] == 0 && parts[6] == 0));

    private static bool Digits(string text, ref int at, int count, out double value)
    {
        value = 0;
        if (at + count > text.Length) return false;
        for (var end = at + count; at < end; at++)
        {
            if (!char.IsAsciiDigit(text[at])) return false;
            value = value * 10 + (text[at] - '0');
        }
        return true;
    }

    private static bool Skip(string text, ref int at, char wanted)
    {
        if (at >= text.Length || text[at] != wanted) return false;
        at++;
        return true;
    }

    private bool TryCommon(string text, out double time)
    {
        time = double.NaN;
        // What toString adds after the offset is a remark.
        if (text.EndsWith(')') && text.LastIndexOf('(') is > 0 and var remark && text.Contains("GMT", StringComparison.Ordinal)) text = text[..remark];
        var words = text.Replace(',', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (words.Count > 1 && Array.Exists(WeekDays, d => IsNameOf(words[0], d))) words.RemoveAt(0);
        if (words.Count == 0) return false;

        double[] parts = [0, 0, 1, 0, 0, 0, 0];
        var used = 0;
        if (words[0].Split('/') is [var a, var b, var c])
        {
            var yearFirst = a.Length == 4;
            var (year, month, day) = yearFirst ? (a, b, c) : (c, a, b);
            if (!Number(year, 4, 4, out parts[0]) || !Number(month, 1, 2, out parts[1]) || !Number(day, 1, 2, out parts[2])) return false;
            parts[1]--;
            used = 1;
        }
        else if (words.Count >= 3)
        {
            // toString gives the month, the day and the year; a letter often has the day first.
            var monthAt = char.IsAsciiDigit(words[0][0]) ? 1 : 0;
            parts[1] = Array.FindIndex(Months, m => IsNameOf(words[monthAt], m));
            if (parts[1] < 0 || !Number(words[1 - monthAt], 1, 2, out parts[2]) || !Number(words[2], 4, 4, out parts[0])) return false;
            used = 3;
        }
        else
        {
            return false;
        }

        double? offset = null;
        if (used < words.Count)
        {
            var clock = words[used++].Split(':');
            if (clock.Length is < 2 or > 3) return false;
            for (var i = 0; i < clock.Length; i++)
                if (!Number(clock[i], i == 0 ? 1 : 2, 2, out parts[3 + i])) return false;
            if (used < words.Count && words[used].ToUpperInvariant() is "AM" or "PM")
            {
                if (parts[3] is < 1 or > 12) return true;
                parts[3] = parts[3] % 12 + (words[used++][0] is 'p' or 'P' ? 12 : 0);
            }
            if (used < words.Count && words[used] is "GMT" or "UTC" or "Z")
            {
                offset = 0;
                used++;
            }
            else if (used < words.Count && words[used] is ['G', 'M', 'T', '+' or '-', _, _, _, _] zone && Number(zone[4..], 4, 4, out var written))
            {
                offset = (Math.Floor(written / 100) * 60 + written % 100) * (zone[3] == '+' ? 60_000 : -60_000);
                used++;
            }
        }
        if (used != words.Count) return false;
        if (!IsTime(parts) || parts[1] is < 0 or > 11 || parts[2] is < 1 or > 31) return true;

        var made = JsCalendar.Make(parts);
        time = JsCalendar.Clip(offset is { } known ? made - known : ToUtc(made));
        return true;
    }

    /// <summary>A name in full or by its first three letters, a full stop after it or not.</summary>
    private static bool IsNameOf(string word, string shortName)
    {
        word = word.TrimEnd('.');
        return word.Equals(shortName, StringComparison.OrdinalIgnoreCase) || Array.Exists(FullNames,
            f => f.StartsWith(shortName, StringComparison.Ordinal) && word.Equals(f, StringComparison.OrdinalIgnoreCase));
    }

    private static readonly string[] FullNames =
    [
        "January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December",
        "Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday",
    ];

    private static bool Number(string word, int least, int most, out double value)
    {
        var at = 0;
        value = 0;
        return word.Length >= least && word.Length <= most && Digits(word, ref at, word.Length, out value);
    }
}
