using System;
using AwesomeAssertions;
using Excise.Forms.Calculation;
using Xunit;

namespace Excise.Forms.Tests.Calculation;

/// <summary>
/// #2369: what a typed text stores and shows. The shown texts of <see cref="ShowsWhatPdfJsShows"/> are the output of
/// pdf.js 6.5.438 (its scripting sandbox, given the same call and the same typed text), not excise's own.
/// </summary>
public sealed class FormFieldFormatTests
{
    private static FormFieldFormat Format(string script) => FormFieldFormat.Create(FormScriptCall.TryParse(script)!)!;

    private static string? Shown(string script, string typed) =>
        Format(script).Accept(typed) is { } stored ? Format(script).Display(stored)?.Text : null;

    [Theory]
    [InlineData("AFNumber_Format(2, 0, 0, 0, \"$\", true);", "-1234.565", "-$1,234.57")]
    [InlineData("AFNumber_Format(2, 0, 0, 0, \"$\", true);", "999.995", "$1,000.00")]
    [InlineData("AFNumber_Format(2, 0, 0, 0, \"$\", true);", "1.005", "$1.00")]
    [InlineData("AFNumber_Format(2, 0, 0, 0, \"$\", true);", "-0.004", "-$0.00")]
    [InlineData("AFNumber_Format(2, 0, 2, 0, \"$\", true);", "-1234.565", "($1,234.57)")]
    [InlineData("AFNumber_Format(2, 2, 0, 0, \" \\u20ac\", false);", "1234,5", "1.234,50 €")]
    [InlineData("AFNumber_Format(0, 0, 0, 0, \"\", true);", "1234.5", "1,235")]
    [InlineData("AFNumber_Format(0, 0, 0, 0, \"\", true);", "2.5", "3")]
    [InlineData("AFNumber_Format(3, 1, 0, 0, \"\", true);", "1234567.891", "1234567.891")]
    [InlineData("AFNumber_Format(2, 4, 0, 0, \"\", true);", "1234567", "1'234'567.00")]
    [InlineData("AFNumber_Format(2, 0, 0, 0, \"\", true);", "1000000000000", "1,000,000,000,000.00")]
    [InlineData("AFPercent_Format(2, 0);", "0.0725", "7.25%")]
    [InlineData("AFPercent_Format(2, 0);", "5", "500.00%")]
    [InlineData("AFDate_FormatEx(\"mm/dd/yyyy\");", "3/5/24", "03/05/2024")]
    [InlineData("AFDate_FormatEx(\"mm/dd/yyyy\");", "March 5, 2024", "03/05/2024")]
    [InlineData("AFDate_FormatEx(\"mm/dd/yyyy\");", "2024-03-05", "03/05/2024")]
    [InlineData("AFDate_FormatEx(\"dd-mmm-yy\");", "5-3-24", "05-Mar-24")]
    [InlineData("AFDate_FormatEx(\"dd.mm.yyyy\");", "3/15/2024", "15.03.2024")]
    [InlineData("AFDate_FormatEx(\"dddd, mmmm d, yyyy\");", "3/5/2024", "Tuesday, March 5, 2024")]
    [InlineData("AFDate_FormatEx(\"m/d/yy\");", "1/1/49", "1/1/49")]
    [InlineData("AFTime_Format(0);", "14:30", "14:30")]
    [InlineData("AFTime_Format(1);", "2:30 pm", "2:30 pm")]
    [InlineData("AFSpecial_Format(1);", "123456789", "12345-6789")]
    [InlineData("AFSpecial_Format(2);", "5551234567", "(555) 123-4567")]
    [InlineData("AFSpecial_Format(2);", "555-1234", "555-1234")]
    [InlineData("AFSpecial_Format(3);", "123456789", "123-45-6789")]
    public void ShowsWhatPdfJsShows(string script, string typed, string shown) => Shown(script, typed).Should().Be(shown);

    /// <summary>pdf.js clears a field for these typed amounts, though each can only mean one number.</summary>
    [Theory]
    [InlineData("AFNumber_Format(2, 0, 0, 0, \"$\", true);", "$1,234.50", "1234.50")]
    [InlineData("AFNumber_Format(2, 0, 0, 0, \"$\", true);", "(5.00)", "-5.00")]
    [InlineData("AFNumber_Format(2, 0, 0, 0, \"$\", true);", "0012.5", "12.5")]
    [InlineData("AFNumber_Format(2, 2, 0, 0, \" \\u20ac\", false);", "1.234,50 €", "1234.50")]
    [InlineData("AFNumber_Format(2, 2, 0, 0, \"\", true);", "1234.5", "1234.5")]
    [InlineData("AFNumber_Format(2, 2, 0, 0, \"\", true);", "0.005", "0.005")]
    [InlineData("AFPercent_Format(2, 0);", "7.25%", "0.0725")]
    [InlineData("AFPercent_Format(2, 0);", "-150 %", "-1.5")]
    [InlineData("AFSpecial_KeystrokeEx(\"999-9999\");", "1234567", "123-4567")]
    public void StoresPlainValues(string script, string typed, string stored) => Format(script).Accept(typed).Should().Be(stored);

    [Theory]
    [InlineData("AFNumber_Format(2, 0, 0, 0, \"$\", true);", "abc")]
    [InlineData("AFNumber_Format(2, 0, 0, 0, \"$\", true);", "12,50")]
    [InlineData("AFNumber_Format(2, 0, 0, 0, \"$\", true);", "1.2.3")]
    [InlineData("AFNumber_Format(2, 0, 0, 0, \"$\", true);", "$")]
    [InlineData("AFDate_FormatEx(\"m/d/yyyy\");", "2/30/2024")]
    [InlineData("AFDate_FormatEx(\"m/d/yyyy\");", "hello")]
    [InlineData("AFDate_FormatEx(\"m/d/yyyy\");", "March 2024 or so")]
    [InlineData("AFDate_FormatEx(\"m/d/yyyy\");", "March")]
    [InlineData("AFTime_Format(0);", "25:00")]
    [InlineData("AFTime_Format(0);", "3/5/24")]
    [InlineData("AFSpecial_Format(0);", "1234")]
    [InlineData("AFSpecial_Format(3);", "123-45-678")]
    [InlineData("AFSpecial_KeystrokeEx(\"AA99\");", "a112")]
    public void RefusesWhatDoesNotFit(string script, string typed) => Format(script).Accept(typed).Should().BeNull();

    /// <summary>A month by name is that month, wherever it stands; pdf.js reads "5-Mar-24" in an m/d/yy field as May 24.</summary>
    [Theory]
    [InlineData("m/d/yy", "5-Mar-24", "3/5/24")]
    [InlineData("mmm-yy", "3/5/2024", "Mar-24")]
    [InlineData("mmm-yy", "March 5, 2024", "Mar-24")]
    [InlineData("m/d/yy HH:MM", "3/5/24 2:30 pm", "3/5/24 14:30")]
    [InlineData("HH:MM", "12:05 am", "00:05")]
    [InlineData("d \\d\\e mmmm", "5/3", "5 de March")]
    public void ReadsDatesAsPeopleWriteThem(string mask, string typed, string stored) =>
        Format($"AFDate_FormatEx(\"{mask.Replace("\\", "\\\\", StringComparison.Ordinal)}\");").Accept(typed).Should().Be(stored);

    [Fact]
    public void ADateWithoutAYearIsThisYears() =>
        Shown("AFDate_FormatEx(\"m/d/yyyy\");", "3/5").Should().Be($"3/5/{DateTime.Today.Year}");

    [Theory]
    [InlineData(0, "-1.00", false)]
    [InlineData(1, "1.00", true)]
    [InlineData(2, "(1.00)", false)]
    [InlineData(3, "(1.00)", true)]
    public void ANegativeNumberIsNeverShownLikeAPositiveOne(int style, string text, bool red)
    {
        var format = Format($"AFNumber_Format(2, 0, {style}, 0, \"\", true);");
        format.Display("-1").Should().Be(new FormattedValue(text, red));
        format.Display("1").Should().Be(new FormattedValue("1.00"));
    }

    /// <summary>The value is edited with the mark it is typed with, so 1.234 stored is not 1234 after an edit.</summary>
    [Fact]
    public void EditsACommaNumberWithAComma()
    {
        var format = Format("AFNumber_Format(3, 2, 0, 0, \"\", true);");
        format.Edit("1.234").Should().Be("1,234");
        format.Accept(format.Edit("1.234")).Should().Be("1.234");
    }

    [Theory]
    [InlineData("AFNumber_Format(2, 0);")]
    [InlineData("AFNumber_Format(-1, 0, 0, 0, \"\", true);")]
    [InlineData("AFNumber_Format(1000, 0, 0, 0, \"\", true);")]
    [InlineData("AFSpecial_Format(9);")]
    [InlineData("AFDate_Format(99);")]
    [InlineData("MyFormat(1);")]
    public void AnUnknownCallIsNoFormat(string script) => FormFieldFormat.Create(FormScriptCall.TryParse(script)!).Should().BeNull();

    [Theory]
    [InlineData("302,80", 302.8)]
    [InlineData("1,234.50", 1234.5)]
    [InlineData("12abc", 12.0)]
    [InlineData(" .5", 0.5)]
    [InlineData("$5", null)]
    [InlineData("Off", null)]
    [InlineData("", null)]
    public void ReadsANumberFromAValue(string value, double? number) => FormNumbers.Read(value).Should().Be(number);

    [Theory]
    [InlineData(1e15, "1000000000000000")]
    [InlineData(-1.5e16, "-15000000000000000")]
    [InlineData(0.000001, "0.000001")]
    [InlineData(-0.0, "0")]
    [InlineData(0.3, "0.3")]
    public void WritesACalculatedNumberPlainly(double value, string text) => FormNumbers.ToText(value).Should().Be(text);
}
