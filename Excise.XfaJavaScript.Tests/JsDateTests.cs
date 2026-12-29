using System.Text.Json;
using AwesomeAssertions;
using Excise.XfaJavaScript;
using Xunit;

namespace Excise.XfaJavaScript.Tests;

/// <summary>#2878: dates give what Node gives in the same time zone, and read nothing but the clock and the zone.</summary>
public class JsDateTests
{
    private static readonly string[] Texts =
    [
        "2020-01-02", "2020-02-29", "2020", "2020-06", "2020-01-02T03:04Z", "2020-01-02T03:04:05.678Z", "2020-01-02T03:04:05.6-05:00", "2020-01-02T24:00:00Z",
        "2020-13-01", "2020-01-02T25:00Z", "+012020-01-02", "12/31/2020", "1/2/2020", "2/31/2020", "13/1/2020", "1/32/2020", "2020/12/31", "12/31/2020 13:45",
        "12/31/2020 1:45 PM", "12/31/2020 12:05:06 am", "December 31, 2020", "Dec 31, 2020", "31 December 2020", "31 dec 2020 08:09", "Thu Dec 31 2020",
        "Thu Dec 31 2020 10:00:00 GMT-0500", "Thu Dec 31 2020 10:00:00 GMT+0100 (Central European Standard Time)", "Thu, 31 Dec 2020 10:00:00 GMT", "  12/31/2020  ", "abc", "", "today",
    ];

    // Made in every way, and then read in every way: around clock changes, leap days, turns of the year and century, and the ends.
    private const string Report = """
        function pad(d) { return String(d).replace(/ \([^)]*\)$/, "") + "|" + d.toDateString() + "|" + d.toTimeString().replace(/ \([^)]*\)$/, "") + "|" + d.toUTCString(); }
        function show(d) { var t = d.getTime(); if (isNaN(t)) return "none|" + d + "|" + d.getDay() + "|" + d.getYear() + "|" + d.getTimezoneOffset() + "|" + d.toJSON() + "|" + d.getUTCHours();
            return [t, d.valueOf(), +d, d.getFullYear(), d.getMonth(), d.getDate(), d.getDay(), d.getHours(), d.getMinutes(), d.getSeconds(), d.getMilliseconds(), d.getYear(), d.getTimezoneOffset(),
                d.getUTCFullYear(), d.getUTCMonth(), d.getUTCDate(), d.getUTCDay(), d.getUTCHours(), d.getUTCMinutes(), d.getUTCSeconds(), d.getUTCMilliseconds(), d.toISOString(), d.toJSON(), pad(d)].join(","); }
        var out = [];
        for (var i = 0; i < texts.length; i++) out.push(texts[i] + " => " + show(new Date(texts[i])) + " " + Date.parse(texts[i]));
        var times = [0, -1, 1e12, 1234567890123.9, 8.64e15, 8.64e15 + 1, NaN, Infinity, 253402300800000, 951782400000, 4107542400000, 1583650799999, 1583650800000, 1604206800000, 1604210400000, 1604214000000, 1616893200000];
        if (old) times.push(-8.64e15, -62167219200000, -62198755200000, -2208988800000);
        for (i = 0; i < times.length; i++) out.push(times[i] + " => " + show(new Date(times[i])));
        var years = [1970, 1999, 2000, 2020, 2021, 2024, 2100];
        for (i = 0; i < years.length; i++) for (var m = -1; m < 14; m += 1) for (var day = 0; day < 33; day += 8) out.push(years[i] + "/" + m + "/" + day + " => " + show(new Date(years[i], m, day, day % 24, 30)));
        for (var h = 0; h < 5; h++) for (var n = 0; n < 60; n += 30) out.push(show(new Date(2020, 2, 8, h, n)) + show(new Date(2020, 10, 1, h, n)) + show(new Date(2021, 2, 28, h, n)) + show(new Date(2020, 9, 25, h, n)) + show(new Date(2021, 3, 4, h, n)) + show(new Date(2020, 9, 4, h, n)));
        out.push(show(new Date(99, 0)), show(new Date(old ? 0 : 70, 0, 1)), show(new Date(2020, 0, 1, 25, 61, 61, 1001)), show(new Date(2020, NaN)), show(new Date(2020.9, 1.9, 2.9)), show(new Date(null)), show(new Date(true)), show(new Date(undefined)), show(new Date("85", 1)));
        out.push(Date.UTC(2020, 1), Date.UTC(99, 11, 31, 23, 59, 59, 999), Date.UTC(2020, 1, 31), Date.UTC(NaN, 1));
        var sets = { setFullYear: [[2024], [2021, 1, 29], [NaN]], setMonth: [[1], [12, 31], [-1]], setDate: [[31], [0], [-5]], setHours: [[2], [2, 30], [26, 61, 61, 5], []], setMinutes: [[59], [61, 1, 2]], setSeconds: [[5], [70, 7]], setMilliseconds: [[1], [1001]],
            setUTCFullYear: [[1980, 5, 6]], setUTCMonth: [[7, 8]], setUTCDate: [[9]], setUTCHours: [[1, 2, 3, 4]], setUTCMinutes: [[1]], setUTCSeconds: [[2]], setUTCMilliseconds: [[3]], setTime: [[5], [1e20], []], setYear: [[99], [2005]] };
        var starts = [1583564400000, 1582934400000, 1604120400000, NaN];
        for (var s = 0; s < starts.length; s++) for (var name in sets) for (var a = 0; a < sets[name].length; a++) { var d = new Date(starts[s]), g = sets[name][a];
            var r = g.length == 0 ? d[name]() : g.length == 1 ? d[name](g[0]) : g.length == 2 ? d[name](g[0], g[1]) : g.length == 3 ? d[name](g[0], g[1], g[2]) : d[name](g[0], g[1], g[2], g[3]); out.push(name + g + " " + starts[s] + " => " + r + " " + show(d)); }
        var x = new Date(5), y = new Date(5), z = new Date(9);
        out.push([x == y, x === y, x < z, x >= y, z - x, x + 1 == String(x) + "1", x == String(x), typeof x, typeof Date, typeof Date(), typeof (x + 1), !x, x != null, new Date(x).getTime(), Math.max(x, z), x.hasOwn, isNaN(new Date("x"))].join());
        """;

    [Theory]
    [InlineData("America/Toronto")]
    [InlineData("Europe/Paris")]
    [InlineData("Australia/Lord_Howe")]
    [InlineData("Asia/Kolkata")]
    [InlineData("UTC")]
    public void Dates_AreThoseOfNode(string zone)
    {
        JsNodeOracle.Require();
        // .NET gives the offsets of the time before zones in whole minutes, so only UTC goes back that far.
        var script = $"var old = {(zone == "UTC" ? "true" : "false")}; var texts = {JsonSerializer.Serialize(Texts)}; {Report} out.join('\\n')";
        var theirs = JsonSerializer.Deserialize<string>(JsNodeOracle.EvalJson(
            $"(function () {{ process.env.TZ = '{zone}'; {script.Replace("out.join('\\n')", "return out.join('\\n')")} }})()"))!.Split('\n');

        var outcome = JsEngine.Run(script, limits: new JsLimits { Clock = new Clock(zone), TimeLimit = TimeSpan.FromSeconds(30) });
        outcome.Ran.Should().BeTrue(outcome.Reason);
        var ours = ((string)outcome.Value!).Split('\n');
        ours.Should().HaveSameCount(theirs);
        string.Join("\n", ours.Zip(theirs).Where(p => p.First != p.Second).Take(10)).Should().BeEmpty();
    }

    [Fact]
    public void TheClock_IsTheOneGiven()
    {
        var limits = new JsLimits { Clock = new Clock("America/Toronto") };
        // The check of a real form: is a date after today?
        JsEngine.Run("var d = new Date(); d.getFullYear() + '-' + (d.getMonth() + 1) + '-' + d.getDate()", limits: limits).Value.Should().Be("2026-12-28");
        JsEngine.Run("Date.now() == new Date().getTime()", limits: limits).Value.Should().Be(true);
        JsEngine.Run("Date()", limits: limits).Value.Should().Be("Mon Dec 28 2026 23:30:00 GMT-0500");
    }

    [Theory]
    [InlineData("new Date(0).toLocaleDateString()", "toLocaleDateString")]
    [InlineData("new Date(0).toLocaleTimeString()", "toLocaleTimeString")]
    [InlineData("new Date(0).toLocaleString()", "toLocaleString")]
    [InlineData("new Date('2020-01-02T03:04')", "2020-01-02T03:04")]
    [InlineData("new Date('1/2/20')", "1/2/20")]
    [InlineData("Date.parse('2020-1-2')", "2020-1-2")]
    [InlineData("Date.parse('31.12.2020')", "31.12.2020")]
    [InlineData("new Date(0).constructor", "constructor")]
    public void WhatDependsOnTheEngineOrTheComputer_EndsTheScript(string source, string named)
    {
        var outcome = JsEngine.Run($"try {{ {source}; }} catch (e) {{ }}");
        outcome.Status.Should().Be(JsStatus.Stopped);
        outcome.Reason.Should().Contain(named);
    }

    [Fact]
    public void ADayThatDoesNotExist_IsNoDate_AsTheStandardSays() =>
        JsEngine.Run("isNaN(Date.parse('2021-02-29')) && isNaN(Date.parse('2020-04-31'))").Value.Should().Be(true);

    [Fact]
    public void WaitingForTheClock_IsNotTakenForRepeating_AndEnds()
    {
        var limits = new JsLimits { Clock = new Clock("UTC", TimeSpan.FromMilliseconds(1)) };
        JsEngine.Run("var end = Date.now() + 5000; while (Date.now() < end) { } 'done'", limits: limits).Value.Should().Be("done");

        var forever = JsEngine.Run("while (true) { new Date(); }", limits: new JsLimits { MaxObjects = int.MaxValue });
        forever.Limit.Should().BeOneOf(JsLimit.Rounds, JsLimit.Time);
        JsEngine.Run("var d = new Date(5); while (true) { d.setTime(6); d.setTime(5); }").Limit.Should().Be(JsLimit.Repeats);
        JsEngine.Run("var d = new Date(0); while (d.getFullYear() < 1975) d.setDate(d.getDate() + 1); d.getTime() > 0").Value.Should().Be(true);
    }

    [Fact]
    public void ADateInALibrary_StaysForTheNextScript()
    {
        var clock = new Clock("UTC", TimeSpan.FromHours(1));
        var limits = new JsLimits { Clock = clock };
        var library = JsLibrary.Read("Dates", "var opened = new Date(); var day = new Date(0); var list = [new Date(0)];");
        object? Run(string source)
        {
            var outcome = JsEngine.Run(source, new Libraries(library), limits);
            return outcome.Ran ? outcome.Value : outcome.Reason;
        }
        var first = Run("Dates.opened.getTime()");
        Run("Dates.opened.getTime()").Should().Be(first, "it is when the form was opened, not when it is asked");
        Run("Dates.day.setTime(7); Dates.day.getTime()").Should().Be(7d);
        Run("Dates.day.getTime()").Should().Be(7d);
        Run("Dates.day.setTime(8); null.x").Should().BeOfType<string>();
        Run("Dates.day.getTime()").Should().Be(7d, "a script that fails leaves nothing");
    }

    private sealed class Libraries(JsLibrary library) : IJsHost
    {
        public object? This => null;

        public bool TryGetGlobal(string name, out object? value)
        {
            value = name == library.Name ? library : null;
            return value != null;
        }
    }

    private sealed class Clock(string zone, TimeSpan step = default) : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 29, 4, 30, 0, TimeSpan.Zero);

        public override TimeZoneInfo LocalTimeZone { get; } = TimeZoneInfo.FindSystemTimeZoneById(zone);

        public override DateTimeOffset GetUtcNow() => _now += step;
    }
}
