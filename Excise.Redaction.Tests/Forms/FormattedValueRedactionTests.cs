using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Redaction;
using Excise.TestSupport;
using Xunit;
using F = Excise.TestSupport.FormScriptFixtures;

namespace Excise.Core.Tests.Forms;

/// <summary>
/// #2369: a formatted field stores one text and shows another. Redacting what the page shows must take the
/// stored value too: "(202) 555-0143" cut from the page while <c>/V</c> keeps 2025550143 is a leak that no
/// search for the redacted term finds.
/// </summary>
public class FormattedValueRedactionTests
{
    [Theory]
    [InlineData("(202) 555-0143", "2025550143", "555-0143")]
    [InlineData("555-0143", "2025550143", "0143")]
    [InlineData("$1,234.50", "1234.5", "1,234")]
    [InlineData("03/15/2024", "3/15/2024", "15/2024")]
    [InlineData("custom shown", "8675309", "shown")]
    public void RedactingTheShownText_RemovesTheStoredValue(string term, string stored, string shownPart)
    {
        using var document = PdfDocument.Open(Filled());
        var result = document.RedactText(term, RedactionOptions.Default);
        var saved = document.SaveToBytes();

        SavedPdfLeakScanner.FindTerm(saved, stored).Should().BeEmpty();
        SavedPdfLeakScanner.FindTerm(saved, term).Should().BeEmpty();
        MutoolTextOracle.ExtractAllPages(saved).Should().NotContain(shownPart).And.Contain("Keep me");
        result.Removals.Should().Contain(r => r.Feature == "stored value of a redacted form field");
        using var reopened = PdfDocument.Open(saved);
        reopened.GetAcroForm()!.FindField("Note")!.Value.Should().Be("Keep me", "only the field that showed the term loses its value");
        reopened.GetAcroForm()!.FindField("Qty1")!.Value.Should().Be("3");
    }

    /// <summary>The first redaction removes the form's scripts; the second must still know the value was formatted.</summary>
    [Fact]
    public void AFileAlreadyRedactedOnce_LosesTheStoredValueToo()
    {
        using var first = PdfDocument.Open(Filled());
        first.RedactText("Keep me", RedactionOptions.Default);
        using var second = PdfDocument.Open(first.SaveToBytes());
        second.RedactText("(202) 555-0143", RedactionOptions.Default);
        SavedPdfLeakScanner.FindTerm(second.SaveToBytes(), "2025550143").Should().BeEmpty();
    }

    [Fact]
    public void ATermTheValueDoesNotRestate_KeepsTheValue()
    {
        using var document = PdfDocument.Open(Filled());
        document.RedactText("$", RedactionOptions.Default);
        document.GetAcroForm()!.FindField("Price1")!.Value.Should().Be("1234.5");
    }

    private static byte[] Filled()
    {
        // The last field's format is a script excise does not run; its appearance is what Acrobat drew.
        using var document = PdfDocument.Open(F.Build([.. F.ExpenseReport, new("Custom", Value: "custom shown", Format: "event.value = 'custom shown';")]));
        var form = document.GetAcroForm()!;
        form.FindField("Phone")!.Fill("2025550143");
        form.FindField("Date")!.Fill("3/15/2024");
        form.FindField("Date")!.SetValue("3/15/2024");
        form.FindField("Qty1")!.Fill("3");
        form.FindField("Price1")!.Fill("1234.5");
        form.FindField("Note")!.Fill("Keep me");
        var custom = form.FindField("Custom")!;
        custom.SetValue("custom shown");
        custom.RawDictionary.SetString("V", "8675309");
        return document.SaveToBytes();
    }
}
