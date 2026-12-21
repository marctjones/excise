using AwesomeAssertions;
using Excise.Core.Document;
using Excise.ReferenceTools;
using Excise.Core.Tests.Content;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Fonts;

/// <summary>
/// #2386 step 3: the renderer takes the page's text position (text matrix and line
/// matrix) from the shared content-stream walker, the state machine text extraction and
/// redaction already use (#992). These fixtures drive every text-positioning operator and
/// every state the walker's advance reads, and compare where the ink lands with MuPDF.
/// A gate that compares excise to excise cannot see a defect both hold, so the target is
/// the independent renderer, not the previous build.
/// </summary>
[Trait("Kind", "Oracle")]
public sealed class PageTextPositionOracleTests : IDisposable
{
    private const int Dpi = 72;

    // MuPDF draws Nimbus Sans for Helvetica and for a substituted sans face; the
    // ink edges of the same glyph differ by up to a pixel at 72 dpi.
    private const int Tolerance = 2;
    private readonly List<string> _temp = new();

    [Fact]
    public void WordsLandWhereMuPdfDrawsThem()
    {
        const string fixture = "positioning-operators";
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");

        var bytes = Build(fixture);
        var path = Write(bytes);

        using var mutool = MutoolReferenceRenderer.RenderPage(path, 1, Dpi);
        using var doc = PdfDocument.Open(bytes);
        using var excise = new SkiaRenderer().RenderPage(doc.GetPage(1),
            new RenderOptions { Dpi = Dpi, BackgroundColor = SKColors.White });
        mutool.Should().NotBeNull();

        var expected = Layout(mutool!);
        var actual = Layout(excise);
        actual.Should().HaveCount(expected.Count, $"{fixture}: MuPDF draws {expected.Count} lines of text");
        for (var i = 0; i < expected.Count; i++)
        {
            var (top, bottom, starts) = expected[i];
            var (aTop, aBottom, aStarts) = actual[i];
            Math.Abs(aTop - top).Should().BeLessThanOrEqualTo(Tolerance, $"{fixture} line {i} top");
            Math.Abs(aBottom - bottom).Should().BeLessThanOrEqualTo(Tolerance, $"{fixture} line {i} bottom");
            aStarts.Should().HaveCount(starts.Count,
                $"{fixture} line {i}: word starts excise [{string.Join(", ", aStarts)}], MuPDF [{string.Join(", ", starts)}]");
            for (var w = 0; w < starts.Count; w++)
                Math.Abs(aStarts[w] - starts[w]).Should().BeLessThanOrEqualTo(Tolerance,
                    $"{fixture} line {i} word {w}: excise [{string.Join(", ", aStarts)}], MuPDF [{string.Join(", ", starts)}]");
        }
    }

    /// <summary>
    /// A non-embedded, non-standard font with no /Widths (pdf.js issue18099_reduced). Its
    /// glyphs are drawn in whatever face each reader substitutes, so ink cannot be compared;
    /// where each string STARTS is the walker's advance, which the renderer now follows.
    /// Helvetica's AFM and MuPDF's Nimbus Sans differ by about 1 pt per word at 20 pt; the
    /// walker's old flat 600 width put the third string 25 pt right of MuPDF's.
    /// </summary>
    [Fact]
    public void SubstitutedFaceStringsStartWhereMuPdfPlacesThem()
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");

        var bytes = ContentStreamFixture.Build(
            "BT /F1 20 Tf 10 40 Td (Hello) Tj (World) Tj (Again) Tj ET\n",
            fontObject: "5 0 obj\n<< /Type /Font /Subtype /TrueType /BaseFont /Tahoma /FirstChar 32 /LastChar 255 >>\nendobj\n");
        var mutool = Excise.Rendering.Verification.MutoolGlyphPositions.ExtractPage(Write(bytes), 1);
        mutool.Should().NotBeNull();
        using var doc = PdfDocument.Open(bytes);
        var walker = ContentStreamFixture.ExtractLetters(doc.GetPage(1)).OrderBy(l => l.StartX).ToList();

        foreach (var start in new[] { 5, 10 })
        {
            var expected = mutool![start];
            walker[start].Value.Should().Be(expected.Char);
            walker[start].StartX.Should().BeApproximately(expected.X, 3,
                $"'{expected.Char}' starts a string; MuPDF puts it at x {expected.X:F2}");
        }
    }

    /// <summary>
    /// #2386 step 4: inside a string, each glyph is drawn at the pen the walker gives it. A
    /// non-embedded Monaco with no /Widths drew at its system substitute's own advances, so
    /// the glyphs drifted 4 px from MuPDF's by the end of a short string; the walker prices
    /// the font as the face MuPDF substitutes. Glyph shapes differ between the substitutes,
    /// so compare where each glyph's ink is centred, not its edges.
    /// </summary>
    [Fact]
    public void GlyphsInsideAStringAreCentredWhereMuPdfDrawsThem()
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");

        var bytes = ContentStreamFixture.Build(
            "BT /F1 30 Tf 10 30 Td (i l i W i l i W) Tj ET\n",
            fontObject: "5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Monaco >>\nendobj\n",
            extraPageEntries: "/CropBox [0 0 300 100]");
        using var mutool = MutoolReferenceRenderer.RenderPage(Write(bytes), 1, Dpi);
        using var doc = PdfDocument.Open(bytes);
        using var excise = new SkiaRenderer().RenderPage(doc.GetPage(1),
            new RenderOptions { Dpi = Dpi, BackgroundColor = SKColors.White });
        mutool.Should().NotBeNull();

        var expected = GlyphCentres(mutool!);
        var actual = GlyphCentres(excise);
        actual.Should().HaveCount(expected.Count);
        for (var i = 0; i < expected.Count; i++)
            Math.Abs(actual[i] - expected[i]).Should().BeLessThanOrEqualTo(Tolerance,
                $"glyph {i}: excise [{string.Join(", ", actual)}], MuPDF [{string.Join(", ", expected)}]");
    }

    /// <summary>
    /// Text inside a form XObject (#2386 step 5): the walker enters the form with its
    /// /Matrix and /Resources (§8.10.1) and lays out its strings, as it does the page's.
    /// The form draws at half scale with a 60 pt font, so each glyph must land where
    /// MuPDF draws the same string at 30 pt.
    /// </summary>
    [Fact]
    public void GlyphsInsideAFormAreCentredWhereMuPdfDrawsThem()
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");

        const string formContent = "BT /F1 60 Tf 0 0 Td (i l i W i l i W) Tj ET";
        var bytes = ContentStreamFixture.Build(
            "/Fm Do\n",
            fontObject: "5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Monaco >>\nendobj\n",
            extraObjects:
                "6 0 obj\n<< /Type /XObject /Subtype /Form /BBox [0 0 600 120] /Matrix [0.5 0 0 0.5 10 30] "
                + $"/Resources << /Font << /F1 5 0 R >> >> /Length {formContent.Length} >>\nstream\n{formContent}\nendstream\nendobj\n",
            extraResources: "/XObject << /Fm 6 0 R >>",
            extraPageEntries: "/CropBox [0 0 300 100]");
        using var mutool = MutoolReferenceRenderer.RenderPage(Write(bytes), 1, Dpi);
        using var doc = PdfDocument.Open(bytes);
        using var excise = new SkiaRenderer().RenderPage(doc.GetPage(1),
            new RenderOptions { Dpi = Dpi, BackgroundColor = SKColors.White });
        mutool.Should().NotBeNull();

        var expected = GlyphCentres(mutool!);
        var actual = GlyphCentres(excise);
        expected.Should().HaveCount(8, "MuPDF draws the form's eight glyphs");
        actual.Should().HaveCount(expected.Count);
        for (var i = 0; i < expected.Count; i++)
            Math.Abs(actual[i] - expected[i]).Should().BeLessThanOrEqualTo(Tolerance,
                $"glyph {i}: excise [{string.Join(", ", actual)}], MuPDF [{string.Join(", ", expected)}]");
    }

    /// <summary>
    /// A TJ array whose strings include empty ones: the walker reports an empty string as a
    /// run of no glyphs, which the renderer never draws, so the runs must still pair up
    /// with the strings that are drawn, each starting after its adjustment.
    /// </summary>
    [Fact]
    public void TjWithEmptyStringsPlacesEachStringWhereMuPdfDoes()
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");

        var bytes = ContentStreamFixture.Build(
            "BT /F1 30 Tf 10 30 Td [() -2000 (H) () (I) -500 () (HI) ()] TJ (I) Tj ET\n",
            extraPageEntries: "/CropBox [0 0 300 100]");
        using var mutool = MutoolReferenceRenderer.RenderPage(Write(bytes), 1, Dpi);
        using var doc = PdfDocument.Open(bytes);
        using var excise = new SkiaRenderer().RenderPage(doc.GetPage(1),
            new RenderOptions { Dpi = Dpi, BackgroundColor = SKColors.White });
        mutool.Should().NotBeNull();

        var expected = GlyphCentres(mutool!);
        var actual = GlyphCentres(excise);
        actual.Should().HaveCount(expected.Count);
        for (var i = 0; i < expected.Count; i++)
            Math.Abs(actual[i] - expected[i]).Should().BeLessThanOrEqualTo(Tolerance,
                $"glyph {i}: excise [{string.Join(", ", actual)}], MuPDF [{string.Join(", ", expected)}]");
    }

    /// <summary>
    /// A Type 3 glyph whose CharProc shows text of its own, inside a page TJ of several
    /// strings. The CharProc's string must not claim the walker's layout of the page's next
    /// string: when it did, the nested "I" moved to that string's start and every later page
    /// string lost its place, drawing the second and third glyphs 90 pt right of MuPDF's.
    /// </summary>
    [Fact]
    public void TextInsideAType3GlyphDoesNotTakeThePagesStringLayout()
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");

        const string charProc = "1000 0 d0 BT /F2 800 Tf 0 0 Td (I) Tj ET";
        var bytes = ContentStreamFixture.Build(
            "BT /F1 30 Tf 10 30 Td [(a) -1000 (a) -2000 (a)] TJ ET\n",
            fontObject:
                "5 0 obj\n<< /Type /Font /Subtype /Type3 /FontBBox [0 0 1000 1000] /FontMatrix [0.001 0 0 0.001 0 0] "
                + "/CharProcs << /a 7 0 R >> /Encoding << /Type /Encoding /Differences [97 /a] >> "
                + "/FirstChar 97 /LastChar 97 /Widths [1000] /Resources << /Font << /F2 6 0 R >> >> >>\nendobj\n",
            extraObjects:
                "6 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n"
                + $"7 0 obj\n<< /Length {charProc.Length} >>\nstream\n{charProc}\nendstream\nendobj\n",
            extraPageEntries: "/CropBox [0 0 300 100]");
        using var mutool = MutoolReferenceRenderer.RenderPage(Write(bytes), 1, Dpi);
        using var doc = PdfDocument.Open(bytes);
        using var excise = new SkiaRenderer().RenderPage(doc.GetPage(1),
            new RenderOptions { Dpi = Dpi, BackgroundColor = SKColors.White });
        mutool.Should().NotBeNull();

        var expected = GlyphCentres(mutool!);
        var actual = GlyphCentres(excise);
        actual.Should().HaveCount(expected.Count);
        for (var i = 0; i < expected.Count; i++)
            Math.Abs(actual[i] - expected[i]).Should().BeLessThanOrEqualTo(Tolerance,
                $"glyph {i}: excise [{string.Join(", ", actual)}], MuPDF [{string.Join(", ", expected)}]");
    }

    /// <summary>
    /// Vertical writing (§9.7.4.3) keeps the renderer's own advance until the walker's
    /// vertical pens are wired in: each glyph still draws below the one before, by its /W2
    /// displacement. MuPDF substitutes no glyphs for this non-embedded Identity-V font, so
    /// the check is the spec's: 1500/1000 · 20 pt = 30 px between glyph tops at 72 dpi.
    /// </summary>
    [Fact]
    public void VerticalTextAdvancesDownByItsW2Displacement()
    {
        var bytes = ContentStreamFixture.Build(
            "BT /F1 20 Tf 50 280 Td <004800480048> Tj ET\n",
            fontObject: "5 0 obj\n<< /Type /Font /Subtype /Type0 /BaseFont /Parity /Encoding /Identity-V "
                + "/DescendantFonts [6 0 R] >>\nendobj\n",
            extraObjects: "6 0 obj\n<< /Type /Font /Subtype /CIDFontType2 /BaseFont /Parity "
                + "/CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> "
                + "/DW 1000 /W2 [72 72 -1500 500 880] >>\nendobj\n",
            extraPageEntries: "/CropBox [0 0 100 300]");
        using var doc = PdfDocument.Open(bytes);
        using var excise = new SkiaRenderer().RenderPage(doc.GetPage(1),
            new RenderOptions { Dpi = Dpi, BackgroundColor = SKColors.White });

        var inkRows = Enumerable.Range(0, excise.Height)
            .Where(y => Enumerable.Range(0, excise.Width).Any(x => excise.GetPixel(x, y).Red < 128)).ToList();
        var tops = Runs(inkRows, gap: 2).Select(r => r.Start).ToList();
        tops.Should().HaveCount(3, "three glyphs, one below the other");
        (tops[1] - tops[0]).Should().BeInRange(28, 32);
        (tops[2] - tops[1]).Should().BeInRange(28, 32);
    }

    private static List<double> GlyphCentres(SKBitmap bitmap)
    {
        var inkColumns = Enumerable.Range(0, bitmap.Width)
            .Where(x => Enumerable.Range(0, bitmap.Height).Any(y => bitmap.GetPixel(x, y).Red < 128)).ToList();
        return Runs(inkColumns, gap: 2).Select(r => (r.Start + r.End) / 2.0).ToList();
    }

    private static byte[] Build(string fixture) => fixture switch
    {
        // Tc, Tw (on the single-byte space), Tz, TL, T*, a TJ adjustment, ', ", Tm, Ts and Td.
        "positioning-operators" => ContentStreamFixture.Build(
            "BT /F1 12 Tf 1 Tc 4 Tw 90 Tz 20 TL 10 80 Td (Ab cd) Tj T* [(xy) -900 (ze)] TJ "
            + "(mo) ' 6 2 (qu ab) \" 1 0 0 1 150 20 Tm 3 Ts (rw) Tj 0 Ts 30 0 Td (kh) Tj ET\n",
            extraPageEntries: "/CropBox [0 0 300 100]"),

        _ => throw new ArgumentOutOfRangeException(nameof(fixture)),
    };

    private string Write(byte[] bytes)
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-2386-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, bytes);
        _temp.Add(path);
        return path;
    }

    /// <summary>Each band of inked rows, with the first column of every word-sized ink run in it.</summary>
    private static List<(int Top, int Bottom, List<int> Starts)> Layout(SKBitmap bitmap)
    {
        bool Dark(int x, int y) => bitmap.GetPixel(x, y).Red < 128;
        var inkRows = Enumerable.Range(0, bitmap.Height)
            .Where(y => Enumerable.Range(0, bitmap.Width).Any(x => Dark(x, y))).ToList();
        var result = new List<(int, int, List<int>)>();
        foreach (var (top, bottom) in Runs(inkRows, gap: 1))
        {
            var inkColumns = Enumerable.Range(0, bitmap.Width)
                .Where(x => Enumerable.Range(top, bottom - top + 1).Any(y => Dark(x, y))).ToList();
            result.Add((top, bottom, Runs(inkColumns, gap: 2).Select(r => r.Start).ToList()));
        }

        return result;
    }

    private static IEnumerable<(int Start, int End)> Runs(List<int> sorted, int gap)
    {
        if (sorted.Count == 0) yield break;
        var start = sorted[0];
        var previous = sorted[0];
        foreach (var value in sorted.Skip(1))
        {
            if (value - previous > gap)
            {
                yield return (start, previous);
                start = value;
            }

            previous = value;
        }

        yield return (start, previous);
    }

    public void Dispose()
    {
        foreach (var path in _temp)
        {
            try { File.Delete(path); }
            catch (IOException) { }
        }
    }
}
