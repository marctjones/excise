using AwesomeAssertions;
using Excise.Content.Text;
using Excise.Core.Document;
using Excise.TestSupport;
using Xunit;

namespace Excise.Content.Tests.Text;

/// <summary>Reading order and letter boxes for the forms release (#2802, #2804).</summary>
public class FormReadingOrderTests
{
    [Fact]
    public void SignsDrawnAfterTheLetters_AreReadWhereTheyStand_AndSymbolSignsArePlusAndEquals()
    {
        var pdf = new RawPdf();
        pdf.Set(3, RawPdf.Page(resources: "/Font << /F1 6 0 R /F2 7 0 R >>"));
        pdf.Set(7, "<< /Type /Font /Subtype /Type1 /BaseFont /SymbolMT /ToUnicode 8 0 R >>");
        pdf.SetStream(8, "", """
            /CIDInit /ProcSet findresource begin 12 dict begin begincmap
            1 begincodespacerange <00> <FF> endcodespacerange
            2 beginbfchar <58> <F02B> <59> <F03D> endbfchar
            endcmap end end
            """);
        pdf.SetStream(5, "",
            "BT /F1 12 Tf 72 700 Td (OA) Tj 48 0 Td (OB) Tj ET\n" +
            "BT /F2 12 Tf 100 700 Td (X) Tj 48 0 Td (Y) Tj ET");

        using var document = PdfDocument.Open(pdf.Build());
        document.GetPage(1).Text.Should().Be("OA + OB =");
    }

    [Fact]
    public void ANoteDrawnElsewhereOnALine_DoesNotTearItsWordsApart()
    {
        // The note stands before a line of the text and is drawn after the whole page.
        Text("BT /F1 12 Tf 100 700 Td (a particular idea) Tj 0 -20 Td (the next line) Tj ET BT /F1 12 Tf 60 700 Td (Note) Tj ET")
            .Should().Be("a particular idea\nthe next line\nNote");
    }

    [Fact]
    public void AMarkDrawnElsewhere_JoinsTheLineItStandsOn()
    {
        Text("BT /F1 12 Tf 100 700 Td (Wine) Tj 0 -20 Td (Milk) Tj ET BT /F1 12 Tf 85 700 Td (*) Tj 0 -20 Td (*) Tj ET")
            .Should().Be("* Wine\n* Milk");
    }

    [Theory]
    [InlineData("0 Tc (PART) Tj 2 Tc (S) Tj 0 Tc (SOLUTION) Tj", "PARTS SOLUTION")]
    [InlineData("2 Tc (HEADING) Tj", "HEADING")]
    public void WideSpacingAfterOneLetter_IsAWordSpace_AndAfterEachLetterIsNot(string show, string expected) =>
        Text($"BT /F1 12 Tf 100 700 Td {show} ET").Should().Be(expected);

    [Fact]
    public void AMarkDrawnWhereTwoLettersMeet_StaysWithTheLetterItFollows()
    {
        // As in Arabic from Word: right to left, and the mark at the left edge of its letter.
        var pdf = new RawPdf();
        pdf.Set(3, RawPdf.Page(resources: "/Font << /F1 6 0 R /F2 7 0 R >>"));
        pdf.Set(7, """
            << /Type /Font /Subtype /TrueType /BaseFont /Arabic /FirstChar 65 /LastChar 68
               /Widths [500 0 500 500] /ToUnicode 8 0 R >>
            """);
        pdf.SetStream(8, "", """
            /CIDInit /ProcSet findresource begin 12 dict begin begincmap
            1 begincodespacerange <00> <FF> endcodespacerange
            4 beginbfchar <41> <0633> <42> <0651> <43> <064A> <44> <062F> endbfchar
            endcmap end end
            """);
        pdf.SetStream(5, "",
            "BT /F2 20 Tf 1 0 0 1 120 700 Tm (A) Tj 1 0 0 1 120 700 Tm (B) Tj 1 0 0 1 110 700 Tm (C) Tj 1 0 0 1 100 700 Tm (D) Tj ET");

        using var document = PdfDocument.Open(pdf.Build());
        document.GetPage(1).Text.Should().Be("\u0633\u0651\u064A\u062F");
    }

    [Fact]
    public void ThaiMarksDrawnAtTheEndOfTheirLetter_StayWithIt()
    {
        var pdf = new RawPdf();
        pdf.Set(3, RawPdf.Page(resources: "/Font << /F1 6 0 R /F2 7 0 R >>"));
        pdf.Set(7, """
            << /Type /Font /Subtype /TrueType /BaseFont /Thai /FirstChar 65 /LastChar 68
               /Widths [500 0 0 500] /ToUnicode 8 0 R >>
            """);
        pdf.SetStream(8, "", """
            /CIDInit /ProcSet findresource begin 12 dict begin begincmap
            1 begincodespacerange <00> <FF> endcodespacerange
            4 beginbfchar <41> <0E17> <42> <0E35> <43> <0E48> <44> <0E21> endbfchar
            endcmap end end
            """);
        pdf.SetStream(5, "", "BT /F2 20 Tf 100 700 Td (ABCDB) Tj ET");

        using var document = PdfDocument.Open(pdf.Build());
        document.GetPage(1).Text.Should().Be("\u0E17\u0E35\u0E48\u0E21\u0E35");
    }

    private static string Text(string content)
    {
        var pdf = new RawPdf();
        pdf.SetStream(5, "", content);
        using var document = PdfDocument.Open(pdf.Build());
        return document.GetPage(1).Text.Replace("\r\n", "\n").Trim();
    }

    [Theory]
    [InlineData("0 0 0 0")]
    [InlineData("0 0 1 -1")]
    public void Type3Letters_WithAnEmptyFontBox_AreAsHighAsTheWidestIsWide(string box)
    {
        var pdf = new RawPdf();
        pdf.Set(3, RawPdf.Page(resources: "/Font << /T3 7 0 R >>"));
        pdf.Set(7, $$"""
            << /Type /Font /Subtype /Type3 /FontBBox [{{box}}] /FontMatrix [.04 0 0 .04 0 0]
               /CharProcs << /A 8 0 R >> /Encoding << /Type /Encoding /Differences [65 /A] >>
               /FirstChar 65 /LastChar 65 /Widths [25] >>
            """);
        pdf.SetStream(8, "", "25 0 0 0 25 25 d1 0 0 25 25 re f");
        pdf.SetStream(5, "", "BT /T3 12 Tf 72 700 Td (A) Tj ET");

        using var document = PdfDocument.Open(pdf.Build());
        document.GetPage(1).Letters.Should().ContainSingle().Which.GlyphRectangle.Height.Should().BeApproximately(12, 0.1);
    }

    [Fact]
    public void Type3Letters_WithAnIdentityFontMatrix_HaveBoxesTheHeightOfTheLetters()
    {
        var pdf = new RawPdf();
        pdf.Set(3, RawPdf.Page(resources: "/Font << /T3 7 0 R >>"));
        pdf.Set(7, """
            << /Type /Font /Subtype /Type3 /FontBBox [0 0 40 50]
               /FontMatrix [1 0 0 1 0 0]
               /CharProcs << /A 8 0 R >>
               /Encoding << /Type /Encoding /Differences [65 /A] >>
               /FirstChar 65 /LastChar 65 /Widths [40] >>
            """);
        pdf.SetStream(8, "", "40 0 0 0 40 50 d1 0 0 40 50 re f");
        pdf.SetStream(5, "", "BT /T3 0.24 Tf 72 700 Td (A) Tj ET");

        using var document = PdfDocument.Open(pdf.Build());
        var letter = document.GetPage(1).Letters.Should().ContainSingle(l => l.Value == "A").Subject;
        letter.GlyphRectangle.Height.Should().BeInRange(8, 20);
    }
}
