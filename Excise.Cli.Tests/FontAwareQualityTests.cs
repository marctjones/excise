using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using SkiaSharp;
using Xunit;
using RenderProgram = Excise.RenderTools.Program;

namespace Excise.Cli.Tests;

/// <summary>
/// The font-aware page verdict (#2189 phase 2). Glyphs are drawn as bars inside fixed cells, so
/// a "different font" (same place and weight, other shape), a displaced glyph (#2195), a squeezed
/// glyph (#2196) and a wrong text colour each have a verdict set by construction.
/// </summary>
public class FontAwareQualityTests
{
    private const int W = 200, H = 160;
    private const int CellW = 20, CellTop = 50, CellBottom = 80;

    private static readonly RenderProgram.PixelBox[] Cells =
        [.. Enumerable.Range(0, 6).Select(i => new RenderProgram.PixelBox(20 + i * 26, CellTop, 20 + i * 26 + CellW, CellBottom))];

    private delegate void GlyphPainter(SKCanvas canvas, RenderProgram.PixelBox cell, SKPaint paint);

    // The references' glyph: one bar, 6 px wide, centred in the cell.
    private static void Bar(SKCanvas c, RenderProgram.PixelBox cell, SKPaint p)
        => c.DrawRect(cell.Left + 7, cell.Top + 3, 6, 24, p);

    // Another font's glyph: same centre and the same ink, a different shape (two thin bars).
    private static void TwoBars(SKCanvas c, RenderProgram.PixelBox cell, SKPaint p)
    {
        c.DrawRect(cell.Left + 2, cell.Top + 3, 3, 24, p);
        c.DrawRect(cell.Left + 15, cell.Top + 3, 3, 24, p);
    }

    // #2195: the glyph drawn half a cell to the right of its /Widths position.
    private static void Shifted(SKCanvas c, RenderProgram.PixelBox cell, SKPaint p)
        => c.DrawRect(cell.Left + 17, cell.Top + 3, 6, 24, p);

    // #2196: the glyph squeezed to a sliver.
    private static void Squeezed(SKCanvas c, RenderProgram.PixelBox cell, SKPaint p)
        => c.DrawRect(cell.Left + 9, cell.Top + 3, 2, 24, p);

    private static SKBitmap Page(GlyphPainter glyph, SKColor text, SKColor? panel = null)
    {
        var bmp = new SKBitmap(new SKImageInfo(W, H, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.White);
        using var paint = new SKPaint { Color = text };
        foreach (var cell in Cells)
            glyph(canvas, cell, paint);
        using var panelPaint = new SKPaint { Color = panel ?? new SKColor(60, 120, 180) };
        canvas.DrawRect(20, 110, 150, 30, panelPaint);
        return bmp;
    }

    private static RenderProgram.GlyphCell[] Substituted =>
        [.. Cells.Select(c => new RenderProgram.GlyphCell(c, Substituted: true))];

    private static RenderProgram.GlyphCell[] Embedded =>
        [.. Cells.Select(c => new RenderProgram.GlyphCell(c, Substituted: false))];

    private static RenderProgram.CorpusScanEntry Judge(SKBitmap excise, IReadOnlyList<RenderProgram.GlyphCell>? glyphs)
    {
        using var r1 = Page(Bar, SKColors.Black);
        using var r2 = Page(Bar, SKColors.Black);
        var oracles = new (string, SKBitmap?)[] { ("mutool", r1), ("pdfium", r2) };
        var entry = new RenderProgram.CorpusScanEntry();
        RenderProgram.ApplyPerceptualMetrics(entry, excise, oracles);
        RenderProgram.ApplyFontAwareMetrics(entry, excise, oracles, glyphs);
        return entry;
    }

    [Fact]
    public void AnotherFontAtTheSamePositions_IsFontSubstitution()
    {
        using var excise = Page(TwoBars, SKColors.Black);

        var entry = Judge(excise, Substituted);

        entry.perceptualStatus.Should().Contain("INK", "the pixel measure sees a different glyph shape");
        entry.fontAwareStatus.Should().Be("FONT_SUBSTITUTION");
        entry.glyphPlacementBest.Should().Be(0);
    }

    [Fact]
    public void GlyphsDrawnAwayFromTheirCells_AreAPlacementDefect()
    {
        using var excise = Page(Shifted, SKColors.Black);

        Judge(excise, Substituted).fontAwareStatus.Should().Contain("GLYPH_PLACEMENT_DIFF");
    }

    [Fact]
    public void SqueezedGlyphs_AreAPlacementDefect()
    {
        using var excise = Page(Squeezed, SKColors.Black);

        Judge(excise, Substituted).fontAwareStatus.Should().Contain("GLYPH_PLACEMENT_DIFF");
    }

    [Fact]
    public void WrongTextColour_IsStillFlagged()
    {
        // Masking the text out of the colour measure must not hide a wrong text colour (#2193's
        // blue links).
        using var excise = Page(Bar, new SKColor(30, 60, 200));

        Judge(excise, Substituted).fontAwareStatus.Should().Contain("TEXT_COLOUR_DIFF");
    }

    [Fact]
    public void ThinnerBlackText_IsNotAColourDifference()
    {
        // A lighter system Courier and a heavy URW Courier average to different greys; both are
        // black text (producingoss p226).
        using var excise = Page(Bar, new SKColor(110, 110, 110));

        Judge(excise, Substituted).fontAwareStatus.Should().NotContain("TEXT_COLOUR");
    }

    [Theory]
    [InlineData(0, 0, 0, 30, 60, 200, true)]       // black vs blue
    [InlineData(30, 60, 200, 120, 150, 240, false)] // the same blue, thinner stroke
    [InlineData(0, 0, 0, 120, 120, 120, false)]     // black vs grey
    [InlineData(200, 30, 30, 30, 60, 200, true)]    // red vs blue
    public void HuesDiffer_IgnoresLightness(int r1, int g1, int b1, int r2, int g2, int b2, bool differ)
    {
        RenderProgram.HuesDiffer(RenderProgram.SrgbToLab(r1, g1, b1), RenderProgram.SrgbToLab(r2, g2, b2))
            .Should().Be(differ);
    }

    [Fact]
    public void ColourDifferenceOutsideTheText_IsStillFlagged()
    {
        using var excise = Page(TwoBars, SKColors.Black, panel: new SKColor(150, 40, 60));

        Judge(excise, Substituted).fontAwareStatus.Should().Contain("COLOUR_DIFF").And.NotContain("TEXT_COLOUR");
    }

    [Fact]
    public void PageWithoutText_KeepsThePerceptualVerdict()
    {
        using var excise = Page(TwoBars, SKColors.Black);

        var entry = Judge(excise, []);

        entry.fontAwareStatus.Should().Be(entry.perceptualStatus);
        entry.glyphCells.Should().Be(0);
    }

    [Fact]
    public void EmbeddedGlyphsDrawnAwayFromTheirCells_AreAPlacementDefect()
    {
        // #2195: embedded fonts drawn at the program's own widths instead of /Widths.
        using var excise = Page(Shifted, SKColors.Black);

        Judge(excise, Embedded).fontAwareStatus.Should().Contain("GLYPH_PLACEMENT_DIFF");
    }

    [Fact]
    public void EmbeddedTextIsNotMasked_SoAWrongShapeIsNotExcusedAsSubstitution()
    {
        // The PDF supplied the glyph, so a different shape is excise's error, not a font choice.
        using var excise = Page(TwoBars, SKColors.Black);

        var entry = Judge(excise, Embedded);

        entry.fontAwareStatus.Should().Contain("INK_DIFF").And.NotBe("FONT_SUBSTITUTION");
        entry.substituteFontGlyphs.Should().Be(0);
    }

    [Fact]
    public void MutoolCharBoxes_AreParsedAndOnlySubstitutedFontsKept()
    {
        const string xml = """
            <?xml version="1.0"?>
            <document filename="x.pdf">
            <page id="page1" width="200" height="50">
            <block bbox="10 16 60 34"><line bbox="10 16 60 34" wmode="0" dir="1 0" flags="0" text="Ab c">
            <font name="Times-Roman" size="20">
            <char c="A" quad="10 16 23 16 10 30 23 30" x="10" y="30" color="#000000"/>
            <char c=" " quad="23 29 28 29 23 30 28 30" x="23" y="30" color="#000000"/>
            </font>
            <font name="ABCDEF+Embedded" size="20">
            <char c="b" quad="28 16 38 16 28 30 38 30" x="28" y="30" color="#000000"/>
            </font>
            </line></block>
            </page>
            </document>
            """;

        var page = MutoolTextExtractor.ParseCharBoxes(xml)!;
        page.Width.Should().Be(200);
        page.Chars.Should().HaveCount(3);
        page.Chars[0].Should().Be(new MutoolCharBox("A", "Times-Roman", 10, 16, 23, 30, 20, 30));

        // At 144 dpi (scale 2): every non-space character; across, the advance padded by 0.15 em;
        // up and down, 0.95 em above and 0.3 em below the baseline. Only Times-Roman is substituted.
        var cells = RenderProgram.GlyphCells(page, new HashSet<string> { "Times-Roman" }, 400, 100)!;
        cells.Should().HaveCount(2);
        cells[0].Should().Be(new RenderProgram.GlyphCell(new RenderProgram.PixelBox(14, 22, 52, 72), Substituted: true));
        cells[1].Substituted.Should().BeFalse("ABCDEF+Embedded carries a font program");
    }

    [Fact]
    public void SubstitutedFontNames_AreTheFontsWithoutAProgram_IncludingThoseInForms()
    {
        using var doc = PdfDocument.Open(BuildFontFixture());

        var names = RenderProgram.SubstitutedFontNames(doc.GetPage(1));

        names.Should().BeEquivalentTo(["Helvetica", "Times-Roman"],
            "Helvetica on the page and Times-Roman in a form are not embedded; the TrueType face is, and Type3 always is");
    }

    private static byte[] BuildFontFixture()
    {
        var objects = new[]
        {
            "<</Type/Catalog/Pages 2 0 R>>",
            "<</Type/Pages/Kids[3 0 R]/Count 1>>",
            "<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 200]/Contents 4 0 R/Resources<</Font<</F1 5 0 R/F2 6 0 R/F3 9 0 R>>/XObject<</X1 8 0 R>>>>>>",
            "<</Length 0>>stream\n\nendstream",
            "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>",
            "<</Type/Font/Subtype/TrueType/BaseFont/ABCDEF+Embedded/FontDescriptor 7 0 R>>",
            "<</Type/FontDescriptor/FontName/ABCDEF+Embedded/FontFile2 10 0 R>>",
            "<</Type/XObject/Subtype/Form/BBox[0 0 10 10]/Resources<</Font<</T1 11 0 R>>>>/Length 0>>stream\n\nendstream",
            "<</Type/Font/Subtype/Type3/BaseFont/Glyphs/FontBBox[0 0 1 1]/FontMatrix[1 0 0 1 0 0]/CharProcs<<>>/Encoding<</Differences[]>>/FirstChar 0/LastChar 0/Widths[0]>>",
            "<</Length 1>>stream\nx\nendstream",
            "<</Type/Font/Subtype/Type1/BaseFont/Times-Roman>>",
        };
        var sb = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(sb.ToString()));
            sb.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = Encoding.ASCII.GetByteCount(sb.ToString());
        sb.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets)
            sb.Append($"{o:D10} 00000 n \n");
        sb.Append($"trailer<</Size {objects.Length + 1}/Root 1 0 R>>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }
}
