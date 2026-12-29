using AwesomeAssertions;
using Excise.Core.Document;
using Excise.ReferenceTools;
using Excise.TestSupport;
using Xunit;

namespace Excise.Rendering.Tests.Differential.Typography;

[Trait("Kind", "Oracle")]
public sealed class PdfJsFontFallbackDifferentialTests
{
    private const int RenderDpi = 72;
    private const int SmallTextRenderDpi = 150;

    [Fact]
    public void HighlightsPage5_LoadsEmbeddedUrwType1FontFile()
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable,
            "mutool not on PATH - install mupdf-tools to run this differential fixture.");

        var root = LocateRepoRoot();
        Assert.SkipWhen(root == null, "Could not find repo root.");

        var pdfPath = Path.Combine(root!, "test-pdfs", "pdfjs", "highlights.pdf");
        Assert.SkipUnless(File.Exists(pdfPath),
            "pdf.js fixture not found at test-pdfs/pdfjs/highlights.pdf. Run scripts/download-pdfjs-corpus.sh.");

        using var doc = PdfDocument.Open(pdfPath);
        using var excise = new SkiaRenderer().RenderPage(
            doc.GetPage(5),
            new RenderOptions { Dpi = RenderDpi });

        using var mutool = MutoolReferenceRenderer.RenderPage(pdfPath, 5, RenderDpi);
        mutool.Should().NotBeNull("mutool should render the pdf.js highlights fixture");

        using var aligned = DifferentialMetrics.ResizeMatch(excise, mutool!.Width, mutool.Height);
        var report = DifferentialMetrics.Compare(aligned, mutool);

        // macOS draws these faces from its own glyph masks, which lie closest to mutool's; elsewhere the
        // outlines are filled, which differs at the edges (0.0154). The substitute face gives 0.032.
        report.DifferingPixelFraction.Should().BeLessThan(OperatingSystem.IsMacOS() ? 0.005 : 0.02,
            "URW Nimbus Roman raw Type 1 /FontFile programs should load through the embedded-font path");
        report.MeanAbsoluteError.Should().BeLessThan(OperatingSystem.IsMacOS() ? 6.0 : 7.5);
        (Ink(aligned) / Ink(mutool)).Should().BeInRange(0.95, 1.05,
            "the text is as dark as mutool's; FreeType's glyph masks drew it 15 to 30% too light");
    }

    [Fact]
    public void Issue16316_LoadsEmbeddedRawType1FontFile()
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable,
            "mutool not on PATH - install mupdf-tools to run this differential fixture.");

        var root = LocateRepoRoot();
        Assert.SkipWhen(root == null, "Could not find repo root.");

        var pdfPath = Path.Combine(root!, "test-pdfs", "pdfjs", "issue16316.pdf");
        Assert.SkipUnless(File.Exists(pdfPath),
            "pdf.js fixture not found at test-pdfs/pdfjs/issue16316.pdf. Run scripts/download-pdfjs-corpus.sh.");

        using var doc = PdfDocument.Open(pdfPath);
        using var excise = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = SmallTextRenderDpi, BackgroundColor = SkiaSharp.SKColors.White });

        using var mutool = MutoolReferenceRenderer.RenderPage(pdfPath, 1, SmallTextRenderDpi);
        mutool.Should().NotBeNull("mutool should render the pdf.js issue16316 fixture");

        using var aligned = DifferentialMetrics.ResizeMatch(excise, mutool!.Width, mutool.Height);
        var report = DifferentialMetrics.Compare(aligned, mutool);

        report.DifferingPixelFraction.Should().BeLessThan(0.02,
            "raw Type 1 /FontFile text should render from embedded outlines rather than metric-compatible fallback");
        report.MeanAbsoluteError.Should().BeLessThan(9.5);
        (Ink(aligned) / Ink(mutool)).Should().BeInRange(0.95, 1.05, "the text is as dark as mutool's");
    }

    /// <summary>How much black a page holds, in whole black pixels.</summary>
    private static double Ink(SkiaSharp.SKBitmap page) =>
        page.Pixels.Sum(p => 255 - (p.Red + p.Green + p.Blue) / 3.0) / 255;

    // #1706 — TestRepoLayout, not a hand-rolled walk to .git/excise.sln. The
    // old walk stopped at a worktree's .git FILE, short of the MAIN checkout
    // where the gitignored corpora below actually live.
    private static string? LocateRepoRoot() => TestRepoLayout.MainCheckoutRoot;
}
