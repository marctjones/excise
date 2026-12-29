using System;
using System.Globalization;
using System.Linq;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Redaction;
using Excise.Core.Redaction.Recovery;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Redaction.Recovery;

/// <summary>
/// The words that could have filled a gap are measured in the font of the file. The expected widths are worked out by
/// hand from the widths each test writes into its font.
/// </summary>
public class FontRulerTests
{
    /// <summary>A name no standard face has, so that only the widths in the file can measure it.</summary>
    private const string OwnFont = "/Type /Font /Subtype /TrueType /BaseFont /ABCDEF+Quill /Encoding /WinAnsiEncoding";

    /// <summary>Every small letter gets its own width, 400 for a, 410 for b and so on. Capitals have 700, the blank 300.</summary>
    private static int WidthOf(char c) => c switch
    {
        ' ' => 300,
        >= 'a' and <= 'z' => 400 + 10 * (c - 'a'),
        >= 'A' and <= 'Z' => 700,
        _ => 0,
    };

    private static double Points(string text, double size = 10) => text.Sum(c => WidthOf(c)) * size / 1000;

    private static string SimpleFont(string without = "") =>
        $"<< {OwnFont} /FirstChar 32 /LastChar 122 /Widths [" +
        string.Join(' ', Enumerable.Range(32, 91).Select(c => without.Contains((char)c) ? 0 : WidthOf((char)c))) + "] >>";

    private static string N(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>A line whose middle word is gone, with a black box in its place.</summary>
    private static byte[] Redacted(string before, string removed, string after, string font, string state = "", double? advance = null)
    {
        var start = 72 + Points(before);
        var width = advance ?? Points(removed);
        var pdf = new RawPdf();
        pdf.SetStream(5, "", $"BT /F1 10 Tf {state} 72 700 Td [({before}) {N(-width * 100)} ({after})] TJ ET\n" +
                             $"0 g {N(start)} 698 {N(width)} 10 re f");
        pdf.Set(6, font);
        return pdf.Build();
    }

    private static RedactionFitAnalyzer.FitReport Fit(byte[] pdf, params string[] words)
    {
        using var document = PdfDocument.Open(pdf);
        var mark = RedactionMarkDetector.Detect(document, _ => { }).Single();
        var fit = new MarkFitter(document, words.Select(w => new CandidateWord(w, true, [], 0, 0)).ToList()).Analyse(mark);
        return fit!;
    }

    [Fact]
    public void AWord_IsMeasuredByTheWidthsInTheFile()
    {
        var fit = Fit(Redacted("by ", "Harper", " and", SimpleFont()), "Harper", "Parker", "Smith");

        fit.WidthPt.Should().BeApproximately(Points("Harper"), 0.01);
        var best = fit.Candidates[0];
        best.Text.Should().Be("Harper");
        best.ErrorPt.Should().BeApproximately(0, 0.01);
        fit.Candidates.Select(c => c.Text).Should().NotContain("Smith");
        fit.CandidatesNotMeasured.Should().Be(0);
    }

    [Fact]
    public void AWordWithALetterTheFontHasNoWidthFor_IsNamedAsUntestedAndNotAsUnfit()
    {
        var fit = Fit(Redacted("by ", "Zorn", " and", SimpleFont(without: "Zz")), "Zorn", "Horn");

        fit.CandidatesNotMeasured.Should().Be(1);
        fit.MissingLetters.Should().Be("Z");
        fit.Candidates.Select(c => c.Text).Should().Equal("Horn");
    }

    [Fact]
    public void ACompositeFont_IsMeasuredByItsOwnWidths()
    {
        // Glyph 1 is the blank, 2 to 27 are a to z, 28 is H. Only the text map says so.
        static string Hex(string text) =>
            string.Concat(text.Select(c => (c == ' ' ? 1 : c == 'H' ? 28 : c - 'a' + 2).ToString("X4", CultureInfo.InvariantCulture)));
        var width = Points("Harper");
        var map = "/CIDInit /ProcSet findresource begin 12 dict begin begincmap\n" +
                  "1 begincodespacerange <0000> <FFFF> endcodespacerange\n" +
                  "2 beginbfchar <0001> <0020> <001C> <0048> endbfchar\n" +
                  "1 beginbfrange <0002> <001B> <0061> endbfrange\nendcmap end end";
        var pdf = new RawPdf();
        pdf.SetStream(5, "", $"BT /F1 10 Tf 72 700 Td [<{Hex("by ")}> {N(-width * 100)} <{Hex(" and")}>] TJ ET\n" +
                             $"0 g {N(72 + Points("by "))} 698 {N(width)} 10 re f");
        pdf.Set(6, "<< /Type /Font /Subtype /Type0 /BaseFont /ABCDEF+Quill /Encoding /Identity-H /DescendantFonts [7 0 R] /ToUnicode 9 0 R >>");
        pdf.Set(7, "<< /Type /Font /Subtype /CIDFontType2 /BaseFont /ABCDEF+Quill /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) " +
                   "/Supplement 0 >> /FontDescriptor 8 0 R /W [1 [300 " +
                   string.Join(' ', Enumerable.Range('a', 26).Select(c => WidthOf((char)c))) + " 700]] >>");
        pdf.Set(8, "<< /Type /FontDescriptor /FontName /ABCDEF+Quill /Flags 4 /FontBBox [0 0 1000 1000] /ItalicAngle 0 /Ascent 800 /Descent -200 /CapHeight 700 /StemV 80 >>");
        pdf.SetStream(9, "", map);

        var fit = Fit(pdf.Build(), "Harper", "Hornet", "Parker");

        fit.Candidates[0].Text.Should().Be("Harper");
        fit.Candidates[0].ErrorPt.Should().BeApproximately(0, 0.01);
        fit.MissingLetters.Should().Be("P", "the font has only one capital");
    }

    [Fact]
    public void LetterSpacingAndHorizontalScaling_AreThoseOfTheLine()
    {
        // 80 % wide, half a point more after each letter. A number in TJ is scaled too.
        const double Scale = 0.8, Spacing = 0.5;
        double Set(string text) => (Points(text) + text.Length * Spacing) * Scale;
        var width = Set("Harper");
        var pdf = new RawPdf();
        pdf.SetStream(5, "", $"BT /F1 10 Tf 80 Tz {N(Spacing)} Tc 72 700 Td [(by ) {N(-width * 100 / Scale)} ( and)] TJ ET\n" +
                             $"0 g {N(72 + Set("by "))} 698 {N(width)} 10 re f");
        pdf.Set(6, SimpleFont());

        var fit = Fit(pdf.Build(), "Harper");

        fit.Candidates.Should().ContainSingle();
        fit.Candidates[0].ErrorPt.Should().BeApproximately(0, 0.02);
    }

    [Fact]
    public void AWordSpaceThatWentWithTheWord_IsTakenOffTheGap()
    {
        // The blanks beside the word are gone as well; another two words on the line show how wide one is.
        var gap = Points(" Harper ");
        var pdf = new RawPdf();
        pdf.SetStream(5, "", $"BT /F1 10 Tf 72 700 Td [(paid by) {N(-gap * 100)} (and me)] TJ ET\n" +
                             $"0 g {N(72 + Points("paid by "))} 698 {N(Points("Harper"))} 10 re f");
        pdf.Set(6, SimpleFont());

        var fit = Fit(pdf.Build(), "Harper", "Harperia");

        fit.Candidates.Should().ContainSingle().Which.ErrorPt.Should().BeApproximately(0, 0.02);
    }

    [Fact]
    public void AJustifiedLine_KeepsThePenMovesBesideItsBlanks()
    {
        // The program moves the pen by 1.5 points after every blank, also after the one before the removed word.
        const double Extra = 1.5;
        var gap = Extra + Points("Harper");
        var pdf = new RawPdf();
        pdf.SetStream(5, "", $"BT /F1 10 Tf 72 700 Td [(it ) {N(-Extra * 100)} (was ) {N(-Extra * 100)} (paid ) {N(-gap * 100)} ( ) {N(-Extra * 100)} (and ) {N(-Extra * 100)} (sent)] TJ ET\n" +
                             $"0 g {N(72 + Points("it was paid ") + 3 * Extra)} 698 {N(Points("Harper"))} 10 re f");
        pdf.Set(6, SimpleFont());

        var fit = Fit(pdf.Build(), "Harper");

        fit.Candidates.Should().ContainSingle().Which.ErrorPt.Should().BeApproximately(0, 0.02);
    }

    [Fact]
    public void AKernedPairOnThePage_CountsInAWordThatHasIt()
    {
        // "Ha" stands 0.8 points closer wherever it is left on the page.
        const double Kern = -0.8;
        var width = Points("Harper") + Kern;
        var pdf = new RawPdf();
        pdf.SetStream(5, "", $"BT /F1 10 Tf 72 700 Td [(by ) {N(-width * 100)} ( and)] TJ ET\n" +
                             "BT /F1 10 Tf 72 650 Td [(H) 80 (ans, H) 80 (al)] TJ ET\n" +
                             $"0 g {N(72 + Points("by "))} 698 {N(width)} 10 re f");
        pdf.Set(6, SimpleFont());

        Fit(pdf.Build(), "Harper").Candidates.Should().ContainSingle().Which.ErrorPt.Should().BeApproximately(0, 0.02);
    }

    [Fact]
    public void WhereThePageSetsNamesInCapitals_AListWithSmallLettersStillFits()
    {
        var width = Points("HARPER");
        string Page(string rest) => $"BT /F1 10 Tf 72 700 Td [(said ) {N(-width * 100)} ( today)] TJ 0 -50 Td ({rest}) Tj ET\n" +
                                    $"0 g {N(72 + Points("said "))} 698 {N(width)} 10 re f";
        var pdf = new RawPdf();
        pdf.Set(6, SimpleFont());

        pdf.SetStream(5, "", Page("then QUILL and MOSS and THORNE left"));
        Fit(pdf.Build(), "Harper").Candidates.Select(c => c.Text).Should().Equal("HARPER");

        pdf.SetStream(5, "", Page("then Quill and Moss and Thorne left"));
        Fit(pdf.Build(), "Harper").Candidates.Should().BeEmpty();
    }

    [Fact]
    public void AWordOfTheCallersList_ComesBeforeOneThatFitsAsWell()
    {
        // Both have the same letters, and so the same width.
        var pdf = Redacted("by ", "Harper", " and", SimpleFont());
        using var document = PdfDocument.Open(pdf);
        var mark = RedactionMarkDetector.Detect(document, _ => { }).Single();
        CandidateWord[] words =
        [
            new("Hparer", true, ["a.pdf", "b.pdf"], 2, 9),
            new("Harper", true, [CandidateWords.CallersList], 1, 1),
        ];

        var fit = new MarkFitter(document, words).Analyse(mark)!;

        fit.Candidates.Select(c => c.Text).Should().Equal("Harper", "Hparer");
    }

    [Fact]
    public void WhenTheTextHasMovedUnderTheMark_TheMarkIsMeasuredAndNotTheGap()
    {
        // MuPDF leaves out the removed word's first letter when it keeps the room, so " and" starts under the box.
        var fit = Fit(Redacted("by ", "Harper", " and", SimpleFont(), advance: Points("Harper"))
            , "Harper");
        fit.WidthBasis.Should().Contain("gap");

        var pdf = new RawPdf();
        pdf.SetStream(5, "", $"BT /F1 10 Tf 72 700 Td [(by ) {N(-Points("arper") * 100)} ( and)] TJ ET\n" +
                             $"0 g {N(72 + Points("by "))} 698 {N(Points("Harper") + 1)} 10 re f");
        pdf.Set(6, SimpleFont());

        var moved = Fit(pdf.Build(), "Harper");

        moved.WidthBasis.Should().Contain("moved");
        moved.Candidates.Select(c => c.Text).Should().Equal("Harper");
    }
}
