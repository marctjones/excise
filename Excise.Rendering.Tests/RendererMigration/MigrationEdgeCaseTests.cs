using AwesomeAssertions;
using SkiaSharp;
using static Excise.Rendering.Tests.RendererMigration.MigrationFixture;
using Excise.TestSupport;

namespace Excise.Rendering.Tests.RendererMigration;

/// <summary>
/// The less common inputs on the paths #2386 moves: degenerate text matrices,
/// malformed Type 3 fonts, symbolic TrueType byte maps, registered CMaps,
/// deep form nesting and malformed annotation values. Each asserts what a
/// reader shows, mostly "the rest of the page still draws".
/// </summary>
[Trait("Kind", "Unit")]
public class MigrationEdgeCaseTests
{
    // ── text matrices ──────────────────────────────────────────────────────

    [Fact]
    public void ZeroWidthTextMatrix_DrawsNoGlyph_ButTheNextLineStillDraws()
    {
        // Tm [0 0 0 1]: the glyph is squashed to nothing and the advance has
        // no direction; the following Td/Tj on a sane matrix still draws.
        using var bmp = Render(TextPositioningMigrationTests.BoxFont(
            "BT /F1 10 Tf 0 0 0 1 50 50 Tm (AA) Tj 1 0 0 1 20 100 Tm (A) Tj ET"));
        Ink.IsBlack(Ink.At(bmp, 25, 105)).Should().BeTrue();
        Ink.Count(bmp).Should().BeLessThan(150);
    }

    [Fact]
    public void ZeroHeightVerticalTextMatrix_StillAdvancesWithoutDrawingOffPage()
    {
        var f = new MigrationFixture(200, 300);
        var font = f.AddIdentityType0(vertical: true);
        using var bmp = Render(f.Build($"/Font << /F1 {font} 0 R >>",
            "BT /F1 40 Tf 1 0 0 0 100 250 Tm <002C002C> Tj ET BT /F1 40 Tf 100 150 Td <002C> Tj ET"));
        Ink.Bounds(bmp)!.Value.Bottom.Should().BeGreaterThan(60, "the sane vertical run draws one glyph");
    }

    [Fact]
    public void SkewedTextMatrix_SlantsTheGlyphBox()
    {
        // Tm [1 0 1 1]: x shifts by y. The top of the 10 x 10 box is offset 10 right.
        using var bmp = Render(TextPositioningMigrationTests.BoxFont("BT /F1 10 Tf 1 0 1 1 50 50 Tm (A) Tj ET"));
        Ink.IsBlack(Ink.At(bmp, 52, 51)).Should().BeTrue();
        Ink.IsBlack(Ink.At(bmp, 52, 59)).Should().BeFalse("the top row starts at x = 59");
        Ink.IsBlack(Ink.At(bmp, 66, 59)).Should().BeTrue();
    }

    [Fact]
    public void ShowTextWithoutAFont_DrawsNothing_AndEmptyTJIsHarmless()
    {
        using var bmp = Render(TextPositioningMigrationTests.BoxFont(
            "BT 20 20 Td (A) Tj [] TJ [()] TJ /Missing 10 Tf (A) Tj ET BT /F1 10 Tf 20 100 Td () Tj (A) Tj ET"));
        // Showing text with no font set is an error the references handle
        // differently, so only the well-formed second object is pinned.
        Ink.RunStarts(bmp, 105).Should().Equal(20);
        Ink.Bounds(bmp, Ink.IsBlack, within: (0, 90, 200, 200)).Should().Be((20.0, 100.0, 30.0, 110.0));
    }

    // ── Type 3 malformations ───────────────────────────────────────────────

    [Fact]
    public void Type3CodeWithoutACharProc_AdvancesAndDrawsNothing()
    {
        // 'B' names /g1, which /CharProcs does not contain; 'C' is outside
        // /Differences entirely. Both advance by /Widths.
        var f = new MigrationFixture();
        var proc = f.AddStream("<< >>", TextPositioningMigrationTests.Square);
        var notAStream = f.Add("<< /Not (a stream) >>");
        var font = f.Add($"<< /Type /Font /Subtype /Type3 /FontBBox [0 0 1000 1000] /FontMatrix [0.001 0 0 0.001 0 0] " +
                         $"/CharProcs << /g0 {proc} 0 R /g2 {notAStream} 0 R >> /Encoding << /Differences [65 /g0 /g1 /g2] >> " +
                         "/FirstChar 65 /LastChar 68 /Widths [1500 1500 1500 1500] >>");
        using var bmp = Render(f.Build($"/Font << /F1 {font} 0 R >>", "BT /F1 10 Tf 20 100 Td (ABCDA) Tj ET"));
        Ink.RunStarts(bmp, 105).Should().Equal(20, 80);
    }

    [Fact]
    public void Type3FontWithStandardEncoding_FindsGlyphsByTheirStandardNames()
    {
        // No /Differences: code 65 is /A by the base encoding (§9.6.5.2).
        var f = new MigrationFixture();
        var proc = f.AddStream("<< >>", TextPositioningMigrationTests.Square);
        var font = f.Add($"<< /Type /Font /Subtype /Type3 /FontBBox [0 0 1000 1000] /FontMatrix [0.001 0 0 0.001 0 0] " +
                         $"/CharProcs << /A {proc} 0 R >> /Encoding /WinAnsiEncoding /FirstChar 65 /LastChar 65 /Widths [1000] >>");
        using var bmp = Render(f.Build($"/Font << /F1 {font} 0 R >>", "BT /F1 10 Tf 20 100 Td (AA) Tj ET"));
        Ink.Count(bmp).Should().Be(200);
    }

    [Theory]
    [InlineData("1500 0 d1 0 0 1000 1000 re f", "d1 with too few operands")]
    [InlineData("1500 0 0 0 0 0 d1 0 0 1000 1000 re f", "an all-zero d1 box")]
    [InlineData("1500 0 500 0 500 1000 d1 0 0 1000 1000 re f", "a zero-width d1 box")]
    [InlineData("0 0 1000 1000 re f", "no d0 or d1 at all")]
    [InlineData("1500 0 d0 0 0 1000 1000 re f ] ( >> BT", "trailing garbage")]
    public void MalformedType3GlyphDescriptions_StillPaintTheirMarks(string proc, string what)
    {
        // None of these declares a usable clip, so the glyph's square is
        // painted unclipped. /Widths is absent; the advance comes from d0/d1
        // when present, else zero.
        var f = new MigrationFixture();
        var font = f.AddType3Font(new[] { proc }, Array.Empty<double>());
        using var bmp = Render(f.Build($"/Font << /F1 {font} 0 R >>", "BT /F1 10 Tf 20 100 Td (A) Tj ET"));
        Ink.Count(bmp).Should().Be(100, what);
    }

    [Fact]
    public void Type3FontWithADegenerateFontMatrix_FallsBackToThousandthsForTheAdvance()
    {
        // A zero matrix collapses every glyph; the pen still advances by
        // /Widths/1000 so the next font's glyph is placed after it.
        var f = new MigrationFixture();
        var zero = f.AddType3Font(new[] { TextPositioningMigrationTests.Square }, new[] { 3000.0 }, fontMatrix: "0 0 0 0 0 0");
        var normal = f.AddType3Font(new[] { TextPositioningMigrationTests.Square }, new[] { 1000.0 });
        using var bmp = Render(f.Build($"/Font << /Z {zero} 0 R /N {normal} 0 R >>",
            "BT /Z 10 Tf 20 100 Td (A) Tj /N 10 Tf (A) Tj ET"));
        Ink.RunStarts(bmp, 105).Should().Equal(50);
    }

    [Fact]
    public void Type3GlyphsInClipMode_ClipToTheirPaintedMarks()
    {
        // A glyph that paints a ring: the Tr 7 clip is the ring, not its box.
        var f = new MigrationFixture();
        var font = f.AddType3Font(new[] { "1000 0 0 0 1000 1000 d1 0 0 1000 1000 re 250 250 500 500 re f*" }, new[] { 1000.0 });
        using var bmp = Render(f.Build($"/Font << /F1 {font} 0 R >>",
            "BT /F1 40 Tf 7 Tr 50 50 Td (A) Tj ET 1 0 0 rg 0 0 200 200 re f"));
        Ink.IsRed(Ink.At(bmp, 52, 52)).Should().BeTrue("the ring");
        Ink.IsRed(Ink.At(bmp, 70, 70)).Should().BeFalse("the hole");
    }

    // ── symbolic TrueType byte maps ────────────────────────────────────────

    private static byte[] SymbolFontPage(bool widths, string content)
    {
        // SymbolDejaVu30: a (3,0) cmap mapping 0xF041..0xF046 to A..F, so the
        // byte codes 0x41..0x46 reach glyphs through the symbolic byte map.
        var f = new MigrationFixture(300, 200);
        var path = TestRepoLayout.FindFile("Excise.Core.Tests", "Fixtures", "Fonts", "SymbolDejaVu30.ttf")
            ?? throw new FileNotFoundException("SymbolDejaVu30.ttf");
        var program = f.Add("<< >>", File.ReadAllBytes(path));
        var descriptor = f.Add("<< /Type /FontDescriptor /FontName /SymbolTest /Flags 4 /FontBBox [-1021 -463 1793 1232] " +
                               $"/ItalicAngle 0 /Ascent 928 /Descent -236 /CapHeight 729 /StemV 80 /FontFile2 {program} 0 R >>");
        var w = widths ? "/FirstChar 65 /LastChar 70 /Widths [700 700 700 700 700 700]" : "";
        var font = f.Add($"<< /Type /Font /Subtype /TrueType /BaseFont /SymbolTest {w} /FontDescriptor {descriptor} 0 R >>");
        var pattern = f.AddStream("<< /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 4 4] /XStep 4 /YStep 4 /Resources << >> >>",
            "0 0.6 0 rg 0 0 4 4 re f");
        return f.Build($"/Font << /F1 {font} 0 R >> /Pattern << /P {pattern} 0 R >>", content);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SymbolicByteMappedFont_DrawsInEveryRenderMode(bool widths)
    {
        const string show = "BT /F1 50 Tf 20 80 Td {0} Tr (ABC) Tj ET";
        using var fill = Render(SymbolFontPage(widths, "0 0 1 rg " + string.Format(show, 0)));
        using var stroke = Render(SymbolFontPage(widths, "0 0.6 0 RG " + string.Format(show, 1)));
        using var invisible = Render(SymbolFontPage(widths, string.Format(show, 3)));
        using var clip = Render(SymbolFontPage(widths, string.Format(show, 7) + " 1 0 0 rg 0 0 300 200 re f"));
        using var pattern = Render(SymbolFontPage(widths, "/Pattern cs /P scn /Pattern CS /P SCN " + string.Format(show, 2)));

        var blue = Ink.Count(fill, Ink.IsBlue);
        blue.Should().BeGreaterThan(1000, "three 50 pt glyphs");
        // A 1 pt stroke is mostly partial coverage, and how much of it reaches full green
        // depends on the platform's glyph outlines. Count every green-tinted pixel: the
        // outline is drawn, and it is not filled.
        var stroked = Ink.Count(stroke, c => c.Green > c.Red + 30 && c.Green > c.Blue + 30);
        stroked.Should().BeGreaterThan(400, "the three outlines");
        stroked.Should().BeLessThan(Ink.Count(fill), "outlines, not filled glyphs");
        Ink.Count(invisible).Should().Be(0);
        Ink.Count(clip, Ink.IsRed).Should().BeInRange(blue * 8 / 10, blue * 12 / 10, "the clip is the glyph area");
        Ink.Count(pattern, Ink.IsGreen).Should().BeGreaterThan(blue * 8 / 10);
        if (widths)
        {
            // /Widths 700 → 35 pt per glyph; the glyphs' ink spans about 2 advances + one glyph.
            var b = Ink.Bounds(fill)!.Value;
            (b.Right - b.Left).Should().BeInRange(70, 110);
        }
    }

    [Fact]
    public void SymbolicByteMappedFont_SecondShowContinuesAfterTheFirst()
    {
        using var one = Render(SymbolFontPage(false, "BT /F1 50 Tf 20 80 Td (AB) Tj ET"));
        using var two = Render(SymbolFontPage(false, "BT /F1 50 Tf 20 80 Td (A) Tj (B) Tj ET"));
        Ink.Count(two).Should().Be(Ink.Count(one), "the pen after (A) is where (AB) put B");
    }

    // ── CID encodings ──────────────────────────────────────────────────────

    [Theory]
    [InlineData("/UniGB-UCS2-H", false)]
    [InlineData("/UniGB-UCS2-V", true)]
    public void RegisteredCMap_DecodesCodesToCids_InBothWritingModes(string encoding, bool vertical)
    {
        // UniGB-UCS2: U+0041 'A' → CID 34, U+0042 → CID 35; CIDToGIDMap sends
        // those to DejaVuSans's 'A' (36) and 'B' (37).
        var f = new MigrationFixture(300, 300);
        var map = new byte[200];
        map[68] = 0; map[69] = 36; map[70] = 0; map[71] = 37;
        var mapRef = f.Add("<< >>", map);
        var path = TestRepoLayout.FindFile("Excise.Core.Tests", "Fixtures", "Fonts", "DejaVuSans.ttf")!;
        var program = f.Add("<< >>", File.ReadAllBytes(path));
        var descriptor = f.Add("<< /Type /FontDescriptor /FontName /DV /Flags 4 /FontBBox [-1021 -463 1793 1232] " +
                               $"/ItalicAngle 0 /Ascent 928 /Descent -236 /CapHeight 729 /StemV 80 /FontFile2 {program} 0 R >>");
        var cid = f.Add("<< /Type /Font /Subtype /CIDFontType2 /BaseFont /DV /CIDSystemInfo << /Registry (Adobe) /Ordering (GB1) /Supplement 2 >> " +
                        $"/FontDescriptor {descriptor} 0 R /CIDToGIDMap {mapRef} 0 R /DW 1000 >>");
        var font = f.Add($"<< /Type /Font /Subtype /Type0 /BaseFont /DV /Encoding {encoding} /DescendantFonts [{cid} 0 R] >>");
        using var bmp = Render(f.Build($"/Font << /F1 {font} 0 R >>", "BT /F1 40 Tf 100 200 Td 5 Tc <00410042> Tj ET"));
        var b = Ink.Bounds(bmp)!.Value;
        if (vertical)
            (b.Top - b.Bottom).Should().BeGreaterThan(60, "A above B");
        else
            (b.Right - b.Left).Should().BeGreaterThan(60, "A beside B");
    }

    // ── forms ──────────────────────────────────────────────────────────────

    [Fact]
    public void FormsNestedDeeperThanTheLimit_StopDrawing_WithoutCrashing()
    {
        // 70 distinct forms, each invoking the next and painting a 1 pt
        // column: the chain is cut at the nesting limit, the page survives.
        const int depth = 70;
        var g = new MigrationFixture(200, 200);
        var ids = new int[depth];
        // Forms are numbered 4.. in order; form i invokes form i + 1.
        for (var i = 0; i < depth; i++)
        {
            var next = i + 1 < depth ? $"/Resources << /XObject << /N {5 + i} 0 R >> >>" : "";
            ids[i] = g.AddForm("0 0 200 200", $"1 0 0 rg {i * 2} 0 1 10 re f /N Do", next);
        }

        using var bmp = Render(g.Build($"/XObject << /N {ids[0]} 0 R >>", "/N Do 0 0 1 rg 0 150 50 50 re f"));
        Ink.Count(bmp, Ink.IsBlue).Should().Be(2500, "the page content after the chain");
        Ink.IsRed(Ink.At(bmp, 0.5, 5)).Should().BeTrue("the first forms draw");
        Ink.IsRed(Ink.At(bmp, 138.5, 5)).Should().BeFalse("the 70th form is past the limit");
    }

    [Fact]
    public void GroupUnderMultiply_WhoseNestedFormBlends_RemovesTheBackdropOnce()
    {
        // The blend lives one form down: the group's resources reach it
        // through /XObject, which is what decides the backdrop-removal path.
        var f = new MigrationFixture();
        var inner = f.AddForm("0 0 200 200", "/S gs 1 g 40 40 100 100 re f", "/Resources << /ExtGState << /S << /BM [/Screen] >> >> >>");
        var group = f.AddForm("0 0 200 200", "/In Do", $"/Group << /S /Transparency >> /Resources << /XObject << /In {inner} 0 R >> >>");
        using var bmp = Render(f.Build($"/XObject << /Fm {group} 0 R >> /ExtGState << /M << /BM /Multiply >> >>",
            "0.5 g 0 0 200 200 re f /M gs /Fm Do"));
        var c = Ink.At(bmp, 80, 80);
        ((int)c.Red).Should().BeInRange(118, 138, "white screened onto 0.5, then multiplied onto 0.5 after backdrop removal");
    }

    [Fact]
    public void GroupUnderMultiply_WhosePatternBlends_IsDrawn()
    {
        var f = new MigrationFixture();
        var pattern = f.AddStream("<< /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 10 10] /XStep 10 /YStep 10 " +
                                  "/Resources << /ExtGState << /S << /BM /Screen >> >> >> >>", "/S gs 1 0 0 rg 0 0 10 10 re f");
        var group = f.AddForm("0 0 200 200", "/Pattern cs /P scn 40 40 100 100 re f",
            $"/Group << /S /Transparency >> /Resources << /Pattern << /P {pattern} 0 R >> /ExtGState << /N << /BM /Normal >> >> >>");
        using var bmp = Render(f.Build($"/XObject << /Fm {group} 0 R >> /ExtGState << /M << /BM /Multiply >> >>",
            "1 1 0 rg 0 0 200 200 re f /M gs /Fm Do"));
        // Red screened onto the yellow backdrop is yellow, and multiplying that
        // onto yellow stays yellow. Ghostscript agrees; mutool and pdftocairo
        // ignore /BM inside the pattern cell and draw red.
        var c = Ink.At(bmp, 80, 80);
        (c.Red, c.Green, c.Blue).Should().Be(((byte)255, (byte)255, (byte)0));
    }

    // ── annotations ────────────────────────────────────────────────────────

    [Theory]
    [InlineData("/AP << /N 99 0 R >>", "an /AP /N that does not resolve")]
    [InlineData("/AP << /N << /On 99 0 R >> >> /AS /On", "a state that does not resolve")]
    public void UnresolvableAppearance_FallsBackToTheSynthesisedSquare(string ap, string what)
    {
        var f = new MigrationFixture();
        var a = f.Add($"<< /Type /Annot /Subtype /Square /F 4 /Rect [20 20 80 80] /C [1 0 0] /BS << /W 4 >> {ap} >>");
        using var bmp = Render(f.Build("", "", $"/Annots [{a} 0 R]"));
        Ink.IsRed(Ink.At(bmp, 20, 50)).Should().BeTrue(what);
    }

    [Theory]
    [InlineData("/BBox [0 0 0 10]")]
    [InlineData("/BBox [0 0 10 10] /Matrix [0 0 0 0 0 0]")]
    [InlineData("/BBox [(a) 0 10 10]")]
    [InlineData("/BBox 5")]
    public void AppearanceWithAnUnusableBBox_IsNotDrawnAsIs(string geometry)
    {
        var f = new MigrationFixture();
        var ap = f.AddStream($"<< /Type /XObject /Subtype /Form {geometry} >>", "0 0 1 rg -100 -100 400 400 re f");
        var a = f.Add($"<< /Type /Annot /Subtype /Square /F 4 /Rect [20 20 80 80] /AP << /N {ap} 0 R >> >>");
        using var bmp = Render(f.Build("", "", $"/Annots [{a} 0 R]"));
        Ink.Count(bmp, Ink.IsBlue).Should().BeLessThan(3700, $"{geometry}: never more than the annotation rect");
    }

    [Theory]
    [InlineData("/V /Choice", "a name value is not text")]
    [InlineData("/V 42", "a number value is not text")]
    public void TextFieldWithANonStringValue_DrawsNothing(string value, string what)
    {
        var f = new MigrationFixture();
        var a = f.Add($"<< /Type /Annot /Subtype /Widget /FT /Tx /F 4 /DA (/Helv 12 Tf 0 0 1 rg) {value} /Rect [20 80 180 110] >>");
        using var bmp = Render(f.Build("", "", $"/Annots [{a} 0 R]"));
        Ink.Count(bmp).Should().Be(0, what);
    }

    [Theory]
    [InlineData("(/Helv 12 Tf 0 0 1 rg ] >> )")]
    [InlineData("(/NoSuchFont 12 Tf 0 0 1 rg)")]
    [InlineData("(12 Tf)")]
    public void FieldWithAMalformedDa_DoesNotStopLaterAnnotations(string da)
    {
        var f = new MigrationFixture();
        var a = f.Add($"<< /Type /Annot /Subtype /Widget /FT /Tx /F 4 /DA {da} /V (abc) /Rect [20 80 180 110] >>");
        var free = f.Add($"<< /Type /Annot /Subtype /FreeText /F 4 /DA {da} /Contents (abc) /Rect [20 20 180 60] >>");
        var b = f.Add("<< /Type /Annot /Subtype /Square /F 4 /Rect [20 150 80 190] /C [1 0 0] /BS << /W 4 >> >>");
        using var bmp = Render(f.Build("", "", $"/Annots [{a} 0 R {free} 0 R {b} 0 R]"));
        Ink.IsRed(Ink.At(bmp, 20, 170)).Should().BeTrue(da);
    }

    [Theory]
    [InlineData("/C [0 1 1 0]", 255, 0, 0)]
    [InlineData("/C [0.5]", 128, 128, 128)]
    [InlineData("/C [(x) 1 1]", 0, 0, 0)]
    public void MkBorderColours_InCmykGrayAndMalformedArrays(string c, int r, int g, int b)
    {
        var f = new MigrationFixture();
        var a = f.Add($"<< /Type /Annot /Subtype /Widget /FT /Tx /F 4 /Rect [20 20 180 180] /MK << /BC {c[3..]} >> /BS << /W 10 >> >>");
        using var bmp = Render(f.Build("", "", $"/Annots [{a} 0 R]"));
        var px = Ink.At(bmp, 20, 100);
        if (c.Contains('('))
        {
            Ink.Count(bmp).Should().Be(0, "a malformed colour array is no colour");
            return;
        }

        ((int)px.Red).Should().BeInRange(r - 40, r + 40);
        ((int)px.Green).Should().BeInRange(g - 40, g + 40);
        ((int)px.Blue).Should().BeInRange(b - 40, b + 40);
    }

    [Theory]
    [InlineData("/CA 2", 0)]
    [InlineData("/CA -1", 255)]
    public void AnnotationOpacityOutOfRange_IsClamped(string ca, int expectedGreen)
    {
        var f = new MigrationFixture();
        var a = f.Add($"<< /Type /Annot /Subtype /Square /F 4 /Rect [20 20 180 180] /IC [1 0 0] {ca} >>");
        using var bmp = Render(f.Build("", "", $"/Annots [{a} 0 R]"));
        ((int)Ink.At(bmp, 100, 100).Green).Should().BeInRange(expectedGreen - 5, expectedGreen + 5, ca);
    }

    // ── stroked text paint ─────────────────────────────────────────────────

    [Fact]
    public void StrokedText_HonoursLineJoin()
    {
        // Helvetica's 'I' is a rectangle: at a 90° corner a miter join covers
        // the full square, round covers a quarter disc, bevel only the triangle.
        int InkFor(int join)
        {
            var f = new MigrationFixture();
            var font = f.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
            using var bmp = Render(f.Build($"/Font << /F1 {font} 0 R >>",
                $"BT /F1 80 Tf 1 Tr 10 w {join} j {join} J 60 50 Td (I) Tj ET"));
            return Ink.Count(bmp);
        }

        var miter = InkFor(0);
        var round = InkFor(1);
        var bevel = InkFor(2);
        miter.Should().BeGreaterThan(round);
        round.Should().BeGreaterThan(bevel);
    }

    // ── empty and out-of-place shows ───────────────────────────────────────

    [Fact]
    public void EmptyStrings_DrawNothing_AndShowsOutsideBT_StillDraw_ForCidAndType3Fonts()
    {
        var f = new MigrationFixture();
        var cid = f.AddIdentityType0();
        var t3 = f.AddType3Font(new[] { TextPositioningMigrationTests.Square }, new[] { 1000.0 });
        using var bmp = Render(f.Build($"/Font << /C {cid} 0 R /T {t3} 0 R >>",
            "/C 20 Tf 20 20 Td <0024> Tj /T 20 Tf (A) Tj " +
            "BT /C 20 Tf 20 100 Td () Tj <> Tj /T 20 Tf () Tj ET 0 0 1 rg 150 150 20 20 re f"));
        // mutool, pdftocairo and Ghostscript all draw the shows before BT.
        Ink.Bounds(bmp, Ink.IsBlack, within: (0, 0, 140, 90)).Should().NotBeNull("the shows outside BT draw");
        Ink.Bounds(bmp, Ink.IsBlack, within: (0, 90, 140, 200)).Should().BeNull("the empty strings draw nothing");
        Ink.Count(bmp, Ink.IsBlue).Should().Be(400);
    }

    // ── word spacing in a mixed-width CMap (§9.3.3) ────────────────────────

    private static int MixedCMapFont(MigrationFixture f, bool vertical)
    {
        // Codespace <00>-<7F> (one byte) and <8000>-<FFFF> (two bytes), both
        // mapping printable ASCII to DejaVuSans glyph ids (GID = code - 29).
        var cmap = "/CIDInit /ProcSet findresource begin 12 dict begin begincmap\n" +
                   "/CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> def\n" +
                   $"/CMapName /Mixed def /CMapType 1 def /WMode {(vertical ? 1 : 0)} def\n" +
                   "2 begincodespacerange <00> <7F> <8000> <FFFF> endcodespacerange\n" +
                   "2 begincidrange <20> <7E> 3 <8020> <807E> 3 endcidrange\n" +
                   "endcmap CMapName currentdict /CMap defineresource pop end end";
        var cmapRef = f.AddStream($"<< /Type /CMap /CMapName /Mixed /WMode {(vertical ? 1 : 0)} " +
                                  "/CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> >>", cmap);
        var program = f.Add("<< >>", File.ReadAllBytes(TestRepoLayout.FindFile("Excise.Core.Tests", "Fixtures", "Fonts", "DejaVuSans.ttf")!));
        var descriptor = f.Add("<< /Type /FontDescriptor /FontName /DV /Flags 4 /FontBBox [-1021 -463 1793 1232] " +
                               $"/ItalicAngle 0 /Ascent 928 /Descent -236 /CapHeight 729 /StemV 80 /FontFile2 {program} 0 R >>");
        var cid = f.Add("<< /Type /Font /Subtype /CIDFontType2 /BaseFont /DV /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> " +
                        $"/FontDescriptor {descriptor} 0 R /CIDToGIDMap /Identity /DW 1000 >>");
        return f.Add($"<< /Type /Font /Subtype /Type0 /BaseFont /DV /Encoding {cmapRef} 0 R /DescendantFonts [{cid} 0 R] >>");
    }

    [Theory]
    [InlineData(false, "<412041>", 50)]
    [InlineData(false, "<804180208041>", 0)]
    [InlineData(true, "<412041>", 50)]
    [InlineData(true, "<804180208041>", 0)]
    public void WordSpacing_AppliesOnlyToTheSingleByteSpaceCode(bool vertical, string text, int expectedShift)
    {
        (double Left, double Bottom, double Right, double Top) BoundsWith(int tw)
        {
            var f = new MigrationFixture(300, 300);
            var font = MixedCMapFont(f, vertical);
            using var bmp = Render(f.Build($"/Font << /F1 {font} 0 R >>", $"BT /F1 20 Tf {tw} Tw 100 150 Td {text} Tj ET"));
            return Ink.Bounds(bmp)!.Value;
        }

        var plain = BoundsWith(0);
        var spaced = BoundsWith(50);
        if (vertical)
            // Vertical: ty = w1·Tfs + Tc + Tw with w1 = -1000, so word spacing
            // pulls the second 'A' up, from 40 below the first to 10 above it.
            (spaced.Top - plain.Top).Should().BeApproximately(expectedShift == 0 ? 0 : 10, 1);
        else
            (spaced.Right - plain.Right).Should().BeApproximately(expectedShift, 1);
    }

    // ── patterns that resolve to nothing ───────────────────────────────────

    [Theory]
    [InlineData("/Pattern cs 20 20 100 100 re f", "", "a Pattern space with no scn")]
    [InlineData("/Pattern CS 10 w 20 20 m 120 120 l S", "", "a Pattern stroke space with no SCN")]
    [InlineData("/Pattern cs /P scn 20 20 100 100 re f", "<< /PatternType 2 >>", "a shading pattern with no /Shading")]
    [InlineData("/Pattern cs /P scn 20 20 100 100 re f", "<< /PatternType 2 /Shading 5 >>", "a /Shading that is not a dictionary")]
    [InlineData("/Pattern cs /P scn 20 20 100 100 re f",
        "<< /PatternType 2 /Shading << /ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 0 100 0] /Function 5 >> >>",
        "a shading whose /Function is not a function")]
    [InlineData("/Pattern CS /P SCN 10 w 20 20 m 120 120 l S",
        "<< /PatternType 2 /Shading << /ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 0 100 0] /Function 5 >> >>",
        "a stroke shading whose /Function is not a function")]
    public void PatternsThatResolveToNothing_PaintNothing(string content, string pattern, string what)
    {
        var f = new MigrationFixture();
        var resources = pattern.Length == 0 ? "" : $"/Pattern << /P {f.Add(pattern)} 0 R >>";
        using var bmp = Render(f.Build(resources, content + " 0 0 1 rg 150 150 20 20 re f"));
        Ink.Count(bmp).Should().Be(400, what);
    }

    [Fact]
    public void ImageMaskInAPatternSpaceWithNoScn_PaintsNothing()
    {
        // #2428: the stencil is painted with the Pattern space's initial colour, which paints
        // nothing. mutool and Ghostscript agree; pdftocairo paints it black.
        var f = new MigrationFixture();
        var image = f.Add("<< /Type /XObject /Subtype /Image /Width 1 /Height 1 /ImageMask true /Decode [1 0] >>", new byte[] { 0xFF });
        using var bmp = Render(f.Build($"/XObject << /Im {image} 0 R >>",
            "/Pattern cs q 100 0 0 100 20 20 cm /Im Do Q 0 0 1 rg 150 150 20 20 re f"));
        Ink.Count(bmp).Should().Be(400);
    }

    // ── hidden optional content ────────────────────────────────────────────

    [Fact]
    public void ImagesAndOffForms_InsideHiddenMarkedContent_StayHidden()
    {
        var f = new MigrationFixture();
        var hidden = f.Add("<< /Type /OCG /Name (off) >>");
        f.CatalogExtra = $"/OCProperties << /OCGs [{hidden} 0 R] /D << /OFF [{hidden} 0 R] >> >>";
        var image = f.Add("<< /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceRGB /BitsPerComponent 8 >>", new byte[] { 255, 0, 0 });
        var off = f.AddForm("0 0 200 200", "1 0 0 rg 0 0 200 200 re f", $"/OC {hidden} 0 R");
        var pdf = f.Build($"/XObject << /Im {image} 0 R /Off {off} 0 R >> /Properties << /P {hidden} 0 R >>",
            "/OC /P BDC q 100 0 0 100 0 0 cm /Im Do Q /Off Do /Nope Do EMC 0 0 1 rg 150 150 20 20 re f");
        foreach (var extended in new[] { false, true })
        {
            using var bmp = Render(pdf, new RenderOptions { Dpi = 72, ShowExtendedOptionalContent = extended });
            Ink.Count(bmp, Ink.IsRed).Should().Be(0);
            Ink.Count(bmp, Ink.IsBlue).Should().Be(400);
        }
    }

    // ── group that names itself ────────────────────────────────────────────

    [Fact]
    public void GroupUnderMultiply_WhoseResourcesNameItself_IsDrawnOnce()
    {
        // The blend scan walks /XObject resources; a group listing itself
        // must not loop. Red multiplied onto yellow is red.
        var f = new MigrationFixture();
        var group = f.AddForm("0 0 200 200", "1 0 0 rg 40 40 100 100 re f", "/Group << /S /Transparency >> /Resources << /XObject << /Self 4 0 R >> >>");
        group.Should().Be(4);
        using var bmp = Render(f.Build($"/XObject << /Fm {group} 0 R >> /ExtGState << /M << /BM /Multiply >> >>",
            "1 1 0 rg 0 0 200 200 re f /M gs /Fm Do"));
        Ink.IsRed(Ink.At(bmp, 80, 80)).Should().BeTrue();
        Ink.At(bmp, 10, 10).Should().Be(new SKColor(255, 255, 0));
    }

    [Fact]
    public void ClipModeShowingOnlyASpace_ClipsAwayEverything()
    {
        var f = new MigrationFixture();
        var font = f.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        using var bmp = Render(f.Build($"/Font << /F1 {font} 0 R >>",
            "q BT /F1 20 Tf 7 Tr 50 50 Td ( ) Tj ET 1 0 0 rg 0 0 200 200 re f Q 0 0 1 rg 150 150 20 20 re f"));
        Ink.Count(bmp, Ink.IsRed).Should().Be(0);
        Ink.Count(bmp, Ink.IsBlue).Should().Be(400);
    }

    // ── CID glyph selection ────────────────────────────────────────────────

    [Fact]
    public void CidKeyedCff_SelectsGlyphsThroughItsCharset_AndDrawsNothingForAnAbsentCid()
    {
        // The synthetic CFF maps CID 7 to a square and CID 9 to a tall bar;
        // CID 2 is not in the charset, so it is .notdef (blank) but advances.
        var f = new MigrationFixture(300, 200);
        var program = f.Add("<< /Subtype /CIDFontType0C >>", Fonts.CidGlyphSelectionMatrixTests.BuildCidKeyedCff());
        var descriptor = f.Add("<< /Type /FontDescriptor /FontName /TestCid /Flags 4 /FontBBox [0 0 1000 1000] /ItalicAngle 0 " +
                               $"/Ascent 900 /Descent -250 /CapHeight 700 /StemV 90 /FontFile3 {program} 0 R >>");
        var cid = f.Add("<< /Type /Font /Subtype /CIDFontType0 /BaseFont /TestCid " +
                        "/CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> " +
                        $"/FontDescriptor {descriptor} 0 R /DW 700 >>");
        var font = f.Add($"<< /Type /Font /Subtype /Type0 /BaseFont /TestCid /Encoding /Identity-H /DescendantFonts [{cid} 0 R] >>");
        using var bmp = Render(f.Build($"/Font << /F1 {font} 0 R >>", "BT /F1 100 Tf 20 30 Td <000700020009> Tj ET"));
        Ink.RunStarts(bmp, 80).Should().Equal(30, 170);
    }

    // ── a group entirely off the page ──────────────────────────────────────

    [Fact]
    public void GroupEntirelyOffThePage_DrawsNothing_AndTheRestOfThePageDraws()
    {
        var f = new MigrationFixture();
        var group = f.AddForm("0 0 100 100", "1 0 0 rg 0 0 100 100 re f", "/Group << /S /Transparency >> /Matrix [1 0 0 1 500 500]");
        using var bmp = Render(f.Build($"/XObject << /Fm {group} 0 R >> /ExtGState << /M << /BM /Multiply /ca 0.5 >> >>",
            "q /M gs /Fm Do Q 0 0 1 rg 150 150 20 20 re f"));
        Ink.Count(bmp, Ink.IsRed).Should().Be(0);
        Ink.Count(bmp, Ink.IsBlue).Should().Be(400);
    }

    [Theory]
    [InlineData("/BBox [0 0 100]", "1 0 0 rg 40 40 100 100 re f", "a three-entry /BBox")]
    [InlineData("/BBox [0 0 0 100]", "1 0 0 rg 40 40 100 100 re f", "a zero-width /BBox")]
    [InlineData("/BBox [0 0 200 200]", "", "an empty content stream")]
    public void GroupWithUnusableBoundsOrNoContent_UnderABlend_LeavesTheRestOfThePage(string bbox, string content, string what)
    {
        var f = new MigrationFixture();
        var group = f.Add($"<< /Type /XObject /Subtype /Form {bbox} /Group << /S /Transparency >> >>", System.Text.Encoding.Latin1.GetBytes(content));
        using var bmp = Render(f.Build($"/XObject << /Fm {group} 0 R >> /ExtGState << /M << /BM /Multiply >> >>",
            "q /M gs /Fm Do Q 0 0 1 rg 150 150 20 20 re f"));
        Ink.Count(bmp, Ink.IsRed).Should().Be(0, what);
        Ink.Count(bmp, Ink.IsBlue).Should().Be(400, what);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OverprintedCmykImage_InACmykGroup_IsDrawn(bool isolated)
    {
        // The group turns overprint on and draws a DeviceCMYK image: excise
        // composites it through its overprint bitmap path. On white paper the
        // cyan image is cyan either way.
        var f = new MigrationFixture();
        var image = f.Add("<< /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceCMYK /BitsPerComponent 8 >>",
            new byte[] { 255, 0, 0, 0 });
        var group = f.AddForm("0 0 200 200", "/O gs q 100 0 0 100 50 50 cm /Im Do Q",
            $"/Group << /S /Transparency /CS /DeviceCMYK /I {(isolated ? "true" : "false")} >> " +
            $"/Resources << /ExtGState << /O << /OP true /op true /OPM 1 >> >> /XObject << /Im {image} 0 R >> >>");
        using var bmp = Render(f.Build($"/XObject << /Fm {group} 0 R >>", "/Fm Do"));
        var c = Ink.At(bmp, 100, 100);
        ((int)c.Red).Should().BeLessThan(60);
        ((int)c.Green).Should().BeGreaterThan(130);
        ((int)c.Blue).Should().BeGreaterThan(200);
        Ink.At(bmp, 20, 20).Should().Be(SKColors.White);
    }

    // ── tiling patterns placed out of reach ────────────────────────────────

    private static int OverlapPattern(MigrationFixture f, string geometry = "/BBox [0 0 20 20] /XStep 10 /YStep 10") =>
        f.AddStream($"<< /PatternType 1 /PaintType 1 /TilingType 1 {geometry} /Resources << >> >>",
            "1 0 0 rg 0 0 10 20 re f 0 0 1 rg 10 0 10 20 re f");

    [Theory]
    [InlineData("q 0 0 0 0 0 0 cm /Pattern cs /P scn 0 0 100 100 re f Q", "/BBox [0 0 20 20] /XStep 10 /YStep 10", "a singular CTM")]
    [InlineData("/Pattern cs /P scn 20 20 100 100 re f", "/BBox [5000 5000 5010 5010] /XStep 20000 /YStep 20000", "a cell no step brings near the fill")]
    public void TilingPatternWithNoReachableCell_PaintsNothing(string content, string geometry, string what)
    {
        var f = new MigrationFixture();
        var pattern = OverlapPattern(f, geometry);
        using var bmp = Render(f.Build($"/Pattern << /P {pattern} 0 R >>", content + " 0 1 0 rg 150 150 20 20 re f"));
        Ink.Count(bmp).Should().Be(400, what);
    }

    [Fact]
    public void OverlappingCells_InAFormInsideVisibleOptionalContent_StillComposeRedOnTop()
    {
        // The composed-cell path renders cells in a child context that must
        // inherit the form's resources and the visible optional-content span.
        var f = new MigrationFixture();
        var ocg = f.Add("<< /Type /OCG /Name (on) >>");
        f.CatalogExtra = $"/OCProperties << /OCGs [{ocg} 0 R] /D << /ON [{ocg} 0 R] >> >>";
        var pattern = OverlapPattern(f);
        var form = f.AddForm("0 0 200 200", "/OC /V BDC /Pattern cs /P scn 0 0 100 100 re f EMC",
            $"/Resources << /Pattern << /P {pattern} 0 R >> /Properties << /V {ocg} 0 R >> >>");
        using var bmp = Render(f.Build($"/XObject << /Fm {form} 0 R >> /Properties << /V {ocg} 0 R >>", "/OC /V BDC /Fm Do EMC"));
        Ink.Count(bmp, Ink.IsBlue).Should().BeLessThan(250, "only the last column shows blue");
        Ink.IsRed(Ink.At(bmp, 55, 55)).Should().BeTrue();
    }
}
