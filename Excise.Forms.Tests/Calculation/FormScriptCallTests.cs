using AwesomeAssertions;
using Excise.Forms.Calculation;
using Xunit;

namespace Excise.Forms.Tests.Calculation;

/// <summary>#2369: a script is recognised only when the whole of it is one call with literal arguments.</summary>
public sealed class FormScriptCallTests
{
    [Fact]
    public void ReadsTheCallsAcrobatWrites()
    {
        var number = FormScriptCall.TryParse("AFNumber_Format(2, 0, -1, 0, \"\\u20ac \", true);")!;
        number.Function.Should().Be("AFNumber_Format");
        number.Arguments.Should().Equal(2.0, 0.0, -1.0, 0.0, "€ ", true);

        var sum = FormScriptCall.TryParse("/* total */ AFSimple_Calculate(\"SUM\", new Array (\"a.b\", 'c')) // done")!;
        sum.Arguments[1].Should().BeEquivalentTo(new[] { "a.b", "c" });
        FormScriptCall.TryParse("AFSimple_Calculate(\"SUM\", [\"a\"])")!.Arguments[1].Should().BeEquivalentTo(new[] { "a" });
    }

    [Theory]
    [InlineData("AFNumber_Format(2, 0, 0, 0, \"\", true); app.alert(1);")]
    [InlineData("AFNumber_Format(2, 0, 0, 0, \"\", true) || 1")]
    [InlineData("event.value = AFMakeNumber(getField(\"a\").value)")]
    [InlineData("AFNumber_Format(n, 0, 0, 0, \"\", true);")]
    [InlineData("AFSimple_Calculate(\"SUM\", new Array(getField(\"a\")));")]
    [InlineData("AFDate_FormatEx(\"m/d\" + x);")]
    [InlineData("AFDate_FormatEx(\"m/d);")]
    [InlineData("AFDate_FormatEx(\"m/d\"")]
    [InlineData("/* AFDate_FormatEx(\"m/d\");")]
    [InlineData("AFDate_FormatEx")]
    [InlineData("AFDate_FormatEx(\"\\u12\");")]
    public void RefusesAnythingElse(string script) => FormScriptCall.TryParse(script).Should().BeNull();

    [Theory]
    [InlineData("event.value = AFMakeNumber(this.getField('a').value) * .5 + 1", true)]
    [InlineData("event.value = AFMakeNumber(getField(\"a\").value) - -(2 / 4);", true)]
    [InlineData("event.value = AFMakeNumber(getField(\"a\").value); app.alert(1);", false)]
    [InlineData("event.value = getField(\"a\").value + 1", false)] // joins text in a script
    [InlineData("event.value = AFMakeNumber(getField(\"a\").value) + 010", false)] // octal in a script
    [InlineData("event.value = AFMakeNumber(getField(\"a\").value) + 1e3", false)]
    [InlineData("event.value = AFMakeNumber(getField(\"a\").value)--1", false)]
    [InlineData("event.value = AFMakeNumber(getField(\"a\").value) ** 2", false)]
    [InlineData("event.value = AFMakeNumber(getField(\"a\").value) % 2", false)]
    [InlineData("event.value = AFMakeNumber(getField(\"a\" + 1).value)", false)]
    [InlineData("event.value = (AFMakeNumber(getField(\"a\").value)", false)]
    [InlineData("event.value == AFMakeNumber(getField(\"a\").value)", false)]
    [InlineData("event.target = AFMakeNumber(getField(\"a\").value)", false)]
    [InlineData("event.value = 5", false)]
    public void AFormulaIsArithmeticOverFieldsAndNothingElse(string script, bool read) =>
        (FieldFormula.TryParse(script) != null).Should().Be(read);

    [Fact]
    public void NestingWithoutEndIsRefused() =>
        FieldFormula.TryParse("event.value = " + new string('(', 30_000)).Should().BeNull();

    [Theory]
    [InlineData("", true)]
    [InlineData("  // nothing\n/* here */ ", true)]
    [InlineData(";", false)]
    [InlineData("/* open", false)]
    public void KnowsAScriptWithNoCode(string script, bool empty) => FormScriptCall.IsEmpty(script).Should().Be(empty);
}
