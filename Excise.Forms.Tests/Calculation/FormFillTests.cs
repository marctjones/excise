using System;
using System.IO;
using System.Linq;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Forms.Calculation;
using Excise.TestSupport;
using Xunit;
using F = Excise.TestSupport.FormScriptFixtures;

namespace Excise.Forms.Tests.Calculation;

/// <summary>
/// #2369: filling a form with <see cref="PdfFieldFilling.Fill"/>. Expected totals are the output of pdf.js 6.5.438 for the
/// same file and the same typed values.
/// </summary>
public sealed class FormFillTests
{
    private static PdfField Field(PdfDocument document, string name) => document.GetAcroForm()!.FindField(name)!;

    private static void Fill(PdfDocument document, params (string Name, string Value)[] values)
    {
        foreach (var (name, value) in values)
            Field(document, name).Fill(value);
    }

    [Fact]
    public void ExpenseReport_CalculatesInOrder_AndSurvivesASave()
    {
        using var document = PdfDocument.Open(F.Build(F.ExpenseReport));
        Fill(document, ("Qty1", "3"), ("Price1", "$1,019.99"), ("Qty2", "2"), ("Price2", "0.1"), ("Rate", "7.25%"),
            ("Date", "3/5/24"), ("Phone", "5551234567"));

        using var reopened = PdfDocument.Open(document.SaveToBytes());
        Field(reopened, "Amount1").Value.Should().Be("3059.97");
        Field(reopened, "Subtotal").Value.Should().Be("3060.17");
        Field(reopened, "Tax").Value.Should().Be("221.862325");
        Field(reopened, "Total").Value.Should().Be("3282.032325");
        Field(reopened, "Total").DisplayText.Should().Be("$3,282.03");
        Field(reopened, "Date").Value.Should().Be("03/05/2024");
        Field(reopened, "Phone").DisplayText.Should().Be("(555) 123-4567");
    }

    [Fact]
    public void Timesheet_CalculatesOverAGroup_CountingBlanksAsZero()
    {
        using var document = PdfDocument.Open(F.Build(F.Timesheet));
        Fill(document, ("Hours.Mon", "7.5"), ("Hours.Tue", "8.25"));
        new[] { "Sum", "Average", "Least", "Most" }.Select(n => Field(document, n).Value)
            .Should().Equal("15.75", "5.25", "0", "8.25");
    }

    public static TheoryData<string, string[], string[]> RealForms() => new()
    {
        { "issue15092.pdf", ["value1=10.25", "value2=20.5", "value3=-3"], ["total=30.75", "overall=27.75"] },
        { "issue18536.pdf", ["Text1=12", "Text2=2.5", "Text4=3", "Text5=0.1"], ["Text3=30", "Text6=0.3", "Text8=47.9"] },
        { "issue18561.pdf", ["Text1=5", "Text2=7"], ["Text4=700"] },
        { "issue15096.pdf", ["value1=4", "value2=5"], ["total=9"] },
        // Luxembourg's income-tax form 160F. The first total is 1235 = 1234,56 + 0,44.
        { "160F-2019.pdf", ["N.CASS=1000.55", "N.CASSNONDED=165.5", "N.REM1=1234,56", "N.REM2=0,44"],
            ["T.TOTREM=1235", "T.COTDED=835.05", "T.21=399.95"] },
        // Two fields in simplified field notation (#2538): "Text4 * Text5 / 100" and "Text4 + Text6".
        { "bug1918115.pdf", ["Text4=19,99", "Text5=7,5"], ["Text6=1.49925", "Text7=21.48925"] },
    };

    [Theory]
    [MemberData(nameof(RealForms))]
    public void RealForms_CalculateWhatPdfJsCalculates(string file, string[] typed, string[] expected)
    {
        var path = TestRepoLayout.FindFile("test-pdfs", "pdfjs", file);
        Assert.SkipUnless(path != null, TestRepoLayout.AbsenceReason("pdf.js form", $"test-pdfs/pdfjs/{file}"));
        using var document = PdfDocument.Open(File.ReadAllBytes(path!));
        Fill(document, typed.Select(t => t.Split('=')).Select(p => (p[0], p[1])).ToArray());
        expected.Select(e => e.Split('=')[0]).Select(n => $"{n}={Field(document, n).Value}").Should().Equal(expected);
    }

    [Theory]
    [InlineData("Price1", "abc", "a number")]
    [InlineData("Date", "2/30/2024", "mm/dd/yyyy")]
    [InlineData("Phone", "123", "phone number")]
    [InlineData("Rate", "30%", "between 0 and 0.25")]
    public void TextThatDoesNotFitIsRefused_AndChangesNothing(string name, string typed, string says)
    {
        using var document = PdfDocument.Open(F.Build(F.ExpenseReport));
        var values = () => document.GetAcroForm()!.Fields.Select(f => f.Value).ToList();
        var before = values();
        var fill = () => Field(document, name).Fill(typed);
        fill.Should().Throw<ArgumentException>().Which.Message.Should().Contain(says);
        values().Should().Equal(before);
    }

    [Fact]
    public void AFillListsEveryTotalItChanged()
    {
        using var document = PdfDocument.Open(F.Build(F.ExpenseReport));
        Fill(document, ("Qty1", "3"));
        var price = Field(document, "Price1");
        price.Fill("10");
        price.LinkedChanges.Select(c => c.Field.FullName).Should().Equal("Amount1", "Subtotal", "Total");
        var changes = price.LinkedChanges;
        price.SetValue(null);
        price.LinkedChanges.Should().BeEmpty();
        Field(document, "Total").Value.Should().Be("30", "SetValue stores one field and calculates none");
        changes.Select(c => c.OldValue).Should().Equal("0", "0", "0");
    }

    [Fact]
    public void ATotalOutOfItsRangeIsReportedAndKept()
    {
        using var document = PdfDocument.Open(F.Build(
            new F.Field("A"),
            new F.Field("Total", Validate: "AFRange_Validate(false, 0, true, 100);", Calculate: "AFSimple_Calculate(\"SUM\", new Array(\"A\"));")));
        var a = Field(document, "A");
        a.Fill("99");
        a.CalculationProblems.Should().BeEmpty();
        a.Fill("101");
        Field(document, "Total").Value.Should().Be("99");
        a.CalculationProblems.Should().ContainSingle().Which.Should().Contain("Total").And.Contain("100 or less");
    }

    [Fact]
    public void AScriptThatIsNotAStandardCallIsNeverRun()
    {
        const string custom = "event.value = 1; AFSimple_Calculate(\"SUM\", new Array(\"A\"));";
        using var document = PdfDocument.Open(F.Build(
            new F.Field("A", Format: "event.value = 'formatted';", Keystroke: "// nothing"),
            new F.Field("Total", Calculate: custom, Value: "5")));
        Fill(document, ("A", "2"));
        Field(document, "Total").Value.Should().Be("5");
        Field(document, "A").DisplayText.Should().Be("2");
        Field(document, "A").Scripts.NotRun.Should().Be("F", "a script of comments asks for nothing");
        Field(document, "Total").Scripts.NotRun.Should().Be("C");
    }

    private static string Make(string name) => $"AFMakeNumber(getField(\"{name}\").value)";

    /// <summary>#2538: what Acrobat stores for a total written in simplified field notation. Expected values are pdf.js's.</summary>
    [Fact]
    public void SimplifiedFieldNotation_IsCalculatedAsArithmetic()
    {
        string[] formulas =
        [
            $"({Make("A")}+{Make("B")})*0.08-{Make("C")}", $"{Make("A")}/{Make("B")}", $"{Make("A")}+{Make("B")}",
            $"-{Make("A")}*-2", $"{Make("A")}/3-{Make("C")}/3/2",
        ];
        using var document = PdfDocument.Open(F.Build(
        [
            new F.Field("A"), new F.Field("B"), new F.Field("C"),
            .. formulas.Select((formula, i) => new F.Field($"T{i + 1}", Calculate: $"/** BVCALC x EVCALC **/event.value={formula};")),
        ]));
        var totals = () => Enumerable.Range(1, 5).Select(i => Field(document, $"T{i}").Value ?? "").ToArray();
        Fill(document, ("A", "0.1"));
        totals().Should().Equal("0.008", "", "0.1", "0.2", "0.0333333333333333");
        Fill(document, ("B", "0.2"));
        totals()[2].Should().Be("0.3");
        Fill(document, ("C", "5"), ("A", "7"));
        totals().Should().Equal("-4.424", "35", "7.2", "14", "1.5");
        Fill(document, ("B", ""));
        totals()[1].Should().BeEmpty("a division by a blank field has no result, and the old one no longer holds");
    }

    [Fact]
    public void AFormulaOverAFieldTheFormLacks_IsReported_AndChangesNothing()
    {
        using var document = PdfDocument.Open(F.Build(
            new F.Field("A"), new F.Field("Total", Calculate: $"event.value={Make("A")}+{Make("Gone")}", Value: "5")));
        FormFieldScripts.FindNotRun(document).Calculated.Select(f => f.FullName).Should().Equal("Total");
        Fill(document, ("A", "2"));
        Field(document, "Total").Value.Should().Be("5");
    }

    /// <summary>A form can name a field in its own total. One pass over /CO, as every reader makes, always ends.</summary>
    [Fact]
    public void ACircularCalculationEnds()
    {
        using var document = PdfDocument.Open(F.Build(
            new F.Field("A"),
            new F.Field("B", Calculate: "AFSimple_Calculate(\"SUM\", new Array(\"A\", \"C\"));"),
            new F.Field("C", Calculate: "AFSimple_Calculate(\"SUM\", new Array(\"A\", \"B\"));")));
        Fill(document, ("A", "1"));
        Field(document, "B").Value.Should().Be("1");
        Field(document, "C").Value.Should().Be("2");
    }

    [Fact]
    public void ClearingAFieldClearsItsShareOfTheTotal()
    {
        using var document = PdfDocument.Open(F.Build(F.ExpenseReport));
        Fill(document, ("Qty1", "3"), ("Price1", "10"), ("Price1", ""));
        Field(document, "Total").Value.Should().Be("0");
        Field(document, "Total").DisplayText.Should().Be("$0.00");
        Field(document, "Price1").DisplayText.Should().BeEmpty();
    }

    [Fact]
    public void FlatteningDrawsTheFormattedText()
    {
        using var document = PdfDocument.Open(F.Build(F.ExpenseReport));
        Fill(document, ("Qty1", "3"), ("Price1", "1000"));
        document.FlattenAcroForm();
        string.Concat(document.GetPage(1).Letters.Select(l => l.Value)).Should().Contain("$3,000.00");
    }
}
