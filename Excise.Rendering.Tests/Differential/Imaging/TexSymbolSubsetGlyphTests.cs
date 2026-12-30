using AwesomeAssertions;
using Excise.Content.Text;
using Excise.Core.Document;
using Excise.TestSupport;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Differential.Imaging;

/// <summary>
/// #2205: TeX symbol fonts (pdf.js issue12337, CMSY8) name their glyphs
/// <c>/asteriskmath</c>, <c>/bullet</c> in a <c>/Differences</c> array, and
/// pdfTeX writes <c>.notdef</c> LAST in the program's CharStrings. Two defects
/// left the author footnote marks blank: <c>asteriskmath</c> was missing from
/// excise's glyph-name table (extraction read U+0003), and with no Unicode cmap
/// entry to vote on the backend's glyph order the raw order was kept, so the
/// name mapped to glyph 0. Rendering is checked against mutool's ink in the
/// glyph's cell, extraction against mutool's text.
/// </summary>
public class TexSymbolSubsetGlyphTests
{
    private const int Dpi = 150;

    // First "∗" on page 1: CMSY8, origin (175.4, 648.8) pt, advance 4.2 pt,
    // set as a superscript. The cell spans the glyph's advance and the space
    // above the baseline where it draws.
    private const double CellLeft = 175.0, CellRight = 180.5, CellBottom = 648.0, CellTop = 656.0;

    [Fact]
    [Trait("Kind", "Unit")]
    public void CmsyAsteriskmath_DrawsInk()
    {
        var pdf = TestRepoLayout.FindFile("test-pdfs", "pdfjs", "issue12337.pdf");
        Assert.SkipWhen(pdf == null, "pdf.js issue12337.pdf is not present locally.");

        using var doc = PdfDocument.Open(pdf!);
        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1), new RenderOptions { Dpi = Dpi, BackgroundColor = SKColors.White });

        InkIn(bitmap).Should().BeGreaterThan(3, "the CMSY8 asteriskmath footnote mark must draw");
        new TextExtractor(doc.GetPage(1)).ExtractText().Should().Contain("∗");
    }

    [Fact]
    [Trait("Kind", "Oracle")]
    public void CmsyAsteriskmath_InkAndTextMatchMutool()
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        var pdf = TestRepoLayout.FindFile("test-pdfs", "pdfjs", "issue12337.pdf");
        Assert.SkipWhen(pdf == null, "pdf.js issue12337.pdf is not present locally.");

        using var doc = PdfDocument.Open(pdf!);
        using var ours = new SkiaRenderer().RenderPage(
            doc.GetPage(1), new RenderOptions { Dpi = Dpi, BackgroundColor = SKColors.White });
        using var reference = MutoolReferenceRenderer.RenderPage(pdf!, 1, Dpi);
        reference.Should().NotBeNull();

        var oursInk = InkIn(ours);
        var referenceInk = InkIn(reference!);
        referenceInk.Should().BeGreaterThan(3, "mutool draws the mark");
        ((double)oursInk / referenceInk).Should().BeInRange(0.5, 2.0,
            $"excise inks {oursInk} px in the cell where mutool inks {referenceInk}");

        MutoolTextExtractor.ExtractPage(pdf!, 1).Should().Contain("∗");
    }

    private static int InkIn(SKBitmap bitmap)
    {
        var scale = Dpi / 72.0;
        int x0 = (int)(CellLeft * scale), x1 = (int)Math.Ceiling(CellRight * scale);
        int y0 = bitmap.Height - (int)Math.Ceiling(CellTop * scale), y1 = bitmap.Height - (int)(CellBottom * scale);
        var ink = 0;
        for (var y = y0; y < y1; y++)
            for (var x = x0; x < x1; x++)
            {
                var p = bitmap.GetPixel(x, y);
                if (Math.Min(p.Red, Math.Min(p.Green, p.Blue)) < 160) ink++;
            }
        return ink;
    }
}
