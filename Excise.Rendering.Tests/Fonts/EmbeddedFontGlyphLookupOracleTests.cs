using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.TestSupport;
using Excise.Rendering.Fonts;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Fonts;

/// <summary>
/// Embedded font programs whose glyphs excise could not find although every
/// reference renderer draws them (#2177, #2179, #2180, found re-measuring #2171;
/// #2232 and #2235 from the R1 flagged-page triage).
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
    public void CidFontType0_NonCidKeyedOpenTypeCff_DrawsThroughCidToGidMap()
    {
        // #2232: the signature widget's CIDFontType0 is an OpenType wrapper
        // around a name-keyed CFF, with a /CIDToGIDMap stream (CID 0x53 'S'
        // is glyph 52). Drawing CID as GID drew unrelated glyphs. Compared in
        // the widget only, the rest of the page matched before.
        // Before: 9.1% of widget pixels differ, MAE 17.9. After: 1.6%, MAE 2.8.
        var (excise, mutool) = RenderBoth("poppler", "unittestcases", "some-text-pgp_signed.pdf");
        using (excise)
        using (mutool)
        {
            var report = CompareRegion(excise, mutool, new SKRect(205, 188, 438, 308));
            report.DifferingPixelFraction.Should().BeLessThan(0.03,
                "\"Sune Vuorela\" and the Signed by block must be drawn from the glyphs the map selects");
            report.MeanAbsoluteError.Should().BeLessThan(4.0);
        }
    }

    [Fact]
    public void CidFontType0_NonCidKeyedOpenTypeCff_ExtractsThroughCidToGidMap()
    {
        // #2232, extraction side: no /ToUnicode, so the glyph names of the
        // glyphs the map selects are the text. pdftotext reads it; mutool
        // emits U+FFFD for this font, so it is no oracle here.
        OracleTools.Require(PdftotextTextExtractor.IsAvailable, "pdftotext not installed.");
        var path = TestRepoLayout.FindFile("test-pdfs", "poppler", "unittestcases", "some-text-pgp_signed.pdf");
        Assert.SkipWhen(path == null, TestRepoLayout.AbsenceReason("poppler fixture", Path.Combine("test-pdfs", "poppler", "unittestcases", "some-text-pgp_signed.pdf")));

        string text;
        using (var doc = PdfDocument.Open(path!))
            text = doc.GetPage(1).Text;
        var poppler = PdftotextTextExtractor.ExtractPage(path!, 1);
        poppler.Should().NotBeNull();

        Words(poppler!).Should().Contain(new[] { "Sune", "Vuorela", "Signed", "by:" });
        Words(text).Should().Equal(Words(poppler!), "excise must read the widget text as Poppler does");
    }

    [Fact]
    public void TrueType_LastGlyphRunsPastGlyf_IsStillDrawn()
    {
        // #2235: the Calibri subset's last loca entry is 2 bytes past the end
        // of glyf. The backend dropped that glyph, and the composite "8"
        // built from it drew nothing. Compared around the "8" (x 446.7): a
        // whole-page metric cannot see one missing digit.
        // Before: 4.9% of pixels differ, MAE 9.6. After: 2.3%, MAE 3.4.
        var (excise, mutool) = RenderBoth("pdfjs", "issue4398.pdf");
        using (excise)
        using (mutool)
        {
            var report = CompareRegion(excise, mutool, new SKRect(440, 64, 460, 84));
            report.DifferingPixelFraction.Should().BeLessThan(0.035,
                "the composite \"8\" must be drawn");
            report.MeanAbsoluteError.Should().BeLessThan(6.0);
        }
    }

    [Fact]
    public void LocaRepair_ClampsTheLastGlyphToGlyf_LikeFreeType()
    {
        var path = TestRepoLayout.FindFile("test-pdfs", "pdfjs", "issue4398.pdf");
        Assert.SkipWhen(path == null, TestRepoLayout.AbsenceReason("pdf.js fixture", Path.Combine("test-pdfs", "pdfjs", "issue4398.pdf")));
        var program = EmbeddedFontFile2(path!);

        var repaired = TrueTypeLocaRepair.TryRepair(program);
        repaired.Should().NotBeNull("the last loca entry lies past the end of glyf");
        TrueTypeLocaRepair.TryRepair(repaired!).Should().BeNull("the repaired program is well formed");

        // Glyph 26 started at 7406 and claimed to end at 7996 in a 7994-byte
        // glyf: FreeType keeps its first 588 bytes (tt_face_get_location).
        var before = GlyphLengths(program);
        var after = GlyphLengths(repaired!);
        after.Should().HaveCount(before.Length);
        after[^1].Should().BeInRange(588, 591, "the clamped glyph, padded to 4 bytes");
        after[..^1].Select((len, gid) => len - before[gid]).Should().OnlyContain(d => d >= 0 && d < 4,
            "every other glyph is copied whole, padded to 4 bytes");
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
        var (excise, mutool) = RenderBoth("pdfjs", fixture);
        using (excise)
        using (mutool)
        {
            var report = DifferentialMetrics.Compare(excise, mutool);
            _out.WriteLine($"{fixture}: differing {report.DifferingPixelFraction:P3}, MAE {report.MeanAbsoluteError:F2}");
            return report;
        }
    }

    /// <summary>Page 1 from excise, resized to mutool's raster, and from mutool.</summary>
    private static (SKBitmap Excise, SKBitmap Mutool) RenderBoth(params string[] relative)
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed.");
        var segments = new[] { "test-pdfs" }.Concat(relative).ToArray();
        var path = TestRepoLayout.FindFile(segments);
        Assert.SkipWhen(path == null, TestRepoLayout.AbsenceReason("corpus fixture", Path.Combine(segments)));

        using var doc = PdfDocument.Open(path!);
        using var excise = new SkiaRenderer().RenderPage(
            doc.GetPage(1), new RenderOptions { Dpi = Dpi, BackgroundColor = SKColors.White });
        var mutool = MutoolReferenceRenderer.RenderPage(path!, 1, Dpi);
        mutool.Should().NotBeNull($"mutool should render {relative[^1]}");
        return (DifferentialMetrics.ResizeMatch(excise, mutool!.Width, mutool.Height), mutool);
    }

    /// <summary>Compares the region <paramref name="points"/> (PDF points from the top-left).</summary>
    private DifferentialReport CompareRegion(SKBitmap excise, SKBitmap mutool, SKRect points)
    {
        var scale = Dpi / 72f;
        var pixels = SKRectI.Round(new SKRect(points.Left * scale, points.Top * scale, points.Right * scale, points.Bottom * scale));
        using var a = new SKBitmap();
        using var b = new SKBitmap();
        excise.ExtractSubset(a, pixels).Should().BeTrue();
        mutool.ExtractSubset(b, pixels).Should().BeTrue();
        var report = DifferentialMetrics.Compare(a, b);
        _out.WriteLine($"region {pixels}: differing {report.DifferingPixelFraction:P3}, MAE {report.MeanAbsoluteError:F2}");
        return report;
    }

    private static string[] Words(string text) =>
        text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Each glyph's byte length from a TrueType program's loca.</summary>
    private static long[] GlyphLengths(byte[] font)
    {
        int Table(string tag)
        {
            var numTables = (font[4] << 8) | font[5];
            for (int i = 0; i < numTables; i++)
            {
                var rec = 12 + i * 16;
                if (System.Text.Encoding.ASCII.GetString(font, rec, 4) == tag)
                    return (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(rec + 8));
            }
            throw new InvalidOperationException($"no {tag} table");
        }

        var head = Table("head");
        var maxp = Table("maxp");
        var loca = Table("loca");
        var longFormat = font[head + 51] != 0 || font[head + 50] != 0;
        var numGlyphs = (font[maxp + 4] << 8) | font[maxp + 5];
        long Offset(int i) => longFormat
            ? System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(loca + i * 4))
            : ((font[loca + i * 2] << 8) | font[loca + i * 2 + 1]) * 2L;
        return Enumerable.Range(0, numGlyphs).Select(g => Offset(g + 1) - Offset(g)).ToArray();
    }
}
