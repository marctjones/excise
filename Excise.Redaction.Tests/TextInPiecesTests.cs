using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Redaction;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Redaction;

/// <summary>
/// A removed word leaves one move, however the page drew it: in one string, in a kerned array, or
/// letter by letter with positions, spacing or text objects of their own.
/// </summary>
public class TextInPiecesTests
{
    private const string Whole = "BT /F1 12 Tf 50 700 Td (Dear John, thank) Tj 0 -14 Td (Next line) Tj ET";

    public static TheoryData<string> Pieces => new()
    {
        Whole,
        "BT /F1 12 Tf 50 700 Td [(Dear J) -3 (o) 2 (h) 5 (n, thank)] TJ 0 -14 Td (Next line) Tj ET",
        "BT /F1 12 Tf 50 700 Td [(Dear ) 15 (J) -3 (ohn) 20 (, thank)] TJ 0 -14 Td (Next line) Tj ET",
        "BT /F1 12 Tf 50 700 Td (Dear ) Tj (J) Tj [-3] TJ (o) Tj (h) Tj (n) Tj (, thank) Tj 0 -14 Td (Next line) Tj ET",
        "BT /F1 12 Tf 50 700 Td (Dear Jo) Tj (hn, thank) Tj 0 -14 Td (Next line) Tj ET",
        "BT /F1 12 Tf 50 700 Td (Dear ) Tj 29.34 0 Td (J) Tj 6 0 Td (o) Tj 6.672 0 Td (h) Tj 6.672 0 Td (n) Tj 6.672 0 Td (, thank) Tj -55.356 -14 TD (Next line) Tj ET",
        "BT /F1 12 Tf 1 0 0 1 50 700 Tm (Dear ) Tj 1 0 0 1 79.34 700 Tm (J) Tj 1 0 0 1 85.34 700 Tm (o) Tj 6.672 0 Td (h) Tj 1 0 0 1 98.684 700 Tm (n) Tj 1 0 0 1 105.356 700 Tm (, thank) Tj 1 0 0 1 50 686 Tm (Next line) Tj ET",
        "BT /F1 12 Tf 1 0 0 1 50 700 Tm (Dear ) Tj ET BT 1 0 0 1 79.34 700 Tm (J) Tj ET BT 1 0 0 1 85.34 700 Tm (ohn) Tj ET BT 1 0 0 1 105.356 700 Tm (, thank) Tj ET BT 1 0 0 1 50 686 Tm (Next line) Tj ET",
        "q 1 0 0 1 50 700 cm BT /F1 12 Tf (Dear ) Tj ET Q q 1 0 0 1 79.34 700 cm BT /F1 12 Tf (J) Tj ET Q q 1 0 0 1 85.34 700 cm q 0 0 20 20 re W n BT /F1 12 Tf (ohn) Tj ET Q Q q 1 0 0 1 105.356 700 cm BT /F1 12 Tf (, thank) Tj ET Q BT /F1 12 Tf 50 686 Td (Next line) Tj ET",
        "BT /F1 12 Tf 50 700 Td (Dear ) Tj 0.1 Tc (J) Tj 0.2 Tc (o) Tj -0.1 Tc (hn) Tj 0 Tc (, thank) Tj 0 -14 Td (Next line) Tj ET",
        "BT /F1 12 Tf 50 700 Td (Dear ) Tj /F1 14 Tf (J) Tj /F1 10 Tf (ohn) Tj /F1 12 Tf (, thank) Tj 0 -14 Td (Next line) Tj ET",
        "BT /F1 12 Tf 14 TL 50 714 Td (Dear J) ' [(o) -4 (hn)] TJ (, thank) Tj (Next line) ' ET",
        "BT /F1 12 Tf 14 TL 50 714 Td (Dear ) ' (J) Tj (ohn) Tj 55.356 0 Td (, thank) Tj -55.356 0 Td (Next line) ' ET",
    };

    [Theory]
    [MemberData(nameof(Pieces))]
    public void KeepingTheLayout_LeavesOneMove_AndMovesNothing(string content)
    {
        using var before = PdfDocument.Open(Pdf(content));
        var (after, written) = Redact(content, WidthPolicy.CollapsePreserveLayout);

        MovesBetween(written, "Dear", ", thank").Should().Be(1, written);
        var expected = before.GetPage(1).Letters.Where(l => l.Value != " ").ToList();
        expected.RemoveRange(4, 4);
        var left = after.GetPage(1).Letters.Where(l => l.Value != " ").ToList();
        left.Select(l => l.Value).Should().Equal(expected.Select(l => l.Value));
        for (var i = 0; i < left.Count; i++)
        {
            left[i].StartX.Should().BeApproximately(expected[i].StartX, 0.02, written);
            left[i].StartY.Should().BeApproximately(expected[i].StartY, 0.02, written);
        }
        after.Dispose();
    }

    /// <summary>Closed, the line is the same whatever the removed word was and however it was drawn.</summary>
    [Theory]
    [InlineData(WidthPolicy.CloseGap, 79.34)]
    [InlineData(WidthPolicy.FixedMarker, 103.34)]
    public void ClosingTheWidth_LeavesAtMostOneMove(WidthPolicy width, double next)
    {
        foreach (var content in Pieces.Select(p => (string)p))
        {
            var (after, written) = Redact(content, width);
            // A cut ' is rebuilt after its text object, so there the two are not in this order.
            if (!content.Contains("(Dear J) '"))
                MovesBetween(written, "Dear", ", thank").Should().BeLessThanOrEqualTo(1, written);
            var letters = after.GetPage(1).Letters;
            // The marker is two ems of the removed text, which one page sets in another size.
            if (width == WidthPolicy.CloseGap || !content.Contains("14 Tf"))
                letters.First(l => l.Value == ",").StartX.Should().BeApproximately(next, 0.35, written);
            letters.First(l => l.Value == "N").StartX.Should().BeApproximately(50, 0.02, written);
            letters.First(l => l.Value == "N").StartY.Should().BeApproximately(686, 0.02, written);
            after.Dispose();
        }
    }

    [Fact]
    public void ClosingTheWidth_DoesNotStateItBesideTheMatrixOfTheTextThatMoved()
    {
        var (after, written) = Redact(Pieces.Select(p => (string)p).Single(p => p.StartsWith('q')), WidthPolicy.CloseGap);
        written.Should().NotContain("105.356").And.NotContain("-26");
        after.Dispose();
    }

    /// <summary>A word space written as a number stays, as a drawn one does; a kerning number goes with the word.</summary>
    [Fact]
    public void ClosingTheWidth_KeepsWordSpacesBesideTheWord()
    {
        var (after, written) = Redact("BT /F1 12 Tf 50 700 Td [(Dear) -250 (J) -3 (ohn) 12 (, thanks)] TJ ET", WidthPolicy.CloseGap);
        written.Should().Contain("[(Dear) -250 (, thanks)] TJ");
        after.Dispose();
    }

    [Fact]
    public void ALineThatOnlyHeldTheWord_KeepsNoPlaceForIt()
    {
        var (after, written) = Redact(
            "BT /F1 12 Tf 50 700 Td (Dear) Tj ET q 300 500 40 14 re W n BT 0.3 Tw 301 502 Td (J) Tj 6 0 Td (ohn) Tj ET Q BT 50 600 Td (Next) Tj ET",
            WidthPolicy.CollapsePreserveLayout);
        written.Should().NotContain("301").And.NotContain("300 500").And.NotContain("0.3 Tw");
        string.Concat(SavedPdfLeakScanner.StreamBodies(after.SaveToBytes())).Should().NotContain("301").And.NotContain("300 500").And.Contain("Dear");
        after.GetPage(1).Text.Should().Contain("Dear").And.Contain("Next");
        after.Dispose();
    }

    private static (PdfDocument After, string Written) Redact(string content, WidthPolicy width)
    {
        using var doc = PdfDocument.Open(Pdf(content));
        doc.RedactText("John", RedactionOptions.Default with { DrawBox = false, Width = width })
            .VerifiedRemovals.Should().Be(1, content);
        var after = PdfDocument.Open(doc.SaveToBytes());
        return (after, Encoding.Latin1.GetString(after.GetPage(1).GetContentStreamBytes()));
    }

    /// <summary>Operators and array numbers that move the pen between two strings that stay.</summary>
    private static int MovesBetween(string content, string first, string second)
    {
        var from = content.IndexOf(first, System.StringComparison.Ordinal);
        var to = content.IndexOf(second, System.StringComparison.Ordinal);
        from.Should().BeGreaterThanOrEqualTo(0);
        to.Should().BeGreaterThan(from);
        var between = content[(content.IndexOf(')', from) + 1)..(content.LastIndexOf('(', to))];
        between.Should().NotContain("()");
        between = Regex.Replace(between, @"\[|\]", " ");
        return Regex.Count(between, @"(?<!\S)(Td|TD|Tm|cm)(?!\S)|(?<!\S)-?[\d.]+(?=\s*(TJ|$))");
    }

    private static byte[] Pdf(string content) => RawPdf.FromObjects([
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
        $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
        "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>"]);
}
