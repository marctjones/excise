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
