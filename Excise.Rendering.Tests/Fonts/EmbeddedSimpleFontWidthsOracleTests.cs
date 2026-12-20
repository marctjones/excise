using AwesomeAssertions;
using Excise.Core.Document;
using Excise.ReferenceTools;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Fonts;

/// <summary>
/// Embedded simple fonts place every glyph at the PDF's <c>/Widths</c>, not at the font program's
/// own advances (#2195, #2175; ISO 32000-2 §9.2.4). The cursor already advanced by /Widths between
/// strings, so a subset whose program widths disagree drifted inside each string and snapped back
/// at the next: words broke apart at every TJ adjustment. The embedded outlines are the same ones
/// mutool draws, so the share of inked pixels that differ is a direct measure of misplaced glyphs.
/// </summary>
[Trait("Kind", "Oracle")]
public sealed class EmbeddedSimpleFontWidthsOracleTests
{
    private const int Dpi = 100;
    private readonly ITestOutputHelper _out;

    public EmbeddedSimpleFontWidthsOracleTests(ITestOutputHelper output) => _out = output;

    [Fact]
    public void Type1BookFont_JustifiedText_KeepsItsWordsTogether()
    {
        // freeculture.pdf p20: embedded Type 1 ACaslon subset, MacRomanEncoding, justified with TJ.
        // Before: "pour ed", "R CA", "o wn common sense tel ls us"; 42.1% of inked pixels differ.
        // After: 12.8%.
        InkDifference(Path.Combine("pdfjs", "freeculture.pdf"), 20).Should().BeLessThan(0.25);
    }

    [Fact]
    public void Type1_SpaceOutsideFirstCharLastChar_TakesMissingWidth()
    {
        // #2175: space (32) is below FirstChar 34, /MissingWidth 78; the program's space is 278.
        // Before: 82.5% of inked pixels differ (the line drifted 28.75 pt right). After: 17.9%.
        InkDifference(Path.Combine("isartor", "Isartor testsuite", "PDFA-1b", "6.3 Fonts",
            "6.3.6 Font metrics", "isartor-6-3-6-t01-fail-a.pdf"), 1).Should().BeLessThan(0.25);
    }

    private double InkDifference(string relative, int page)
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed.");
        var path = TestRepoLayout.FindFile(["test-pdfs", .. relative.Split(Path.DirectorySeparatorChar)]);
        Assert.SkipWhen(path == null, TestRepoLayout.AbsenceReason("corpus fixture", Path.Combine("test-pdfs", relative)));

        using var doc = PdfDocument.Open(path!);
        using var excise = new SkiaRenderer().RenderPage(
            doc.GetPage(page), new RenderOptions { Dpi = Dpi, BackgroundColor = SKColors.White });
        using var mutool = MutoolReferenceRenderer.RenderPage(path!, page, Dpi);
        mutool.Should().NotBeNull();
        using var aligned = DifferentialMetrics.ResizeMatch(excise, mutool!.Width, mutool.Height);

        long inked = 0, differing = 0;
        for (var y = 0; y < mutool.Height; y++)
            for (var x = 0; x < mutool.Width; x++)
            {
                var a = aligned.GetPixel(x, y);
                var b = mutool.GetPixel(x, y);
                if (Math.Min(a.Red, Math.Min(a.Green, a.Blue)) >= 200 && Math.Min(b.Red, Math.Min(b.Green, b.Blue)) >= 200)
                    continue;
                inked++;
                var worst = Math.Max(Math.Abs(a.Red - b.Red), Math.Max(Math.Abs(a.Green - b.Green), Math.Abs(a.Blue - b.Blue)));
                if (worst > 64) differing++;
            }

        var fraction = inked == 0 ? 1.0 : differing / (double)inked;
        _out.WriteLine($"{relative} p{page}: {differing}/{inked} inked pixels differ ({fraction:P1})");
        return fraction;
    }
}
