using System.Linq;
using System.Text;
using AwesomeAssertions;
using Xunit;

namespace Excise.Unredact.Tests;

/// <summary>
/// #1669: text that a box hides, in whichever order and strength the box is drawn, beside pages that only look like it.
/// </summary>
public sealed class OrdinaryPagesTests
{
    private const string Text = "BT /F1 12 Tf 100 700 Td (Margaret Holloway) Tj ET ";
    private const string BlackBox = "0 g 96 694 114 18 re f ";
    private const string WhiteBox = "1 g 98 696 110 14 re f ";

    [Theory]
    [InlineData(BlackBox + WhiteBox + "0 g " + Text)]             // black on white in a black frame
    [InlineData(BlackBox + WhiteBox + "0.2 0.2 1 rg " + Text)]    // the same in blue
    public void TextInABlackFrame_IsNotHidden(string content)
    {
        var report = Scan(content);
        report.AllFindings.Should().BeEmpty();
    }

    [Theory]
    [InlineData(BlackBox + "0 g " + Text)]                        // black on black
    [InlineData(BlackBox + "0.2 0.2 1 rg " + Text)]               // readable on the black box that was to hide it
    [InlineData("0 g " + Text + BlackBox)]                        // under the box
    [InlineData("0 g " + Text + BlackBox + WhiteBox)]             // under both
    [InlineData(BlackBox + WhiteBox + "0 g " + Text + WhiteBox)]  // framed, then painted over
    [InlineData("0 g " + Text + "/Dark gs " + BlackBox)]          // under a black box that is multiplied
    [InlineData("0 g " + Text + "/Faint gs " + BlackBox)]         // under one that lets 5% through
    public void TextThatABoxHides_StaysAFinding(string content) =>
        Scan(content).AllFindings.Where(f => RecoveryFindingClassifier.IndicatesAFailedRedaction(RecoveryFindingClassifier.Classify(f))).Should().NotBeEmpty();

    // #3010: a white box hides text as well as a black one.
    [Theory]
    [InlineData("0 g " + Text + WhiteBox)]
    [InlineData("0 g " + Text + "0.96 0.97 0.95 rg 98 696 110 14 re f ")]                                   // nearly white
    [InlineData("0 g " + Text + WhiteBox + "0 g BT /F1 12 Tf 110 700 Td (\\(b\\)\\(6\\)) Tj ET ")]            // with a label
    public void TextUnderAWhiteBox_IsAFinding_WithItsMark(string content)
    {
        var report = Scan(content);
        report.Marks.Should().ContainSingle().Which.Outcome.Should().Be(MarkRecoveryOutcome.Recovered);
        report.Marks[0].Mark.IsWhite.Should().BeTrue("nobody sees it on the page");
        report.AllFindings.Should().ContainSingle().Which.Text.Should().Be("Margaret Holloway");
    }

    [Fact]
    public void ABlackBox_IsNotAWhiteOne() => Scan("0 g " + Text + BlackBox).Marks.Should().ContainSingle().Which.Mark.IsWhite.Should().BeFalse();

    [Theory]
    [InlineData(WhiteBox + "0 g " + Text)]                                                                  // a background, drawn first
    [InlineData("0 g " + Text + "1 g 0 0 612 792 re f 0 g " + Text)]                                        // the page painted over and written again
    [InlineData("0 g " + Text + WhiteBox + "0 g BT /F1 12 Tf 100 700 Td (Eleanor Whitcombe) Tj ET ")]       // a corrected line
    [InlineData("0 g " + Text + "1 g 40 600 500 150 re f ")]                                                // far larger than the text
    [InlineData("1 g " + Text + WhiteBox)]                                                                  // white text, not seen before either
    public void AWhiteBackgroundOrACorrection_IsNoFinding(string content) =>
        Scan(content).AllFindings.Where(f => f.Location?.Provenance == "glyph boxes" && f.MarkId != null).Should().BeEmpty();

    [Fact]
    public void TextUnderAHalfSeeThroughBox_IsReadable_AndNoFinding() =>
        Scan("0 g " + Text + "/Half gs " + BlackBox).AllFindings.Should().BeEmpty();

    [Fact]
    public void TheLineUnderASignature_IsNoText() =>
        Scan("0 g BT /F1 12 Tf 100 700 Td (__________________) Tj ET " + BlackBox).AllFindings.Should().BeEmpty();

    [Fact]
    public void TheTextOfAScan_IsReported_AndIsNoFailedRedaction()
    {
        var finding = Scan("q 612 0 0 792 0 0 cm /Im0 Do Q 3 Tr " + Text).AllFindings.Should().ContainSingle().Subject;
        finding.Text.Should().Be("Margaret Holloway");
        RecoveryFindingClassifier.IndicatesAFailedRedaction(RecoveryFindingClassifier.Classify(finding)).Should().BeFalse();
    }

    [Theory]
    [InlineData("q 612 0 0 792 0 0 cm /Im0 Do Q 3 Tr " + Text + "0 Tr " + BlackBox)] // a box over the scan
    [InlineData("3 Tr " + Text)]                                                       // made invisible, no scan
    [InlineData("q 100 0 0 50 90 690 cm /Im0 Do Q 3 Tr " + Text)]                     // over a small picture
    public void InvisibleTextUnderABoxOrWithoutAScan_IsAFailedRedaction(string content) =>
        Scan(content).AllFindings.Where(f => f.Text == "Margaret Holloway")
            .Should().NotBeEmpty().And.OnlyContain(f => RecoveryFindingClassifier.IndicatesAFailedRedaction(RecoveryFindingClassifier.Classify(f)));

    private static RecoveryReport Scan(string content)
    {
        var pdf = new StringBuilder("%PDF-1.7\n");
        void Add(int number, string body) => pdf.Append(number).Append(" 0 obj\n").Append(body).Append("\nendobj\n");
        Add(1, "<< /Type /Catalog /Pages 2 0 R >>");
        Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> " +
            "/XObject << /Im0 6 0 R >> /ExtGState << /Dark << /BM /Multiply >> /Faint << /ca 0.95 >> /Half << /ca 0.5 >> >> >> >>");
        Add(4, $"<< /Length {content.Length} >>\nstream\n{content}\nendstream");
        Add(5, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        Add(6, "<< /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8 /Length 1 >>\nstream\n~\nendstream");
        pdf.Append("trailer\n<< /Size 7 /Root 1 0 R >>\n%%EOF");
        return RecoveryScanner.Scan(Encoding.Latin1.GetBytes(pdf.ToString()), TestContext.Current.CancellationToken);
    }
}
