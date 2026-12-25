using System.Linq;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Tests.Content;
using Xunit;

namespace Excise.Core.Tests.Fonts;

/// <summary>
/// One effective encoding (ISO 32000-2 §9.6.5, Table 112, Annex D) for text,
/// widths and drawing. Each expected string is what mutool and Ghostscript read
/// for the same bytes (recorded in the issue), each width the Adobe AFM value
/// mutool advances by, never excise's own output.
/// </summary>
public class SimpleFontEncodingTests
{
    // A'B`C©D®EéFáGñH under WinAnsi; StandardEncoding reads quoteright,
    // quoteleft, quotesingle, fi, Oslash, AE, ae.
    private const string StandardBytes = "(A\\047B\\140C\\251D\\256E\\351F\\341G\\361H)";

    [Theory]
    [InlineData("<< /Type /Font /Subtype /Type1 /BaseFont /Times-Roman >>")]
    [InlineData("<< /Type /Font /Subtype /Type1 /BaseFont /Times-Roman /Encoding << /Differences [1 /Z] >> >>")]
    [InlineData("<< /Type /Font /Subtype /Type1 /BaseFont /Garamond >>")]
    [InlineData("<< /Type /Font /Subtype /Type1 /BaseFont /Times-Roman /FontDescriptor 6 0 R >>")]
    public void NonEmbeddedType1_WithoutABaseEncoding_IsStandardEncoding(string fontDict)
    {
        // #2213. Garamond: any non-embedded Type 1, not only the 14. The
        // descriptor variant flags Times symbolic (Flags 4); every reference
        // still reads StandardEncoding for a Latin face.
        var text = Text(StandardBytes, fontDict,
            "6 0 obj\n<< /Type /FontDescriptor /FontName /Times-Roman /Flags 4 /FontBBox [0 -200 1000 900] /ItalicAngle 0 /Ascent 900 /Descent -200 /CapHeight 700 /StemV 80 >>\nendobj\n");
        text.Should().Be("A’B‘C'DﬁEØFÆGæH");
    }

    [Fact]
    public void NonEmbeddedType1_WithoutABaseEncoding_PricesTheStandardGlyph()
    {
        // #2213/#2210: 0x27 is quoteright (Times 333), not quotesingle (180),
        // and 0xAE is fi (556), not registered (760): the advance must follow
        // the glyph extraction reads.
        var letters = Letters("(A\\047\\256B)", "<< /Type /Font /Subtype /Type1 /BaseFont /Times-Roman >>");
        letters.Single(l => l.Value == "B").StartX
            .Should().BeApproximately(72 + (722 + 333 + 556) / 100.0, 0.01);
    }

    [Theory]
    [InlineData("<< /Type /Font /Subtype /Type1 /BaseFont /Symbol >>", "(abgp\\243\\263\\305\\326)", "αβγπ≤≥⊕√")]
    [InlineData("<< /Type /Font /Subtype /TrueType /BaseFont /Symbol /FontDescriptor 6 0 R >>", "(abc\\267)", "αβχ•")]
    public void NonEmbeddedSymbol_IsItsBuiltInEncoding(string fontDict, string bytes, string expected)
    {
        // #2214: Annex D.5, as mutool and Ghostscript read it.
        Text(bytes, fontDict,
            "6 0 obj\n<< /Type /FontDescriptor /FontName /Symbol /Flags 4 /FontBBox [0 -220 1113 1005] /ItalicAngle 0 /Ascent 1005 /Descent -220 /CapHeight 693 /StemV 80 >>\nendobj\n")
            .Should().Be(expected);
    }

    [Fact]
    public void AType3Font_NamesItsGlyphsAfterTheirCodes_AndTheyAreNoDingbats()
    {
        // a109 to a112 are spade, heart, diamond and club in ZapfDingbats. pdftotext reads "mnop" here.
        Text("(mnop)",
            "<< /Type /Font /Subtype /Type3 /FontBBox [0 0 750 750] /FontMatrix [0.001 0 0 0.001 0 0] "
            + "/FirstChar 109 /LastChar 112 /Widths [800 800 800 800] /CharProcs << /a109 6 0 R /a110 6 0 R /a111 6 0 R /a112 6 0 R >> "
            + "/Encoding << /Type /Encoding /Differences [109 /a109 /a110 /a111 /a112] >> >>",
            "6 0 obj\n<< /Length 32 >>\nstream\n800 0 0 0 750 750 d1 0 0 9 9 re f\nendstream\nendobj\n")
            .Should().Be("mnop");
    }

    [Fact]
    public void AFaceThatMerelyContainsSymbol_IsNotSymbol()
    {
        // mutool and pdftotext read SegoeUISymbol's codes as Latin text.
        Text("(abg)", "<< /Type /Font /Subtype /Type1 /BaseFont /SegoeUISymbol >>").Should().Be("abg");
    }

    [Fact]
    public void NonEmbeddedSymbol_PricesItsBuiltInGlyphs()
    {
        // #2210: Symbol 0xB7 is bullet, 460 in the Symbol AFM. Before, codes
        // above 126 in Symbol fell to a flat 600.
        Letters("(\\267a)", "<< /Type /Font /Subtype /Type1 /BaseFont /Symbol >>")
            .Last().StartX.Should().BeApproximately(72 + 4.60, 0.01);
    }

    [Fact]
    public void NonEmbeddedZapfDingbats_PricesItsBuiltInGlyphs()
    {
        // #2210: ZapfDingbats 0xA1 is a101 (Annex D.6), 732 in the AFM; mutool
        // places the next glyph at 72 + 7.32. Before: a flat 600.
        Letters("(\\241!)", "<< /Type /Font /Subtype /Type1 /BaseFont /ZapfDingbats >>")
            .Last().StartX.Should().BeApproximately(72 + 7.32, 0.01);
    }

    [Fact]
    public void Differences_PriceTheGlyphTheyName()
    {
        // #2210: code 1 is /A here, 722 in Times (mutool: next glyph at 79.22);
        // before, it was priced as .notdef.
        Letters("(\\001x)", "<< /Type /Font /Subtype /Type1 /BaseFont /Times-Roman /Encoding << /Differences [1 /A] >> >>")
            .Single(l => l.Value == "x").StartX.Should().BeApproximately(79.22, 0.01);
    }

    [Fact]
    public void MacRomanSpaceAtCA_AdvancesTheSpaceWidth()
    {
        // #2178 (pdfjs/bug878026.pdf): MacRomanEncoding names 0xCA `space`
        // (Annex D.2), so Times-Roman advances 250, not WinAnsi's
        // Ecircumflex (611).
        var letters = Letters("(A\\312B)", "<< /Type /Font /Subtype /Type1 /BaseFont /Times-Roman /Encoding /MacRomanEncoding >>");
        letters.Single(l => l.Value == "B").StartX
            .Should().BeApproximately(72 + (722 + 250) / 100.0, 0.01);
    }

    [Fact]
    public void ADifferenceNamingNotdef_NeverReadsTheBaseEncoding()
    {
        // issue11403_reduced.pdf: /Differences [194 /.notdef] on non-embedded
        // Helvetica. The difference replaces the base for 0xC2, so
        // StandardEncoding's acute (0xC2) must not appear; mutool and
        // pdftotext read no acute there either.
        Text("(A\\302B)", "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding << /Differences [194 /.notdef] >> >>")
            .Should().NotContain("´");
    }

    [Fact]
    public void WinAnsiUnusedCodes_AreBullets()
    {
        // #2215, Annex D Table D.2 note 3; mutool reads A•B•C•D•E•F•G•H and
        // advances every bullet 350 in Helvetica.
        const string font = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>";
        Text("(A\\177B\\201C\\215D\\217E\\220F\\235G\\225H)", font).Should().Be("A•B•C•D•E•F•G•H");
        Letters("(A\\201B)", font).Single(l => l.Value == "B").StartX
            .Should().BeApproximately(72 + (667 + 350) / 100.0, 0.01);
    }

    private static string Text(string bytes, string fontDict, string extraObjects = "")
        => string.Concat(Letters(bytes, fontDict, extraObjects).Select(l => l.Value));

    private static IReadOnlyList<Excise.Core.Graphics.Letter> Letters(string bytes, string fontDict, string extraObjects = "")
    {
        var pdf = ContentStreamFixture.Build(
            $"BT /F1 10 Tf 1 0 0 1 72 700 Tm {bytes} Tj ET",
            fontObject: $"5 0 obj\n{fontDict}\nendobj\n",
            extraObjects: fontDict.Contains("6 0 R") ? extraObjects : "");
        return ContentStreamFixture.ExtractLetters(PdfDocument.Open(pdf).GetPage(1));
    }
}
