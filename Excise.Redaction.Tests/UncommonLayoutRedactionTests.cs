using System.Text;
using AwesomeAssertions;
using Excise.Content.Text;
using Excise.Content.Text.Search;
using Excise.Core.Document;
using Excise.TestSupport;
using Excise.TestSupport.Content;
using Xunit;

namespace Excise.Redaction.Tests;

/// <summary>
/// Layouts where one branch of the redaction code decides the result and no
/// other test reached it. A mutation run on 3.37.0 found them: each planted
/// change left the text in the file, or lost the warning, with every test green.
/// The saved file is judged by its bytes and by MuPDF, not by Excise's own reader.
/// </summary>
public class UncommonLayoutRedactionTests
{
    // Two columns drawn row by row, so the left column's lines do not follow
    // each other in the stream and are only found by reading its block.
    private const string HyphenAcrossColumnLines =
        "BT /F1 12 Tf 50 700 Td (This is a well-) Tj ET\n" +
        "BT /F1 12 Tf 320 700 Td (Right column text one) Tj ET\n" +
        "BT /F1 12 Tf 50 686 Td (known name today here) Tj ET\n" +
        "BT /F1 12 Tf 320 686 Td (right column text two) Tj ET\n" +
        "BT /F1 12 Tf 50 672 Td (and stays in force now) Tj ET\n" +
        "BT /F1 12 Tf 320 672 Td (right column text three) Tj ET";

    // The same, with word gaps of 0.22 em, below the width read as a space.
    private const string NarrowGapsAcrossColumnLines =
        "BT /F1 12 Tf 50 700 Td [(This) -220 (agreement) -220 (with) -220 (JOHN)] TJ ET\n" +
        "BT /F1 12 Tf 320 700 Td [(Right) -220 (column) -220 (text) -220 (one)] TJ ET\n" +
        "BT /F1 12 Tf 50 686 Td [(Smithson) -220 (is) -220 (made) -220 (today)] TJ ET\n" +
        "BT /F1 12 Tf 320 686 Td [(right) -220 (column) -220 (text) -220 (two)] TJ ET\n" +
        "BT /F1 12 Tf 50 672 Td [(and) -220 (stays) -220 (in) -220 (force) -220 (now)] TJ ET\n" +
        "BT /F1 12 Tf 320 672 Td [(right) -220 (column) -220 (text) -220 (three)] TJ ET";

    [Fact]
    public void AWordSplitAfterItsOwnHyphen_IsRemoved_WhenColumnsAreDrawnRowByRow()
    {
        var (report, saved) = Redact(ContentStreamFixture.Build(HyphenAcrossColumnLines), "well-known");

        AssertRemoved(report, saved, "well-", "known");
        Seen(saved).Should().Contain("Thisisa").And.Contain("nametodayhere").And.Contain("Rightcolumntextone");
    }

    [Fact]
    public void APhraseWithNarrowWordGaps_IsRemoved_WhenColumnsAreDrawnRowByRow()
    {
        var (report, saved) = Redact(ContentStreamFixture.Build(NarrowGapsAcrossColumnLines), "with JOHN Smithson");

        AssertRemoved(report, saved, "with", "JOHN", "Smithson");
        Seen(saved).Should().Contain("Thisagreement").And.Contain("ismadetoday").And.Contain("Rightcolumntextone");
    }

    [Fact]
    public void AWordSplitByALineEndHyphen_IsRemoved_AndTheTextBesideItStays()
    {
        // Kerned word gaps, as LaTeX writes them, and a term that starts before the split word.
        var (report, saved) = Redact(ContentStreamFixture.Build(
            "BT /F1 12 Tf 50 700 Td [(this) -240 (names) -240 (Harold) -240 (Quig-)] TJ 0 -14 Td [(ley) -240 (in) -240 (the) -240 (next) -240 (line)] TJ ET"),
            "Harold Quigley");

        AssertRemoved(report, saved, "Harold", "Quig", "ley");
        Seen(saved).Should().Contain("thisnames").And.Contain("inthenextline").And.NotContain("-");
    }

    [Fact]
    public void AWordSplitByASoftHyphen_IsRemoved()
    {
        var pdf = ContentStreamFixture.Build(
            "BT /F1 12 Tf 50 700 Td (this text names Smith\\255) Tj 0 -14 Td (son in the next line) Tj ET",
            fontObject: "5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>\nendobj\n");

        var (report, saved) = Redact(pdf, "Smithson");

        AssertRemoved(report, saved, "Smith", "son");
        Seen(saved).Should().Contain("thistextnames").And.Contain("inthenextline");
    }

    [Fact]
    public void AWordSplitByAUnicodeHyphen_IsRemoved()
    {
        var cmap = ToUnicode("<0000> <FFFF>",
            "<0001> <0053>", "<0002> <006D>", "<0003> <0069>", "<0004> <0074>", "<0005> <0068>", "<0006> <0073>",
            "<0007> <006F>", "<0008> <006E>", "<0009> <0078>", "<000A> <0065>", "<000B> <2010>");
        var pdf = ContentStreamFixture.Build(
            "BT /F2 12 Tf 50 700 Td <00010002000300040005000B> Tj 0 -14 Td <0006000700080009000A> Tj ET",
            extraFontResources: "/F2 6 0 R",
            extraObjects:
                "6 0 obj\n<< /Type /Font /Subtype /Type0 /BaseFont /ABC /Encoding /Identity-H /DescendantFonts [7 0 R] /ToUnicode 8 0 R >>\nendobj\n" +
                "7 0 obj\n<< /Type /Font /Subtype /CIDFontType2 /BaseFont /ABC /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /DW 500 >>\nendobj\n" +
                $"8 0 obj\n{Stream(cmap)}\nendobj\n");

        var (report, saved) = Redact(pdf, "Smithson");

        report.VerifiedRemovals.Should().Be(1);
        report.HyphenatedCandidates.Should().BeEmpty();
        // mutool can't name the letters of a font that isn't embedded, so count them: 11, then "xe".
        (Seen(saved).Length * 11).Should().Be(Seen(pdf).Length * 2);
    }

    // The glyphs read "Sm#th" and "J#hn"; only the page's /ActualText reads the name.
    [Fact]
    public void AWordSplitByAHyphen_IsRemoved_WhenOnlyTheActualTextSpellsIt()
    {
        var (report, saved) = Redact(ContentStreamFixture.Build(
            "BT /F1 12 Tf 50 700 Td (this text names ) Tj /Span << /ActualText (Smith) >> BDC (Sm#th) Tj EMC (-) Tj " +
            "0 -14 Td (son in the next line) Tj ET"), "Smithson");

        AssertRemoved(report, saved, "Sm#th", "Smith", "son");
        Seen(saved).Should().Contain("thistextnames").And.Contain("inthenextline");
    }

    [Fact]
    public void APhraseOverAColumnBreak_IsReported_WhenOnlyTheActualTextSpellsIt()
    {
        var (report, _) = Redact(ContentStreamFixture.Build(
            "BT /F1 12 Tf 50 700 Td (The first column has) Tj 0 -14 Td (a few lines and ends) Tj 0 -14 Td (with the name ) Tj " +
            "/Span << /ActualText (John) >> BDC (J#hn) Tj EMC ET\n" +
            "BT /F1 12 Tf 320 700 Td (Smithson and the rest) Tj 0 -14 Td (of the second column) Tj 0 -14 Td (goes on from there) Tj ET"),
            "John Smithson");

        report.MatchesLocated.Should().Be(0);
        report.WordWrapCandidates.Should().ContainSingle()
            .Which.Should().Be(new WordWrapTermCandidate(1, "John", "Smithson"));
        report.IsCleanSuccess.Should().BeFalse("the phrase is still on the page");
    }

    [Theory]
    [InlineData("/a /b", "ET\n", "")]
    [InlineData("/a /b", "", " ET")]
    [InlineData("", "ET\n", "")]
    [InlineData("3", "ET\n", "")]
    public void TextShownWithSpacingThatIsNoNumber_IsRemoved_AndTheTextBesideItStays(string spacing, string before, string after)
    {
        // MuPDF draws the text of a " whose spacing is missing or no number, inside BT…ET or not (#2943).
        var pdf = ContentStreamFixture.Build(
            $"BT /F1 12 Tf 14 TL 50 700 Td (Intro) Tj {before}/F1 12 Tf {spacing} (Keep SECRETNAME here) \" (more) Tj{after}");
        Seen(pdf).Should().Contain("KeepSECRETNAMEheremore", "control: other readers draw it");

        foreach (var width in new[] { WidthPolicy.CollapsePreserveLayout, WidthPolicy.CloseGap })
        {
            var (report, saved) = Redact(pdf, "SECRETNAME", new RedactionOptions { Width = width });

            AssertRemoved(report, saved, "SECRETNAME");
            Seen(saved).Should().Contain("Intro");
            var (text, right) = SecondLine(saved);
            text.Should().Be("Keepheremore");
            if (width == WidthPolicy.CollapsePreserveLayout)
                right.Should().BeApproximately(SecondLine(pdf).Right, 0.1, "nothing moved");
            else
                right.Should().BeLessThan(SecondLine(pdf).Right - 50, "the gap closed");
        }

        // Read by place: a rebuilt run follows the block, and mutool versions differ in how they order that.
        static (string Text, double Right) SecondLine(byte[] pdf)
        {
            var line = MutoolStextOracle.Words(pdf, 1, 792).Where(w => w.Top < 700).OrderBy(w => w.Left).ToList();
            return (string.Concat(line.Select(w => w.Text)), line[^1].Right);
        }
    }

    [Theory]
    [InlineData(GlyphRemovalStrategy.AnyOverlap)]
    [InlineData(GlyphRemovalStrategy.FullyContained)]
    public void TheOnlyMatch_InATextObjectWithNoEnd_IsRemoved(GlyphRemovalStrategy strategy)
    {
        // With a second match elsewhere, a second pass would hide a failure here.
        var (report, saved) = Redact(
            ContentStreamFixture.Build("BT /F1 12 Tf 50 700 Td (Keep SECRETNAME here) Tj"), "SECRETNAME",
            new RedactionOptions { Strategy = strategy });

        AssertRemoved(report, saved, "SECRETNAME");
        Seen(saved).Should().Contain("Keep").And.Contain("here");
    }

    [Fact]
    public void FullyContained_RemovesAWordOnASlantedLine_AndKeepsTheLinesBesideIt()
    {
        const string turn = "0.86603 0.50000 -0.50000 0.86603";
        var (report, saved) = Redact(ContentStreamFixture.Build(
            $"BT /F1 12 Tf {turn} 100 200 Tm (upper line of words here) Tj ET\n" +
            $"BT /F1 12 Tf {turn} 107 187.876 Tm (the SECRETNAME in a line) Tj ET\n" +
            $"BT /F1 12 Tf {turn} 114 175.751 Tm (lower line of words here) Tj ET"), "SECRETNAME",
            new RedactionOptions { Strategy = GlyphRemovalStrategy.FullyContained });

        AssertRemoved(report, saved, "SECRETNAME");
        Seen(saved).Should().Contain("upperlineofwordshere").And.Contain("inaline").And.Contain("lowerlineofwordshere");
    }

    [Fact]
    public void ATypeThreeGlyphThatMeansAndDrawsTheTerm_LeavesNeitherItsDrawingNorItsMeaning()
    {
        var pdf = ContentStreamFixture.Build(
            "BT /F1 12 Tf 50 700 Td (Intro) Tj ET BT /T3 1 Tf 50 600 Td (a) Tj ET",
            extraFontResources: "/T3 6 0 R",
            extraObjects:
                "6 0 obj\n<< /Type /Font /Subtype /Type3 /FontBBox [0 0 300 60] /FontMatrix [1 0 0 1 0 0] /CharProcs << /a 7 0 R >> " +
                "/Encoding << /Type /Encoding /Differences [97 /a] >> /FirstChar 97 /LastChar 97 /Widths [300] /ToUnicode 8 0 R " +
                "/Resources << /Font << /F1 5 0 R >> >> >>\nendobj\n" +
                $"7 0 obj\n{Stream("300 0 0 0 300 60 d1 BT /F1 24 Tf 10 20 Td (SECRETNAME) Tj ET")}\nendobj\n" +
                $"8 0 obj\n{Stream(ToUnicode("<00> <FF>", "<61> <005300450043005200450054004E0041004D0045>"))}\nendobj\n");
        SavedPdfLeakScanner.StreamBodies(pdf).Should().Contain(b => b.Contains("(SECRETNAME)"), "control: the glyph draws the term");

        var (report, saved) = Redact(pdf, "SECRETNAME");

        report.MatchesLocated.Should().Be(1);
        // MuPDF no longer shows the glyph either way, so only the bytes tell.
        SavedPdfLeakScanner.StreamBodies(saved).Should().NotContain(b => b.Contains("SECRETNAME"));
        // #2944: the font's map from the code to the term goes with the glyph.
        SavedPdfLeakScanner.StreamBodies(saved).Should().NotContain(b => b.Contains("005300450043005200450054"))
            .And.Contain(b => b.Contains("begincodespacerange"), "control: the map is still there");
        report.Carriers.Should().NotContain(c => c.Carrier.StartsWith("font"));
        report.IsCleanSuccess.Should().BeTrue();
    }

    [Fact]
    public void AMatchHalfPageTextAndHalfFormField_IsRemovedFromBoth()
    {
        var pdf = ContentStreamFixture.Build(
            "BT /F1 12 Tf 50 700 Td (Signed John) Tj ET",
            extraPageEntries: "/Annots [6 0 R]",
            extraObjects:
                "6 0 obj\n<< /Type /Annot /Subtype /Widget /FT /Tx /T (n) /V (Smithson) /DA (/F1 12 Tf 0 g) /F 4 /P 3 0 R " +
                "/Rect [120 696 220 712] /AP << /N 7 0 R >> >>\nendobj\n" +
                "7 0 obj\n" + Stream("/Tx BMC q BT /F1 12 Tf 0 4 Td (Smithson) Tj ET Q EMC",
                    "/Type /XObject /Subtype /Form /BBox [0 0 100 16] /Resources << /Font << /F1 5 0 R >> >>") + "\nendobj\n",
            catalogEntries: "/AcroForm << /Fields [6 0 R] /DR << /Font << /F1 5 0 R >> >> /DA (/F1 12 Tf 0 g) >>");
        Seen(pdf).Should().Contain("John").And.Contain("Smithson", "control: MuPDF draws both halves");

        var (report, saved) = Redact(pdf, "John Smithson");

        AssertRemoved(report, saved, "John", "Smithson");
        Seen(saved).Should().Contain("Signed");
    }

    [Fact]
    public void ClosingTheGap_LeavesNoNewCopyOfTheTerm()
    {
        // Cutting the inner word joins SEC and RETNAME, which spell it again.
        var (report, saved) = Redact(
            ContentStreamFixture.Build("BT /F1 12 Tf 50 700 Td (x SECSECRETNAMERETNAME y) Tj ET"), "SECRETNAME",
            new RedactionOptions { Width = WidthPolicy.CloseGap });

        AssertRemoved(report, saved, "SEC", "RETNAME");
        Seen(saved).Should().Contain("x").And.Contain("y");
    }

    private static (RedactionReport Report, byte[] Saved) Redact(byte[] pdf, string term, RedactionOptions? options = null)
    {
        using var document = PdfDocument.Open(pdf);
        var report = document.RedactText(term, options ?? RedactionOptions.Default);
        using var saved = new MemoryStream();
        document.Save(saved);
        return (report, saved.ToArray());
    }

    /// <summary>One match, called clean, and none of <paramref name="pieces"/> left in the bytes or seen by MuPDF.</summary>
    private static void AssertRemoved(RedactionReport report, byte[] saved, params string[] pieces)
    {
        report.MatchesLocated.Should().Be(1);
        report.IsCleanSuccess.Should().BeTrue();
        var seen = Seen(saved);
        foreach (var piece in pieces)
        {
            SavedPdfLeakScanner.FindTerm(saved, piece).Should().BeEmpty();
            seen.Should().NotContain(piece);
        }
    }

    private static string Seen(byte[] pdf)
    {
        OracleTools.Require(MutoolTextOracle.IsAvailable, "mutool not installed");
        return MutoolTextOracle.ExtractFolded(pdf);
    }

    private static string Stream(string body, string entries = "") =>
        $"<< {entries} /Length {Encoding.Latin1.GetByteCount(body)} >>\nstream\n{body}\nendstream";

    private static string ToUnicode(string codes, params string[] pairs) =>
        "/CIDInit /ProcSet findresource begin 12 dict begin begincmap /CMapName /X def /CMapType 2 def " +
        $"1 begincodespacerange {codes} endcodespacerange {pairs.Length} beginbfchar\n{string.Join("\n", pairs)}\nendbfchar endcmap end end";
}
