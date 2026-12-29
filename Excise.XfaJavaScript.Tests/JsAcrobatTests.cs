using AwesomeAssertions;
using Excise.XfaJavaScript;
using Xunit;

namespace Excise.XfaJavaScript.Tests;

/// <summary>#2924: Acrobat's date functions, as far as Adobe's reference describes them, and <c>this</c> in a plain function.</summary>
public class JsAcrobatTests
{
    private static JsOutcome Run(string script) => JsEngine.Run(script, new Host());

    [Theory]
    [InlineData("yyyy/mm/dd", "2024/02/29", "2024-2-29 0:0")]
    [InlineData("yyyy/mm/dd", "2024/2/9", "2024-2-9 0:0")]
    [InlineData("mm/dd/yy", "4/11/76", "1976-4-11 0:0")]
    [InlineData("mm/dd/yyyy", "4/11/49", "2049-4-11 0:0")]
    [InlineData("yyyymmdd", "20240229", "2024-2-29 0:0")]
    [InlineData("dd.mm.yyyy HH:MM", "01.12.2024 23:59", "2024-12-1 23:59")]
    [InlineData("m/d/yyyy h:MM tt", "1/2/2024 12:05 AM", "2024-1-2 0:5")]
    [InlineData("m/d/yyyy h:MM t", "1/2/2024 3:05 p", "2024-1-2 15:5")]
    [InlineData("yyyy/mm/dd", "2023/02/29", "null")]
    [InlineData("yyyy/mm/dd", "2023/13/01", "null")]
    [InlineData("yyyy/mm/dd", "2023/00/01", "null")]
    [InlineData("yyyy/mm", "2023/13", "null")]
    [InlineData("yyyy/mm/dd", "", "null")]
    [InlineData("yyyy/mm/dd", "abc", "null")]
    public void Scand_ReadsADateByItsPattern(string pattern, string text, string expected) => Run($$"""
        var d = util.scand("{{pattern}}", "{{text}}");
        d == null ? "null" : d.getFullYear() + "-" + (d.getMonth() + 1) + "-" + d.getDate() + " " + d.getHours() + ":" + d.getMinutes()
        """).Value.Should().Be(expected);

    [Theory]
    [InlineData("""util.scand("yyyy/mm/dd", "2024-02-29")""")]
    [InlineData("""util.scand("yyyy/mm/dd", "2024/02/29 x")""")]
    [InlineData("""util.scand("yyyy/mm/dd", "024/02/29")""")]
    [InlineData("""util.scand("mmm d, yyyy", "Jan 1, 2024")""")]
    [InlineData("""util.scand("HH:MM", "10:30")""")]
    [InlineData("""util.scand("yyyy/mm", "2024/02").getTime()""")]
    [InlineData("""util.scand("yyyy/mm", "2024/02") > new Date()""")]
    [InlineData("""util.printd("mmmm", new Date())""")]
    [InlineData("""util.printd(2, new Date())""")]
    [InlineData("""util.printd("yyyy", "2024")""")]
    [InlineData("""util.printx("9", "1")""")]
    public void WhatTheReferenceLeavesOpen_EndsTheScript(string script) => Run(script).Status.Should().Be(JsStatus.Stopped);

    [Fact]
    public void AMonthWithoutADay_CanBeToldFromNone() => Run("""!util.scand("yyyy/mm", "2024/02")""").Value.Should().Be(false);

    [Theory]
    [InlineData("\"yyyy/mm/dd\"", "2024/03/05")]
    [InlineData("\"m-d-yy H:MM:ss\"", "3-5-24 14:07:09")]
    [InlineData("\"hh\"", "02")]
    [InlineData("\"\\\\d\\\\a\\\\y d\"", "day 5")]
    [InlineData("0", "D:20240305140709")]
    [InlineData("1", "2024.03.05 14:07:09")]
    public void Printd_WritesADateByItsPattern(string pattern, string expected) =>
        Run($"util.printd({pattern}, new Date(2024, 2, 5, 14, 7, 9))").Value.Should().Be(expected);

    [Fact]
    public void ThisInAPlainFunction_HoldsWhatTheScriptPutsInIt() => Run("""
        function DaysArray(n) { for (var i = 1; i <= n; i++) { this[i] = 31; if (i == 4 || i == 6 || i == 9 || i == 11) { this[i] = 30; } if (i == 2) { this[i] = 29; } } return this; }
        var days = DaysArray(12); days[1] + "/" + days[2] + "/" + days[4] + "/" + days[12]
        """).Value.Should().Be("31/29/30/31");

    [Fact]
    public void ANameThatThisWasGiven_IsAGlobalOne() => Run("function f() { this.mine = 5; } f(); mine + 1").Value.Should().Be(6d);

    [Theory]
    [InlineData("function f() { return this.other; } f()")]
    [InlineData("function f() { return 'other' in this; } f()")]
    [InlineData("function f() { for (var n in this) {} } f()")]
    public void ANameThatThisWasNotGiven_EndsTheScript(string script) => Run(script).Status.Should().Be(JsStatus.Stopped);

    [Fact]
    public void ALoopThatChangesThis_IsNotTakenForOneThatRepeats() =>
        Run("function next() { this.n = this.n + 1; return this.n; } function start() { this.n = 0; } start(); while (next() < 5000) {} next()")
            .Value.Should().Be(5001d);

    private sealed class Host : IJsHost
    {
        public object? This => null;

        public bool TryGetGlobal(string name, out object? value)
        {
            value = null;
            return false;
        }
    }
}
