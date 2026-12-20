using System.Linq;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Differential.Imaging;

/// <summary>
/// #2207: a non-embedded CIDFont's CIDs index the original font, not the
/// substitute excise draws with. issue2840 (Identity-H "Arial,Bold", Cyrillic,
/// codes are Arial glyph IDs) drew nothing; issue2128r (GBK-EUC-H, Adobe-GB1,
/// Chinese) drew a few arbitrary Latin glyphs. Each code now goes to Unicode
/// (ToUnicode, else the registered Adobe-GB1-UCS2 map) and is drawn in a face
/// that has it.
/// </summary>
public class NonEmbeddedCidFontGlyphTests
{
    private const int Dpi = 150;
    private const int GridSize = 16;

    public static TheoryData<string, bool> Fixtures => new()
    {
        { "issue2840.pdf", false },  // Identity-H + ToUnicode, Cyrillic
        { "issue2128r.pdf", true },  // GBK-EUC-H, Adobe-GB1, Chinese
    };

    /// <summary>
    /// A non-embedded Identity-H Helvetica whose /ToUnicode maps code 1 to "l".
    /// Drawn through Unicode it is a tall thin stem (Helvetica's l is 718 units
    /// high, about 34pt at 48pt); drawn as glyph index 1 (the old route) it is
    /// .null in Helvetica and Liberation alike, so nothing.
    /// </summary>
    [Fact]
    [Trait("Kind", "Unit")]
    public void IdentityH_ToUnicode_DrawsTheMappedCharacter()
    {
        const string toUnicode =
            "/CIDInit /ProcSet findresource begin 12 dict begin begincmap /CMapName /T def /CMapType 2 def\n" +
            "1 begincodespacerange <0000> <FFFF> endcodespacerange\n" +
            "1 beginbfchar <0001> <006C> endbfchar\n" +
            "endcmap CMapName currentdict /CMap defineresource pop end end\n";
        const string content = "BT /F1 48 Tf 100 600 Td <0001> Tj ET\n";
        var pdf = BuildPdf(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>",
            $"<< /Length {content.Length} >>\nstream\n{content}endstream",
            "<< /Type /Font /Subtype /Type0 /BaseFont /Helvetica /Encoding /Identity-H /DescendantFonts [6 0 R] /ToUnicode 7 0 R >>",
            "<< /Type /Font /Subtype /CIDFontType2 /BaseFont /Helvetica /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /DW 222 /FontDescriptor 8 0 R >>",
            $"<< /Length {toUnicode.Length} >>\nstream\n{toUnicode}endstream",
            "<< /Type /FontDescriptor /FontName /Helvetica /Flags 32 /FontBBox [0 -207 1000 718] /ItalicAngle 0 /Ascent 718 /Descent -207 /CapHeight 718 /StemV 88 >>");

        using var doc = PdfDocument.Open(pdf);
        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1), new RenderOptions { Dpi = Dpi, BackgroundColor = SKColors.White });

        int minX = int.MaxValue, maxX = -1, minY = int.MaxValue, maxY = -1;
        for (var y = 0; y < bitmap.Height; y++)
            for (var x = 0; x < bitmap.Width; x++)
            {
                var p = bitmap.GetPixel(x, y);
                if (Math.Min(p.Red, Math.Min(p.Green, p.Blue)) >= 160) continue;
                minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
                minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
            }

        maxX.Should().BeGreaterThan(-1, "the mapped character must draw");
        var heightPt = (maxY - minY + 1) * 72.0 / Dpi;
        var widthPt = (maxX - minX + 1) * 72.0 / Dpi;
        heightPt.Should().BeInRange(28, 40, "an l is about 34pt tall at 48pt");
        widthPt.Should().BeLessThan(10, "an l is a single thin stem");
    }

    private static byte[] BuildPdf(params string[] objects)
    {
        var sb = new System.Text.StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(sb.Length);
            sb.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = sb.Length;
        sb.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) sb.Append($"{o:D10} 00000 n \n");
        sb.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return System.Text.Encoding.Latin1.GetBytes(sb.ToString());
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    [Trait("Kind", "Oracle")]
    public void NonEmbeddedCidText_InkMatchesMutool(string fixture, bool needsCjkFace)
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        var pdf = TestRepoLayout.FindFile("test-pdfs", "pdfjs", fixture);
        Assert.SkipWhen(pdf == null, $"pdf.js {fixture} is not present locally.");
        Assert.SkipWhen(needsCjkFace && SKFontManager.Default.MatchCharacter(null, SKFontStyle.Normal, ["zh-Hans"], 0x4E2D) == null,
            "this machine has no Simplified Chinese face to substitute with.");

        using var doc = PdfDocument.Open(pdf!);
        using var ours = new SkiaRenderer().RenderPage(
            doc.GetPage(1), new RenderOptions { Dpi = Dpi, BackgroundColor = SKColors.White });
        using var reference = MutoolReferenceRenderer.RenderPage(pdf!, 1, Dpi);
        reference.Should().NotBeNull();

        // Per character cell (mutool's structured text, not excise's), compare
        // the glyph's SHAPE: a 16x16 coverage grid, correlated. Measured: the
        // same character in two substitute faces correlates 0.61-0.98 (bold
        // Cyrillic in different faces is the low end); CIDs drawn as glyph
        // indices leave 0% (Cyrillic, blank) and 65% (Chinese, arbitrary CJK
        // glyphs) of cells at 0.6 or above.
        var stext = MutoolTextExtractor.ParseCharBoxes(MutoolTextExtractor.ExtractStext(pdf!, 1, null)!)!;
        var cells = stext.Chars.Where(c => !string.IsNullOrWhiteSpace(c.Text)).ToList();
        cells.Should().NotBeEmpty();
        var matching = cells.Count(c => ShapeCorrelation(ours, reference!, c) >= 0.6);
        ((double)matching / cells.Count).Should().BeGreaterThanOrEqualTo(0.9,
            $"{matching} of {cells.Count} glyphs have the reference's shape");
    }

    private static double ShapeCorrelation(SKBitmap a, SKBitmap b, MutoolCharBox cell)
    {
        var ga = Grid(a, cell);
        var gb = Grid(b, cell);
        double ma = ga.Average(), mb = gb.Average(), num = 0, da = 0, db = 0;
        for (var i = 0; i < ga.Length; i++)
        {
            num += (ga[i] - ma) * (gb[i] - mb);
            da += (ga[i] - ma) * (ga[i] - ma);
            db += (gb[i] - mb) * (gb[i] - mb);
        }
        return da == 0 || db == 0 ? 0 : num / Math.Sqrt(da * db);
    }

    private static double[] Grid(SKBitmap bitmap, MutoolCharBox cell)
    {
        var scale = Dpi / 72.0;
        int x0 = (int)(cell.Left * scale), x1 = (int)Math.Ceiling(cell.Right * scale);
        int y0 = (int)(cell.Top * scale), y1 = (int)Math.Ceiling(cell.Bottom * scale);
        var grid = new double[GridSize * GridSize];
        for (var y = Math.Max(0, y0); y < Math.Min(bitmap.Height, y1); y++)
            for (var x = Math.Max(0, x0); x < Math.Min(bitmap.Width, x1); x++)
            {
                var p = bitmap.GetPixel(x, y);
                var gx = Math.Min(GridSize - 1, (x - x0) * GridSize / Math.Max(1, x1 - x0));
                var gy = Math.Min(GridSize - 1, (y - y0) * GridSize / Math.Max(1, y1 - y0));
                grid[gy * GridSize + gx] += 255 - Math.Min(p.Red, Math.Min(p.Green, p.Blue));
            }
        return grid;
    }
}
