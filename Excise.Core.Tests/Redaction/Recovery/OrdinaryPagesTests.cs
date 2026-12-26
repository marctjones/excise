using System.Linq;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Redaction.Recovery;
using Xunit;

namespace Excise.Core.Tests.Redaction.Recovery;

/// <summary>
/// Text that a box hides, in whichever order and strength the box is drawn, beside pages that only look like it.
/// </summary>
public sealed class OrdinaryPagesTests
{
    private const string Text = "BT /F1 12 Tf 100 700 Td (Margaret Holloway) Tj ET ";
    private const string BlackBox = "0 g 96 694 114 18 re f ";
    private const string WhiteBox = "1 g 98 696 110 14 re f ";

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

    [Fact]
    public void TextUnderAHalfSeeThroughBox_IsReadable_AndNoFinding() =>
        Scan("0 g " + Text + "/Half gs " + BlackBox).AllFindings.Should().BeEmpty();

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
