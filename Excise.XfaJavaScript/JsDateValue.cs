namespace Excise.XfaJavaScript;

/// <summary>A date as a script holds it: milliseconds since 1970 in UTC, or NaN when it is no date.</summary>
internal sealed class JsDateValue(double time)
{
    /// <summary>The time, for a script that uses it.</summary>
    public double Time
    {
        get => IsVague ? throw new JsRefuseException("the time of a date read without its year, month or day") : Raw;
        set => Raw = value;
    }

    /// <summary>The time as it stands, for the library's own copies and comparisons.</summary>
    public double Raw { get; private set; } = time;

    /// <summary>Whether <c>util.scand</c> read it by a pattern that leaves out its year, month or day.</summary>
    public bool IsVague { get; init; }

    public JsDateValue Copy(bool kept = false) => new(Raw) { IsVague = IsVague, Kept = kept };

    /// <inheritdoc cref="JsScope.Kept"/>
    public bool Kept { get; set; }
}

/// <summary>The calendar arithmetic of ECMAScript 5.1, 15.9.1. All of it is on milliseconds, in one time zone.</summary>
internal static class JsCalendar
{
    public const double Day = 86_400_000;
    private const double Farthest = 8.64e15;

    /// <summary>A time as a script can hold it: whole, and NaN beyond 100 million days from 1970.</summary>
    public static double Clip(double time) => Math.Abs(time) <= Farthest ? Math.Truncate(time) + 0 : double.NaN;

    /// <param name="parts">Year, month from 0, day, hour, minute, second and millisecond. Each may be over or under its range.</param>
    public static double Make(ReadOnlySpan<double> parts)
    {
        foreach (var part in parts)
            if (!double.IsFinite(part)) return double.NaN;
        var year = Math.Truncate(parts[0]) + Math.Floor(Math.Truncate(parts[1]) / 12);
        if (Math.Abs(year) > 400_000) return double.NaN;
        var month = (int)Remainder(Math.Truncate(parts[1]), 12);
        return (DaysBefore((long)year, month) + Math.Truncate(parts[2]) - 1) * Day
            + Math.Truncate(parts[3]) * 3_600_000 + Math.Truncate(parts[4]) * 60_000 + Math.Truncate(parts[5]) * 1000 + Math.Truncate(parts[6]);
    }

    /// <summary>The parts <see cref="Make"/> takes, and the day of the week from Sunday, 0.</summary>
    public static (double[] Parts, int WeekDay) Split(double time)
    {
        var day = Math.Floor(time / Day);
        var left = (long)(time - day * Day);
        var (year, month, date) = Civil((long)day);
        return ([year, month, date, left / 3_600_000, left / 60_000 % 60, left / 1000 % 60, left % 1000], (int)Remainder(day + 4, 7));
    }

    private static double Remainder(double a, double b) => a - Math.Floor(a / b) * b;

    /// <summary>Days from 1970 to the first of a month. The year starts in March here, so that a leap day comes last.</summary>
    private static long DaysBefore(long year, int month)
    {
        if (month < 2) year--;
        var era = Math.DivRem(year, 400, out var yearOfEra);
        if (yearOfEra < 0) (era, yearOfEra) = (era - 1, yearOfEra + 400);
        var dayOfYear = (153 * ((month + 10) % 12) + 2) / 5;
        return era * 146_097 + yearOfEra * 365 + yearOfEra / 4 - yearOfEra / 100 + dayOfYear - 719_468;
    }

    private static (long Year, int Month, int Day) Civil(long day)
    {
        day += 719_468;
        var era = Math.DivRem(day, 146_097, out var dayOfEra);
        if (dayOfEra < 0) (era, dayOfEra) = (era - 1, dayOfEra + 146_097);
        var yearOfEra = (dayOfEra - dayOfEra / 1460 + dayOfEra / 36_524 - dayOfEra / 146_096) / 365;
        var dayOfYear = dayOfEra - (365 * yearOfEra + yearOfEra / 4 - yearOfEra / 100);
        var fromMarch = (5 * dayOfYear + 2) / 153;
        var month = (int)((fromMarch + 2) % 12);
        return (yearOfEra + era * 400 + (month < 2 ? 1 : 0), month, (int)(dayOfYear - (153 * fromMarch + 2) / 5) + 1);
    }

    /// <summary>What the zone adds to UTC at a time in UTC, in milliseconds.</summary>
    public static double Offset(TimeZoneInfo zone, double time)
    {
        // .NET knows the years 1 to 9999. The calendar, weekdays included, repeats every 400 years.
        const double era = 146_097 * Day;
        while (time < -6e13) time += era;
        while (time > 2.4e14) time -= era;
        return zone.GetUtcOffset(DateTime.UnixEpoch.AddMilliseconds(time)).TotalMilliseconds;
    }

    /// <summary>
    /// A local time in UTC. One that comes twice, when clocks go back, is the first; one that is left out, when they
    /// go forward, is counted as if they had not yet.
    /// </summary>
    public static double ToUtc(TimeZoneInfo zone, double local)
    {
        if (!(Math.Abs(local) <= Farthest + Day)) return double.NaN;
        var before = Offset(zone, local - Day);
        var after = Offset(zone, local + Day);
        return Offset(zone, local - before) != before && Offset(zone, local - after) == after ? local - after : local - before;
    }
}
