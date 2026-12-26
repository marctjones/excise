using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Redaction;
using Excise.Core.Tests.Content;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Text.Segmentation;

/// <summary>
/// LibreOffice draws a line in pieces and draws the marks its font lacks after the rest of the
/// line, mapped to a Latin letter of no width (#2611). The two words of a wrap then sat apart
/// in the text redaction searches. A late full stop likewise kept the line operator from pairing.
/// </summary>
public class ArabicLateMarkWrapRedactionTests
{
    // A = alef, B = bet, C = gimel, D = dalet. Q is a mark of no width.
    private static byte[] Page(string content)
    {
        const string map = "/CIDInit /ProcSet findresource begin 12 dict begin begincmap /CMapName /T def /CMapType 2 def "
            + "1 begincodespacerange <00> <FF> endcodespacerange 6 beginbfchar <20> <0020> "
            + "<41> <05D0> <42> <05D1> <43> <05D2> <44> <05D3> <51> <064B> endbfchar endcmap end end";
        // Helvetica widths from space through Q; Q is the last, set to 0.
        var widths = string.Join(" ", Enumerable.Repeat("600", 49)) + " 0";
        return ContentStreamFixture.Build(
            $"BT /F1 20 Tf {content} ET",
            fontObject: "5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /FirstChar 32 /LastChar 81 "
                + $"/Widths [{widths}] /ToUnicode 6 0 R >>\nendobj\n",
            extraObjects: $"6 0 obj\n<< /Length {map.Length} >>\nstream\n{map}\nendstream\nendobj\n");
    }

    [Fact]
    public void ALineDrawnInPieces_WithALateMark_ReadsTheWordsWhereTheyStand()
    {
        // Left piece first, then the right piece, then a mark on the last letter of the right piece:
        // the stream order LibreOffice uses. Reading order is "אאא בבב" with the mark on the last alef.
        const string content = "1 0 0 1 214 700 Tm (BBB) Tj 1 0 0 1 260 700 Tm (AAA) Tj 1 0 0 1 268 700 Tm (Q) Tj";
        using var doc = PdfDocument.Open(Page(content));
        var text = doc.GetPage(1).Text;
        text.Should().Contain("אאא");
        text.Should().Contain("בבב");
        text.IndexOf("אאא", StringComparison.Ordinal).Should().BeLessThan(text.IndexOf("בבב", StringComparison.Ordinal));
    }

    [Fact]
    public void APhraseOverAWrap_WithALateMarkOnTheFirstLine_IsRemoved()
    {
        // First line "אאא בבב", second "גגג דדד", mark drawn after the first line on its last letter.
        const string content =
            "1 0 0 1 214 700 Tm (BBB AAA) Tj 1 0 0 1 268 700 Tm (Q) Tj 1 0 0 1 208 676 Tm (DDD CCC) Tj";
        using var doc = PdfDocument.Open(Page(content));
        var report = doc.RedactText("בבב גגג", RedactionOptions.Default);
        report.VerifiedRemovals.Should().Be(1);
        var saved = doc.SaveToBytes();
        SavedPdfLeakScanner.FindTerm(saved, "BBB").Should().BeEmpty();
        SavedPdfLeakScanner.FindTerm(saved, "CCC").Should().BeEmpty();
        OracleTools.Require(MutoolTextOracle.IsAvailable, "mutool is not on PATH");
        MutoolTextOracle.ExtractFolded(saved).Should().NotContain("בבב").And.NotContain("גגג");
        using var reopened = PdfDocument.Open(saved);
        reopened.GetPage(1).Text.Should().Contain("אאא").And.Contain("דדד");
    }

    [Theory]
    [InlineData("udhr-arb-libreoffice.pdf", "أن يعامل")]
    [InlineData("udhr-arb-libreoffice.pdf", "تحت الوصاية")]
    [InlineData("udhr-arb-libreoffice.pdf", "أشد من")]
    [InlineData("udhr-arb-libreoffice.pdf", "له فيها")]
    [InlineData("udhr-arb-xelatex.pdf", "ضد أي")]
    [InlineData("udhr-arb-xelatex.pdf", "حقوقه والتزاماته")]
    [InlineData("udhr-arb-typst.pdf", "في حماية")]
    public void AnArabicWrapPhrase_LeavesNeitherWord(string file, string phrase)
    {
        var path = Corpus(file);
        Assert.SkipWhen(path == null, TestRepoLayout.AbsenceReason("test-pdfs/generated-producers/" + file));
        OracleTools.Require(MutoolTextOracle.IsAvailable, "mutool is not on PATH");

        using var doc = PdfDocument.Open(path!);
        var report = doc.RedactText(phrase, RedactionOptions.Default);
        report.VerifiedRemovals.Should().BeGreaterThan(0);
        report.Survived.Should().Be(0);

        var saved = doc.SaveToBytes();
        MutoolTextOracle.ExtractFolded(saved).Should().NotContain(MutoolTextOracle.Fold(phrase));

        using var reopened = PdfDocument.Open(saved);
        var text = string.Join(" ", Enumerable.Range(1, reopened.PageCount).Select(n => reopened.GetPage(n).Text));
        Collapse(text).Should().NotContain(phrase);
    }

    private static string Collapse(string text) =>
        string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string? Corpus(string file) =>
        TestRepoLayout.FindFile("test-pdfs", "generated-producers", file);
}
