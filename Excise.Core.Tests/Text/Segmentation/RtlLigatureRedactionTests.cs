using System.Linq;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Redaction;
using Excise.Core.Tests.Content;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Text.Segmentation;

/// <summary>
/// #2607: one Arabic glyph can stand for two letters, the lam-alef. Text drawn from left to
/// right was turned round one character at a time to find its operator, which swapped the two,
/// so the operator was never found and the word stayed in the file, with a warning.
/// </summary>
public class RtlLigatureRedactionTests
{
    // A = seen, B = the lam-alef glyph, C = meem, D = beh. "سلام" is A B C.
    private const string Word = "سلام";

    private static byte[] Page(string drawn)
    {
        const string map = "/CIDInit /ProcSet findresource begin 12 dict begin begincmap /CMapName /T def /CMapType 2 def "
            + "1 begincodespacerange <00> <FF> endcodespacerange 5 beginbfchar "
            + "<20> <0020> <41> <0633> <42> <06440627> <43> <0645> <44> <0628> endbfchar endcmap end end";
        return ContentStreamFixture.Build(
            $"BT /F1 24 Tf 100 700 Td {drawn} ET",
            fontObject: "5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /ToUnicode 6 0 R >>\nendobj\n",
            extraObjects: $"6 0 obj\n<< /Length {map.Length} >>\nstream\n{map}\nendstream\nendobj\n");
    }

    [Theory]
    [InlineData("(D CBA) Tj")]
    [InlineData("[(D C) 5 (B) -3 (A)] TJ")]
    public void AWordWithALigature_DrawnLeftToRight_IsRemoved(string drawn)
    {
        using var doc = PdfDocument.Open(Page(drawn));
        doc.GetPage(1).Text.Should().Be(Word + " ب", "control: the word is read in its logical order");

        var report = doc.RedactText(Word, RedactionOptions.Default);

        report.VerifiedRemovals.Should().Be(1);
        report.Survived.Should().Be(0);
        var saved = doc.SaveToBytes();
        var content = SavedPdfLeakScanner.AllCarriersText(saved);
        content.Should().NotContain("CBA").And.NotContain("(B)", "the ligature is part of the word");
        using var reopened = PdfDocument.Open(saved);
        reopened.GetPage(1).Text.Trim().Should().Be("ب", "the other word stays");
    }

    [Fact]
    public void AWordWithALigature_DrawnRightToLeft_IsStillRemoved()
    {
        using var doc = PdfDocument.Open(Page("(A) Tj 1 0 0 1 80 700 Tm (B) Tj 1 0 0 1 60 700 Tm (C) Tj"));

        doc.RedactText(Word, RedactionOptions.Default).VerifiedRemovals.Should().Be(1);

        doc.GetPage(1).Text.Trim().Should().BeEmpty();
        SavedPdfLeakScanner.AllCarriersText(doc.SaveToBytes())
            .Should().NotContain("(A)").And.NotContain("(B)").And.NotContain("(C)");
    }
}
