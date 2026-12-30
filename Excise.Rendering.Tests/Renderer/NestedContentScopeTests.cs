using AwesomeAssertions;
using Excise.Core.Document;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Renderer;

/// <summary>What a pattern cell or a Type 3 glyph changes stays in it, as for a form (#2813).</summary>
[Trait("Kind", "Unit")]
public class NestedContentScopeTests
{
    private const string PageRectangle = " 0 g 160 20 30 60 re f";

    [Theory]
    [InlineData(5)]
    [InlineData(0)]
    public void AColoredPattern_KeepsItsColorsInAnUncoloredGlyph(int renderMode)
    {
        // mutool, Ghostscript and Poppler draw the cell in its own colour too.
        using var page = Render($"/Pattern cs /P scn BT /T 80 Tf {renderMode} Tr 10 10 Td (a) Tj ET",
            cell: "1 0 0 rg 0 0 40 40 re f", glyph: "1000 0 0 0 1000 1000 d1 0 0 900 900 re f");

        page.GetPixel(40, 50).Should().Be(SKColors.Red);
    }

    [Theory]
    [InlineData("/Pattern cs /P scn 0 0 120 100 re f")]
    [InlineData("BT /T 80 Tf 10 10 Td (a) Tj ET")]
    public void HiddenContentLeftOpen_EndsWithItsStream(string paint)
    {
        using var page = Render(paint + PageRectangle,
            cell: "/OC /L BDC 0 0 40 40 re f", glyph: "1000 0 d0 /OC /L BDC 0 0 900 900 re f");

        page.GetPixel(40, 50).Should().Be(SKColors.White, "the layer is off");
        page.GetPixel(175, 50).Should().Be(SKColors.Black, "the page's own content is not in the layer");
    }

    [Theory]
    [InlineData("/Pattern cs /P scn 0 0 120 100 re f")]
    [InlineData("BT /T 80 Tf 10 10 Td (a) Tj ET")]
    public void AStrayEmc_DoesNotEndTheHiddenContentOfThePage(string paint)
    {
        using var page = Render("/OC /L BDC " + paint + PageRectangle + " EMC",
            cell: "EMC 0 0 40 40 re f", glyph: "1000 0 d0 EMC 0 0 900 900 re f");

        page.GetPixel(40, 50).Should().Be(SKColors.White);
        page.GetPixel(175, 50).Should().Be(SKColors.White);
    }

    private static SKBitmap Render(string content, string cell, string glyph)
    {
        const string layer = "/Properties << /L 9 0 R >>";
        string[] bodies =
        [
            "<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [9 0 R] /D << /OFF [9 0 R] >> >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Contents 4 0 R /Resources 5 0 R >>",
            RawPdf.Stream(content),
            $"<< /Font << /T 6 0 R >> /Pattern << /P 8 0 R >> {layer} >>",
            "<< /Type /Font /Subtype /Type3 /FontBBox [0 0 1000 1000] /FontMatrix [.001 0 0 .001 0 0] /FirstChar 97 /LastChar 97 " +
                $"/Widths [1000] /Encoding << /Differences [97 /x] >> /CharProcs << /x 7 0 R >> /Resources << {layer} >> >>",
            RawPdf.Stream(glyph),
            RawPdf.Stream(cell, $"/PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 40 40] /XStep 40 /YStep 40 /Resources << {layer} >>"),
            "<< /Type /OCG /Name (L) >>",
        ];

        using var document = PdfDocument.Open(RawPdf.FromObjects(bodies));
        return new SkiaRenderer().RenderPage(document.GetPage(1), new RenderOptions { Dpi = 72 });
    }

}
