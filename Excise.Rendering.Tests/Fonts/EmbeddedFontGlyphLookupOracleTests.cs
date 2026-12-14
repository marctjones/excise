using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Rendering.Fonts;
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

    [Fact]
    public void TrueType_LocaNotInGlyphOrder_DrawsEveryOutline()
    {
        // #2179: the CIDFontType2 program's loca runs backwards for most glyphs,
        // and the backend read those as empty: "p r ti g ..." for
        // "Operating Account Consolidated Statement". Before: 2.5% of pixels
        // differ, MAE 5.4. After: 0.16%, MAE 1.6.
        var report = CompareWithMutool("issue11131_reduced.pdf");
        report.DifferingPixelFraction.Should().BeLessThan(0.01,
            "every glyph the CID font names must be drawn");
    }

    [Fact]
    public void TrueType_WithoutCmap_FindsGlyphsByPostName()
    {
        // #2177: no cmap, so every code drew .notdef. The WinAnsi names of the
        // four codes are in the post table. Before: 1.4% of pixels differ,
        // MAE 2.8. After: 0.02%, MAE 0.3.
        var report = CompareWithMutool("TrueType_without_cmap.pdf");
        report.DifferingPixelFraction.Should().BeLessThan(0.005,
            "the glyphs must be found by name through post");
    }

    [Fact]
    public void LocaRepair_LeavesAWellFormedFontAlone_AndOrdersABrokenOne()
    {
        var path = TestRepoLayout.FindFile("test-pdfs", "pdfjs", "issue11131_reduced.pdf");
        Assert.SkipWhen(path == null, TestRepoLayout.AbsenceReason("pdf.js fixture", Path.Combine("test-pdfs", "pdfjs", "issue11131_reduced.pdf")));
        var program = EmbeddedFontFile2(path!);

        var repaired = TrueTypeLocaRepair.TryRepair(program);
        repaired.Should().NotBeNull("this program's loca is not in glyph order");
        TrueTypeLocaRepair.TryRepair(repaired!).Should().BeNull("the repaired program is well formed");
    }

    private static byte[] EmbeddedFontFile2(string path)
    {
        using var doc = PdfDocument.Open(path);
        var pending = new Stack<PdfObject>();
        var seen = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        pending.Push(doc.GetPage(1).Resources!);
        while (pending.Count > 0)
        {
            var obj = doc.Resolve(pending.Pop());
            if (!seen.Add(obj)) continue;
            if (obj is PdfDictionary dict)
            {
                if (dict.GetOptional("FontFile2") is { } ff2 && doc.Resolve(ff2) is PdfStream stream)
                    return stream.DecodedData;
                foreach (var value in dict.Values) pending.Push(value);
            }
            else if (obj is PdfArray array)
            {
                foreach (var item in array) pending.Push(item);
            }
        }
        throw new InvalidOperationException("no /FontFile2 in the fixture");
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
