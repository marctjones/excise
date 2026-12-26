using AwesomeAssertions;
using Excise.Core.Document;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Text;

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
