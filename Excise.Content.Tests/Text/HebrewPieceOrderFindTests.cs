using System.IO;
using System.Linq;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Redaction;
using Excise.TestSupport;
using Excise.TestSupport.Content;
using Xunit;

namespace Excise.Content.Tests.Text;

/// <summary>
/// A Hebrew or Arabic line drawn in several pieces, each piece from left to right and the pieces
/// from right to left (#2803). Find and redaction have to read the same order.
/// </summary>
public class HebrewPieceOrderFindTests
{
    [Fact]
    public void ALineDrawnInPieces_ReadsTheWordsWhereTheyStand()
    {
        using var doc = PdfDocument.Open(PiecePage());
        doc.GetPage(1).Text.Should().Contain("סעיף");
        doc.GetPage(1).Text.Should().NotContain("ףיעס");
    }

    [Fact]
    public void RedactingAWordOnALineDrawnInPieces_RemovesItFromTheSavedFile()
    {
        using var doc = PdfDocument.Open(PiecePage());
        RtlRedactionPin(doc);
        var before = doc.SaveToBytes();
        SavedPdfLeakScanner.FindTerm(before, "DGBA").Should().NotBeEmpty(
            "sanity: the fixture draws the word as those character codes");

        var report = doc.RedactText("סעיף", RedactionOptions.Default);
        report.VerifiedRemovals.Should().BeGreaterThan(0);

        var saved = doc.SaveToBytes();
        SavedPdfLeakScanner.FindTerm(saved, "סעיף").Should().BeEmpty();
        SavedPdfLeakScanner.FindTerm(saved, "DGBA").Should().BeEmpty();
        OracleTools.Require(MutoolTextOracle.IsAvailable, "mutool is not on PATH");
        MutoolTextOracle.ExtractFolded(saved).Should().NotContain("סעיף");
        using var reopened = PdfDocument.Open(saved);
        reopened.GetPage(1).Text.Should().NotContain("סעיף");
    }

    [Fact]
    public void Issue11656_LastLine_FindsTheWordWhereItStands()
    {
        var path = TestRepoLayout.FindFile("test-pdfs", "pdfjs", "issue11656.pdf");
        Assert.SkipWhen(path == null, TestRepoLayout.AbsenceReason("test-pdfs/pdfjs/issue11656.pdf"));
        using var doc = PdfDocument.Open(path!);
        doc.GetPage(1).Text.Should().Contain("סעיף");
    }

    [Fact]
    public void Issue11656_RedactingTheMissedWord_RemovesItFromTheSavedFile()
    {
        var path = TestRepoLayout.FindFile("test-pdfs", "pdfjs", "issue11656.pdf");
        Assert.SkipWhen(path == null, TestRepoLayout.AbsenceReason("test-pdfs/pdfjs/issue11656.pdf"));
        OracleTools.Require(MutoolTextOracle.IsAvailable, "mutool is not on PATH");
        MutoolTextOracle.ExtractFolded(File.ReadAllBytes(path!)).Should().Contain("סעיף",
            "control: the independent oracle must read the word in the input");

        using var doc = PdfDocument.Open(path!);
        var report = doc.RedactText("סעיף", RedactionOptions.Default);
        report.VerifiedRemovals.Should().BeGreaterThan(0,
            "a word Find can now read must be a word redaction can remove");

        var saved = doc.SaveToBytes();
        SavedPdfLeakScanner.FindTerm(saved, "סעיף").Should().BeEmpty();
        MutoolTextOracle.ExtractFolded(saved).Should().NotContain("סעיף");
        using var reopened = PdfDocument.Open(saved);
        reopened.GetPage(1).Text.Should().NotContain("סעיף");
    }

    /// <summary>
    /// Two pieces on one line: "15" drawn on the left, and the Hebrew word drawn from left to right
    /// as the visual codes D G B A, which read סעיף.
    /// </summary>
    private static byte[] PiecePage()
    {
        const string map = "/CIDInit /ProcSet findresource begin 12 dict begin begincmap /CMapName /T def /CMapType 2 def "
            + "1 begincodespacerange <00> <FF> endcodespacerange 4 beginbfchar "
            + "<41> <05E1> <42> <05E2> <44> <05E3> <47> <05D9> endbfchar endcmap end end";
        return ContentStreamFixture.Build(
            "BT /F1 20 Tf 1 0 0 1 72 700 Tm (15) Tj 1 0 0 1 200 700 Tm (DGBA) Tj ET",
            fontObject: "5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /ToUnicode 6 0 R >>\nendobj\n",
            extraObjects: $"6 0 obj\n<< /Length {map.Length} >>\nstream\n{map}\nendstream\nendobj\n");
    }

    private static void RtlRedactionPin(PdfDocument doc)
    {
        var zeroId = new Excise.Objects.Primitives.PdfString(new byte[16], isHex: true);
        doc.Trailer["ID"] = new Excise.Objects.Primitives.PdfArray(zeroId, zeroId);
    }
}
