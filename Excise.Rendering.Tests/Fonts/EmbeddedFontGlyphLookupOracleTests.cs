using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Rendering.Differential;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Fonts;

/// <summary>
/// Embedded font programs whose glyphs excise could not find although every
/// reference renderer draws them (#2177, #2179, #2180, found re-measuring #2171).
/// Each page is compared against mutool, never against excise.
/// </summary>
[Trait("Kind", "Oracle")]
public sealed class EmbeddedFontGlyphLookupOracleTests
{
    private const int Dpi = 150;

    private readonly ITestOutputHelper _out;

    public EmbeddedFontGlyphLookupOracleTests(ITestOutputHelper output) => _out = output;

    [Fact]
    public void Type1_BuiltInEncodingNotInUnicodeOrder_DrawsTheGlyphsDifferencesNames()
    {
        // #2180: the program's built-in /Encoding puts /period at 73, so drawing
        // U+0049 'I' by Unicode drew a full stop instead of the /I the PDF names.
        // Before: 8.8% of pixels differ, MAE 18.9. After: 1.2%, MAE 1.9.
        var report = CompareWithMutool("issue14462_reduced.pdf");
        report.DifferingPixelFraction.Should().BeLessThan(0.03,
            "\"Issue 14462\" must come from the glyphs /Differences names");
        report.MeanAbsoluteError.Should().BeLessThan(5.0);
    }

    private DifferentialReport CompareWithMutool(string fixture)
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed.");
        var path = TestRepoLayout.FindFile("test-pdfs", "pdfjs", fixture);
        Assert.SkipWhen(path == null, TestRepoLayout.AbsenceReason("pdf.js fixture", Path.Combine("test-pdfs", "pdfjs", fixture)));

        using var doc = PdfDocument.Open(path!);
        using var excise = new SkiaRenderer().RenderPage(
            doc.GetPage(1), new RenderOptions { Dpi = Dpi, BackgroundColor = SKColors.White });
        using var mutool = MutoolReferenceRenderer.RenderPage(path!, 1, Dpi);
        mutool.Should().NotBeNull($"mutool should render {fixture}");

        using var aligned = DifferentialMetrics.ResizeMatch(excise, mutool!.Width, mutool.Height);
        var report = DifferentialMetrics.Compare(aligned, mutool);
        _out.WriteLine($"{fixture}: differing {report.DifferingPixelFraction:P3}, MAE {report.MeanAbsoluteError:F2}");
        return report;
    }
}
