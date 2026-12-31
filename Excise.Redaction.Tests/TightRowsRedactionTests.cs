using System.Globalization;
using System.Text;
using AwesomeAssertions;
using Excise.Content.Text;
using Excise.Core.Document;
using Excise.Fonts;
using Excise.Objects.Primitives;
using Excise.TestSupport;
using Excise.TestSupport.Fixtures;
using Xunit;

namespace Excise.Redaction.Tests;

/// <summary>An area in a table with tight rows takes the row it is on, not the one below that it doesn't touch.</summary>
public class TightRowsRedactionTests
{
    private const double Size = 10, Marked = 700, Below = 690.4;

    // Capitals of the font end 0.73 em above the baseline, at 697.7.
    private const double BetweenTheRows = 698.6;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheRowBelow_Stays_WhenTheAreaEndsAboveItsLetters(bool cid)
    {
        Redacted("Quigley", "Gregory Page", BetweenTheRows, cid).Should().Be("Gregory Page");
    }

    [Fact]
    public void TheRowBelow_Goes_WhenTheAreaTouchesItsLetters()
    {
        Redacted("Quigley", "Gregory Page", 697.5).Should().NotContain("G").And.NotContain("P");
    }

    [Fact]
    public void ALetterWithAnAccent_Goes_WhenTheAreaTouchesTheAccent()
    {
        // The accent reaches 0.93 em, to 699.7; the other capital stays under the area.
        Redacted("Quigley", "\u00C9T", BetweenTheRows).Should().NotContain("\u00C9");
    }

    [Fact]
    public void InvisibleText_Goes_BecauseItHasNoInkToGoBy()
    {
        Redacted("Quigley", "Gregory Page", BetweenTheRows, before: "3 Tr ").Should().NotContain("Gregory");
    }

    /// <summary>
    /// The page is turned so that its text runs right, up, upside down or down, and the text is on the page or in a form.
    /// mutool reads what is left.
    /// </summary>
    [Theory]
    [InlineData("Helvetica", "1 0 0 1 0 0", false)]
    [InlineData("TimesNewRoman", "1 0 0 1 0 0", false)]
    [InlineData("Inconsolata", "1 0 0 1 0 0", false)]
    [InlineData("Helvetica", "0 1 -1 0 780 10", false)]
    [InlineData("Helvetica", "-1 0 0 -1 600 780", false)]
    [InlineData("Helvetica", "0 -1 1 0 -100 600", false)]
    [InlineData("Helvetica", "1 0 0 1 0 0", true)]
    [InlineData("Inconsolata", "0 1 -1 0 780 10", true)]
    public void TheRowBelow_Stays_InOtherFontsAndPlaces(string font, string turn, bool inForm)
    {
        Assert.SkipUnless(MutoolTextOracle.IsAvailable, "mutool not installed");
        var m = turn.Split(' ').Select(n => double.Parse(n, CultureInfo.InvariantCulture)).ToArray();
        PdfRectangle Placed(double left, double bottom, double right, double top) => new PdfRectangle(
            m[0] * left + m[2] * bottom + m[4], m[1] * left + m[3] * bottom + m[5],
            m[0] * right + m[2] * top + m[4], m[1] * right + m[3] * top + m[5]).Normalize();

        string Left(double bottom)
        {
            using var document = PdfDocument.Open(OtherPage(font, turn, inForm));
            document.GetPage(1).RedactArea(Placed(70, bottom, 200, 708), RedactionOptions.Default);
            return string.Concat(MutoolTextOracle.ExtractAllPages(document.SaveToBytes()).Where(c => !char.IsWhiteSpace(c)));
        }

        Left(BetweenTheRows).Should().Be("GregoryPage");
        Left(696).Should().NotContain("G").And.NotContain("Quigley");
    }

    [Fact]
    public void TextInAnyOtherFontThatIsNotInTheFile_Goes_BecauseNobodyKnowsHowHighItIs()
    {
        using var document = PdfDocument.Open(OtherPage("Papyrus", "1 0 0 1 0 0", false));

        document.GetPage(1).RedactArea(new PdfRectangle(70, BetweenTheRows, 200, 708), RedactionOptions.Default);

        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), "Gregory").Should().BeEmpty();
    }

    [Fact]
    public void ATextSelection_LeavesTheRowBelowToo()
    {
        using var document = PdfDocument.Open(Page("Quigley", "Gregory Page", false, ""));
        var page = document.GetPage(1);

        page.RedactTextRunsWithReport([new PdfRectangle(72, BetweenTheRows, 130, 710)], RedactionOptions.Default);

        TextOf(document.SaveToBytes()).Should().Be("Gregory Page");
    }

    [Fact]
    public void AreaText_LeavesOtherAreasAsTheyAre()
    {
        using var document = PdfDocument.Open(Page("Quigley", "Gregory Page", false, ""));
        PdfRectangle onTheRow = new(70, 701, 200, 709), nowhere = new(300, 300, 320, 320);

        AreaText.Of(document.GetPage(1), [onTheRow, nowhere]).Should().Equal(onTheRow, nowhere);
    }

    private static string Redacted(string marked, string below, double bottom, bool cid = false, string before = "")
    {
        var original = Page(marked, below, cid, before);
        TextOf(original).Should().Contain(marked).And.Contain(below);
        using var document = PdfDocument.Open(original);

        document.GetPage(1).RedactArea(new PdfRectangle(70, bottom, 200, 708), RedactionOptions.Default);

        var saved = document.SaveToBytes();
        SavedPdfLeakScanner.FindTerm(saved, marked).Should().BeEmpty();
        return TextOf(saved);
    }

    private static string TextOf(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        return document.GetPage(1).Text.Trim();
    }

    private static byte[] OtherPage(string font, string turn, bool inForm)
    {
        var text = FormattableString.Invariant($"q {turn} cm BT /F1 {Size} Tf 1 0 0 1 72 {Marked} Tm (Quigley) Tj 1 0 0 1 72 {Below} Tm (Gregory Page) Tj ET Q");
        const string resources = "/Resources << /Font << /F1 5 0 R >> /XObject << /Fm 7 0 R >> >>";
        var embedded = font == "Inconsolata"
            ? $"/FirstChar 0 /LastChar 255 /Widths [{string.Join(" ", Enumerable.Repeat(500, 256))}] /FontDescriptor << /Type /FontDescriptor /FontName /Inconsolata /Flags 32 "
                + "/FontBBox [0 -200 500 900] /ItalicAngle 0 /Ascent 900 /Descent -200 /CapHeight 623 /StemV 80 /FontFile3 6 0 R >>"
            : "";
        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 800 800] /Contents 4 0 R {resources} >>",
            RawPdf.Stream(inForm ? "/Fm Do" : text),
            $"<< /Type /Font /Subtype /Type1 /BaseFont /{font} /Encoding /WinAnsiEncoding {embedded} >>",
            RawPdf.Stream(Encoding.Latin1.GetString(TestFontFixtures.LoadInconsolataCffBytes()), "/Subtype /Type1C"),
            RawPdf.Stream(text, $"/Type /XObject /Subtype /Form /BBox [0 0 800 800] {resources.Replace("/XObject << /Fm 7 0 R >>", "", StringComparison.Ordinal)}")]);
    }

    private static byte[] Page(string marked, string below, bool cid, string before)
    {
        var font = TrueTypeFontFile.Parse(TestFontFixtures.LoadDejaVuSansBytes());
        var characters = (marked + below).Distinct().Where(c => c < 256).ToList();
        string Show(string text) => "<" + string.Concat(text.Select(c => (cid ? font.Cmap[c] : c).ToString(cid ? "X4" : "X2", CultureInfo.InvariantCulture))) + "> Tj";
        string Width(int c) => (font.AdvanceWidth(font.GidForCodepoint(c)) * 1000 / font.UnitsPerEm).ToString(CultureInfo.InvariantCulture);
        const string descriptor = "/FontDescriptor << /Type /FontDescriptor /FontName /DejaVuSans /Flags 32 /FontBBox [-1021 -463 1793 1232] /ItalicAngle 0 /Ascent 928 /Descent -236 /CapHeight 729 /StemV 80 /FontFile2 6 0 R >>";
        var dictionary = cid
            ? "<< /Type /Font /Subtype /Type0 /BaseFont /DejaVuSans /Encoding /Identity-H /ToUnicode 7 0 R /DescendantFonts [<< /Type /Font /Subtype /CIDFontType2 /BaseFont /DejaVuSans "
                + $"/CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /CIDToGIDMap /Identity /W [{string.Join(" ", characters.Select(c => $"{font.Cmap[c]} [{Width(c)}]"))}] {descriptor} >>] >>"
            : "<< /Type /Font /Subtype /TrueType /BaseFont /DejaVuSans /Encoding /WinAnsiEncoding /FirstChar 0 /LastChar 255 "
                + $"/Widths [{string.Join(" ", Enumerable.Range(0, 256).Select(Width))}] {descriptor} >>";
        var toUnicode = "begincmap 1 begincodespacerange <0000> <FFFF> endcodespacerange "
            + $"{characters.Count} beginbfchar {string.Join(" ", characters.Select(c => $"<{font.Cmap[c]:X4}> <{(int)c:X4}>"))} endbfchar endcmap";
        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
            RawPdf.Stream(FormattableString.Invariant($"BT {before}/F1 {Size} Tf 1 0 0 1 72 {Marked} Tm {Show(marked)} 1 0 0 1 72 {Below} Tm {Show(below)} ET")),
            dictionary,
            RawPdf.Stream(Encoding.Latin1.GetString(font.Data)),
            RawPdf.Stream(toUnicode)]);
    }
}
