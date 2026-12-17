using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Tests.Content;
using Excise.Rendering.Differential;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Differential.Typography;

/// <summary>
/// #2208: a code that names no glyph in a non-embedded standard-14 font is
/// .notdef. mutool, Ghostscript and pdftocairo draw nothing for it, and mutool
/// and Ghostscript advance it by the face's .notdef, the space width (Times
/// 250). excise drew the substitute's .notdef box and advanced 600.
/// </summary>
public class StandardFontNotdefRenderTests
{
    private const int Dpi = 150;

    /// <summary>
    /// Five code-0 bytes then "l" in Times-Roman at 48pt from x=100. The l
    /// starts at 100 + 5 x 0.250 x 48 = 160pt (plus its ~1pt side bearing);
    /// the old 600 put it at 244pt, and drawn .notdef boxes put ink at 100pt.
    /// </summary>
    [Fact]
    [Trait("Kind", "Unit")]
    public void NotdefCodes_DrawNothing_AndAdvanceByTheSpaceWidth()
    {
        var pdf = ContentStreamFixture.Build(
            "BT /F1 48 Tf 1 0 0 1 100 600 Tm <0000000000> Tj (l) Tj ET",
            fontObject: "5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Times-Roman >>\nendobj\n");

        using var doc = PdfDocument.Open(pdf);
        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1), new RenderOptions { Dpi = Dpi, BackgroundColor = SKColors.White });

        var left = LeftmostInkPt(bitmap);
        left.Should().NotBeNull("the l must draw");
        left!.Value.Should().BeInRange(159, 163,
            "nothing draws for .notdef, and five of them advance 5 x 250/1000 x 48pt");
    }

    /// <summary>
    /// pdfium bug_425244539.pdf: 22 code-0 bytes before "hello" in Times-Roman.
    /// The word's left edge must match mutool's to within a point.
    /// </summary>
    [Fact]
    [Trait("Kind", "Oracle")]
    public void Bug425244539_HelloStartsWhereMutoolDrawsIt()
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        var pdf = TestRepoLayout.FindFile("test-pdfs", "pdfium", "bug_425244539.pdf");
        Assert.SkipWhen(pdf == null, "pdfium bug_425244539.pdf is not present locally.");

        using var doc = PdfDocument.Open(pdf!);
        using var ours = new SkiaRenderer().RenderPage(
            doc.GetPage(1), new RenderOptions { Dpi = Dpi, BackgroundColor = SKColors.White });
        using var reference = MutoolReferenceRenderer.RenderPage(pdf!, 1, Dpi);
        reference.Should().NotBeNull();

        var mutoolLeft = LeftmostInkPt(reference!);
        mutoolLeft.Should().NotBeNull();
        LeftmostInkPt(ours).Should().BeApproximately(mutoolLeft!.Value, 1.0);
    }

    private static double? LeftmostInkPt(SKBitmap bitmap)
    {
        for (var x = 0; x < bitmap.Width; x++)
            for (var y = 0; y < bitmap.Height; y++)
            {
                var p = bitmap.GetPixel(x, y);
                if (Math.Min(p.Red, Math.Min(p.Green, p.Blue)) < 160)
                    return x * 72.0 / Dpi;
            }
        return null;
    }
}
