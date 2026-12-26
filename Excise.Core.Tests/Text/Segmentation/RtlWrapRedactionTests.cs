using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Redaction;
using Excise.Core.Tests.Content;
using Xunit;

namespace Excise.Core.Tests.Text.Segmentation;

/// <summary>
/// #2608: a line of Hebrew ends at its left and goes on at the right of the line below, and the
/// line model only knew lines that start again at the left. #2609: a short word drawn from left
/// to right was looked up as it stands, and found in another word.
/// </summary>
public class RtlWrapRedactionTests
{
    // A = alef, B = bet, C = gimel, D = dalet, E = he, X = a glyph the font lacks. Helvetica
    // widths at 20 pt: A, B, E and X 13.3, C and D 14.4, the space 5.6.
    private static byte[] Page(string content)
    {
        const string map = "/CIDInit /ProcSet findresource begin 12 dict begin begincmap /CMapName /T def /CMapType 2 def "
            + "1 begincodespacerange <00> <FF> endcodespacerange 9 beginbfchar <20> <0020> <2C> <002C> <2E> <002E> "
            + "<41> <05D0> <42> <05D1> <43> <05D2> <44> <05D3> <45> <05D4> <58> <FFFF> endbfchar endcmap end end";
        return ContentStreamFixture.Build(
            $"BT /F1 20 Tf {content} ET",
            fontObject: "5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /ToUnicode 6 0 R >>\nendobj\n",
            extraObjects: $"6 0 obj\n<< /Length {map.Length} >>\nstream\n{map}\nendstream\nendobj\n");
    }

    private static string RedactedText(byte[] pdf, string term, int expected)
    {
        using var doc = PdfDocument.Open(pdf);
        var report = doc.RedactText(term, RedactionOptions.Default);
        report.VerifiedRemovals.Should().Be(expected);
        report.Survived.Should().Be(0);
        using var saved = PdfDocument.Open(doc.SaveToBytes());
        return string.Join(" ", saved.GetPage(1).Text.Split((char[]?)null, System.StringSplitOptions.RemoveEmptyEntries));
    }

    // Two lines that end on the right at about x = 300, each drawn from left to right:
    // "אאא בבב" and then "גגג דדד". The phrase over the break is "בבב גגג".
    private const string TwoLines = "1 0 0 1 214 700 Tm (BBB AAA) Tj 1 0 0 1 208 676 Tm (DDD CCC) Tj";

    [Fact]
    public void APhraseOverTheLineBreak_IsRemoved_AndNothingElse()
    {
        RedactedText(Page(TwoLines), "בבב גגג", 1).Should().Be("אאא דדד");
    }

    [Fact]
    public void ABlankOfTheNextLineUnderTheLastWord_DoesNotWidenTheRemoval()
    {
        // The second line's text starts with a blank drawn at its left end, as Typst draws it.
        const string content = "1 0 0 1 214 700 Tm (BBB AAA) Tj 1 0 0 1 208 676 Tm ( ) Tj 1 0 0 1 208 676 Tm (DDD CCC) Tj";
        RedactedText(Page(content), "בבב גגג", 1).Should().Be("אאא דדד");
    }

    [Fact]
    public void AParagraphFartherDown_IsNotAWrap()
    {
        const string content = "1 0 0 1 214 700 Tm (BBB AAA) Tj 1 0 0 1 208 600 Tm (DDD CCC) Tj";
        using var doc = PdfDocument.Open(Page(content));
        doc.RedactText("בבב גגג", RedactionOptions.Default).VerifiedRemovals.Should().Be(0);
    }

    [Fact]
    public void AGlyphMappedToUFFFF_DoesNotCutTheLineInTwo()
    {
        // XeLaTeX maps the comma its font lacks to U+FFFF: "אאא", the mark, "בבב".
        const string content = "1 0 0 1 200 700 Tm (BBB XAAA) Tj";
        using var doc = PdfDocument.Open(Page(content));
        doc.GetPage(1).Text.Trim().Should().Be("אאא\uFFFF בבב");
    }

    [Fact]
    public void AWordThatReadsAsAnotherWordBackwards_IsTakenFromItsOwnPlace()
    {
        // The word "בא" is drawn "AB", and "אב" stands in the word above it.
        const string content = "1 0 0 1 200 700 Tm (EBAE) Tj 1 0 0 1 200 640 Tm (AB) Tj";
        RedactedText(Page(content), "בא", 1).Should().Be("האבה");
    }

    // #2611: LibreOffice draws the first word of a line, and its space, after the rest of the line.
    // The lines are "אאא בבב" and "גגג דדד", as in TwoLines.
    private const string FirstWordsDrawnLast =
        "1 0 0 1 214 700 Tm (BBB) Tj 1 0 0 1 259.6 700 Tm (AAA) Tj 1 0 0 1 254 700 Tm ( ) Tj "
        + "1 0 0 1 208 676 Tm (DDD) Tj 1 0 0 1 256.9 676 Tm (CCC) Tj 1 0 0 1 251.3 676 Tm ( ) Tj";

    [Fact]
    public void ALineWhoseFirstWordIsDrawnLast_ReadsInItsOrder()
    {
        using var doc = PdfDocument.Open(Page(FirstWordsDrawnLast));
        string.Join(" ", doc.GetPage(1).Text.Split((char[]?)null, System.StringSplitOptions.RemoveEmptyEntries))
            .Should().Be("אאא בבב גגג דדד");
    }

    [Fact]
    public void APhraseOverTheBreakOfSuchLines_IsRemoved_AndNothingElse()
    {
        RedactedText(Page(FirstWordsDrawnLast), "בבב גגג", 1).Should().Be("אאא דדד");
    }

    [Theory]
    [InlineData("(.BBB AAA CCC) Tj", "אאא בבב")]
    [InlineData("(.BBB AAA CCC) Tj", "גגג אאא")]
    [InlineData("(.CCC ,BBB AAA) Tj", "אאא בבב")]
    [InlineData("(.CCC ,BBB AAA) Tj", "אאא")]
    public void APhraseOfALineThatEndsInAFullStop_IsRemoved(string show, string phrase)
    {
        // The line is drawn from left to right, so its full stop comes first in the operator. Another line stands
        // close below, as in any paragraph.
        RedactedText(Page("1 0 0 1 100 700 Tm " + show + " 1 0 0 1 100 679 Tm (EDE DED EED) Tj"), phrase, 1).Should().NotContainAny(phrase.Split(' '));
    }
}
