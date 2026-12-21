using AwesomeAssertions;
using SkiaSharp;
using static Excise.Rendering.Tests.RendererMigration.MigrationFixture;

namespace Excise.Rendering.Tests.RendererMigration;

/// <summary>
/// Text state and glyph placement (ISO 32000-2 §9.3, §9.4) through a Type 3
/// font whose glyph 'A' is a solid 1000 x 1000 glyph-space square and whose
/// advance is 1500. At Tf 10 the glyph is a 10 x 10 pt box with its origin at
/// the pen, so every expected position below is arithmetic on the spec's text
/// matrix equations, not a measurement of excise (#2386 steps 3 and 4).
/// </summary>
[Trait("Kind", "Unit")]
public class TextPositioningMigrationTests
{
    internal const string Square = "1500 0 0 0 1000 1000 d1 0 0 1000 1000 re f";
    internal const string Bar = "1500 0 0 0 1000 1000 d1 0 0 200 1000 re f";

    internal static byte[] BoxFont(string content, double width = 200, double height = 200, string extraResources = "")
    {
        var f = new MigrationFixture(width, height);
        var font = f.AddType3Font(new[] { Square, Bar }, new[] { 1500.0, 1500.0 });
        return f.Build($"/Font << /F1 {font} 0 R >> {extraResources}", content);
    }

    private static void BoxAt(SKBitmap bitmap, double x, double y, double size, string what)
    {
        Ink.IsBlack(Ink.At(bitmap, x + size / 2, y + size / 2)).Should().BeTrue($"{what}: the glyph box centred at ({x + size / 2}, {y + size / 2}) is inked");
        Ink.IsInk(Ink.At(bitmap, x - 1.5, y + size / 2)).Should().BeFalse($"{what}: nothing left of the box at x={x}");
        Ink.IsInk(Ink.At(bitmap, x + size + 1.5, y + size / 2)).Should().BeFalse($"{what}: nothing right of the box ending at x={x + size}");
    }

    [Fact]
    public void Td_TD_TStar_MoveToTheStartOfTheNextLine()
    {
        // TD sets TL to -ty (§9.4.2), so T* then steps down by the same 20.
        using var bmp = Render(BoxFont("BT /F1 10 Tf 20 150 Td (A) Tj 0 -20 TD (A) Tj T* (A) Tj ET"));
        BoxAt(bmp, 20, 150, 10, "Td");
        BoxAt(bmp, 20, 130, 10, "TD");
        BoxAt(bmp, 20, 110, 10, "T* after TD");
        Ink.Count(bmp).Should().Be(300, "three 10 x 10 boxes and nothing else");
    }

    [Fact]
    public void TL_Quote_AndDoubleQuote_SetSpacingAndStepLines()
    {
        // ' = T* Tj; " = Tw Tc ' (§9.4.3). The second line shows AA with Tc 2:
        // the second A starts at 20 + 15 + 2.
        using var bmp = Render(BoxFont("BT /F1 10 Tf 15 TL 20 150 Td (A) Tj (A) ' 5 2 (AA) \" ET"));
        BoxAt(bmp, 20, 150, 10, "first line");
        BoxAt(bmp, 20, 135, 10, "' line");
        BoxAt(bmp, 20, 120, 10, "\" line, first glyph");
        BoxAt(bmp, 37, 120, 10, "\" line, second glyph after Tc 2");
    }

    [Fact]
    public void CharSpacing_WordSpacing_AndHorizontalScaling_FollowTheAdvanceEquation()
    {
        // tx = ((w0/1000) Tfs + Tc + Tw) Th; Tw only on single-byte code 32,
        // and a Type 3 font with no glyph for 32 still advances by Tc + Tw.
        // Widths cover only A..B, so code 32 advances 0 + Tc + Tw.
        using var bmp = Render(BoxFont("BT /F1 10 Tf 3 Tc 7 Tw 20 150 Td (A A) Tj 50 Tz 20 -100 Td (AA) Tj ET"));
        BoxAt(bmp, 20, 150, 10, "first A");
        // A: 15 + 3; space: 0 + 3 + 7 → second A at 20 + 18 + 10.
        BoxAt(bmp, 48, 150, 10, "A after a space under Tc 3 Tw 7");
        // Tz 50 halves the glyph and the advance: (15 + 3) * 0.5 = 9.
        // Td is in unscaled text space (the line matrix is not scaled by Th).
        BoxAt(bmp, 40, 50, 5, "Tz 50: first A is 5 pt wide");
        BoxAt(bmp, 49, 50, 5, "Tz 50: second A");
    }

    [Fact]
    public void TextRise_LiftsGlyphsWithoutMovingTheBaseline()
    {
        using var bmp = Render(BoxFont("BT /F1 10 Tf 20 100 Td 12 Ts (A) Tj 0 Ts (A) Tj ET"));
        BoxAt(bmp, 20, 112, 10, "risen glyph");
        BoxAt(bmp, 35, 100, 10, "glyph after Ts 0 on the original baseline");
    }

    [Fact]
    public void TJ_Numbers_MoveTheNextGlyphAgainstTheWritingDirection()
    {
        // -500/1000 * 10 = 5 more; +1000 pulls the third glyph back by 10.
        using var bmp = Render(BoxFont("BT /F1 10 Tf 20 100 Td [(A) -500 (A) 1000 (A)] TJ ET"));
        BoxAt(bmp, 20, 100, 10, "first");
        Ink.IsInk(Ink.At(bmp, 37, 105)).Should().BeFalse("the -500 gap: the second glyph starts at 20 + 15 + 5 = 40");
        Ink.IsBlack(Ink.At(bmp, 41, 105)).Should().BeTrue("second glyph at 40");
        Ink.Bounds(bmp)!.Value.Right.Should().BeApproximately(55, 1, "third glyph at 40 + 15 - 10 = 45 overlaps the second");
    }

    [Fact]
    public void Tm_ScalesAndRotatesTheGlyphs_AndTdIsRelativeToTheLineMatrix()
    {
        using var bmp = Render(BoxFont("BT /F1 10 Tf 2 0 0 2 30 40 Tm (A) Tj 0 30 Td (A) Tj ET " +
                                       "BT /F1 10 Tf 0 1 -1 0 150 120 Tm (A) Tj ET"));
        BoxAt(bmp, 30, 40, 20, "Tm scale 2");
        BoxAt(bmp, 30, 100, 20, "Td 0 30 in a scaled line matrix moves 60 pt");
        // 90° rotation: the box occupies x 140..150, y 120..130.
        Ink.IsBlack(Ink.At(bmp, 145, 125)).Should().BeTrue("rotated glyph");
        Ink.IsInk(Ink.At(bmp, 155, 125)).Should().BeFalse("rotated glyph extends left of the origin, not right");
    }

    [Fact]
    public void NegativeFontSize_MirrorsTheGlyphThroughTheOrigin()
    {
        // Tfs -10 scales text space by -10: the box lands at x 90..100, y 90..100.
        using var bmp = Render(BoxFont("BT /F1 -10 Tf 100 100 Td (A) Tj ET"));
        var b = Ink.Bounds(bmp)!.Value;
        b.Left.Should().BeApproximately(90, 1);
        b.Right.Should().BeApproximately(100, 1);
        b.Bottom.Should().BeApproximately(90, 1);
        b.Top.Should().BeApproximately(100, 1);
    }

    [Fact]
    public void TextShownOutsideBTET_StillDrawsAtThePen()
    {
        // §9.4 forbids it, but every reference reader draws it (#1382).
        using var bmp = Render(BoxFont("/F1 10 Tf 30 40 Td (A) Tj"));
        BoxAt(bmp, 30, 40, 10, "implicit text object");
    }

    [Fact]
    public void BT_ResetsTheTextMatrix_ButNotTheTextStateParameters()
    {
        // Tc and Tf survive ET/BT (§9.3.1); Tm does not.
        using var bmp = Render(BoxFont("BT /F1 10 Tf 5 Tc 50 50 Td ET BT 20 100 Td (AA) Tj ET"));
        BoxAt(bmp, 20, 100, 10, "BT restarts at the origin, not at 50 50");
        BoxAt(bmp, 40, 100, 10, "Tc 5 still applies");
    }

    [Theory]
    [InlineData(0, true, false)]
    [InlineData(1, false, true)]
    [InlineData(2, true, true)]
    [InlineData(3, false, false)]
    [InlineData(4, true, false)]
    [InlineData(5, false, true)]
    [InlineData(6, true, true)]
    [InlineData(7, false, false)]
    public void Type3RenderModes_PaintAndClipAsTable106Says(int mode, bool fills, bool strokes)
    {
        // Glyph is filled by its own CharProc; Tr does not change a Type 3
        // glyph's paint operators, but Tr 3 and 7 paint nothing and Tr 4-7
        // add the glyph to the clip (§9.3.6, Table 106).
        var paints = fills || strokes;
        var clips = mode >= 4;
        using var bmp = Render(BoxFont($"0 0 1 rg BT /F1 40 Tf {mode} Tr 50 50 Td (A) Tj ET 1 0 0 rg 0 0 200 200 re f"));
        var red = Ink.Count(bmp, Ink.IsRed);
        if (clips)
        {
            red.Should().BeInRange(1500, 1700, "after ET the clip is the 40 x 40 glyph: red fills only it");
            Ink.Count(bmp, Ink.IsBlue).Should().Be(0, "the red fill covers the glyph");
        }
        else
        {
            red.Should().BeGreaterThan(38000, "no clip: red covers the page");
            Ink.Count(bmp, Ink.IsBlue).Should().Be(0);
        }

        if (!clips)
        {
            using var before = Render(BoxFont($"0 0 1 rg BT /F1 40 Tf {mode} Tr 50 50 Td (A) Tj ET"));
            Ink.Count(before, Ink.IsBlue).Should().Be(paints ? 1600 : 0, $"Tr {mode} {(paints ? "paints" : "does not paint")}");
        }
        else
        {
            using var before = Render(BoxFont($"0 0 1 rg BT /F1 40 Tf {mode} Tr 50 50 Td (A) Tj ET"));
            Ink.Count(before, Ink.IsBlue).Should().Be(paints ? 1600 : 0, $"Tr {mode} {(paints ? "paints" : "does not paint")}");
        }
    }

    [Fact]
    public void ClipModeText_AccumulatesAcrossShowOperators_UntilET()
    {
        // Two Tj in one text object: the clip is the union of both glyphs.
        using var bmp = Render(BoxFont("BT /F1 20 Tf 7 Tr 20 20 Td (A) Tj 80 80 Td (A) Tj ET 1 0 0 rg 0 0 200 200 re f"));
        Ink.Count(bmp, Ink.IsRed).Should().BeInRange(780, 820, "two 20 x 20 glyphs");
        Ink.IsRed(Ink.At(bmp, 30, 30)).Should().BeTrue();
        Ink.IsRed(Ink.At(bmp, 110, 110)).Should().BeTrue();
    }

    [Fact]
    public void ClipModeText_IsDroppedByQ()
    {
        using var bmp = Render(BoxFont("q BT /F1 20 Tf 7 Tr 20 20 Td (A) Tj ET Q 1 0 0 rg 0 0 200 200 re f"));
        Ink.Count(bmp, Ink.IsRed).Should().BeGreaterThan(38000, "Q restores the clip the text object set");
    }

    [Fact]
    public void ClipModeTextObjectThatShowsNothing_LeavesTheClipAlone()
    {
        // Tr 7 with no glyph shown adds nothing to the clip: mutool,
        // pdftocairo and Ghostscript all paint the whole page after ET.
        using var bmp = Render(BoxFont("BT /F1 20 Tf 7 Tr ET 1 0 0 rg 0 0 200 200 re f"));
        Ink.Count(bmp, Ink.IsRed).Should().Be(40000);
    }

    [Fact]
    public void Type3Advance_IsMissingWidth_WhenWidthsDoNotCoverTheCode()
    {
        // /Widths covers only 'A'; 'B' advances by /MissingWidth (default 0, §9.2.4), not
        // d1's wx = 3000, so 'A' is drawn over 'B'. mutool and pdftocairo agree, and so does
        // the walker that places text for extraction and redaction; Ghostscript takes wx (#2434).
        var f = new MigrationFixture();
        var font = f.AddType3Font(new[] { Square, "3000 0 0 0 1000 1000 d1 0 0 1000 1000 re f" }, new[] { 1500.0 },
            extra: "");
        var pdf = f.Build($"/Font << /F1 {font} 0 R >>", "BT /F1 10 Tf 20 100 Td (BA) Tj ET");
        using var bmp = Render(pdf);
        BoxAt(bmp, 20, 100, 10, "B, and A on top of it");
        Ink.Count(bmp).Should().Be(100, "one 10 pt square: nothing drawn 30 pt on");
    }

    [Fact]
    public void Type3D1BBox_ClipsMarksOutsideTheDeclaredGlyphBox()
    {
        // d1 declares 0 0 500 1000; the CharProc paints 1000 wide. §9.6.5:
        // marks outside the box are clipped by every reference renderer.
        var f = new MigrationFixture();
        var font = f.AddType3Font(new[] { "1500 0 0 0 500 1000 d1 0 0 1000 1000 re f" }, new[] { 1500.0 });
        using var bmp = Render(f.Build($"/Font << /F1 {font} 0 R >>", "BT /F1 20 Tf 20 100 Td (A) Tj ET"));
        var b = Ink.Bounds(bmp)!.Value;
        b.Right.Should().BeApproximately(30, 1, "clipped at 500 glyph units = 10 pt");
    }

    [Fact]
    public void Type3D0Glyph_UsesTheTextColour()
    {
        // d0: the glyph's colour comes from the graphics state (§9.6.5),
        // and a colour operator inside a d0 CharProc is honoured.
        var f = new MigrationFixture();
        var font = f.AddType3Font(new[] { "1500 0 d0 0 0 1000 1000 re f", "1500 0 d0 0 1 0 rg 0 0 1000 1000 re f" },
            new[] { 1500.0, 1500.0 });
        using var bmp = Render(f.Build($"/Font << /F1 {font} 0 R >>", "1 0 0 rg BT /F1 20 Tf 20 100 Td (AB) Tj ET"));
        Ink.IsRed(Ink.At(bmp, 30, 110)).Should().BeTrue("d0 glyph takes the text colour");
        Ink.IsGreen(Ink.At(bmp, 60, 110)).Should().BeTrue("d0 glyph may set its own colour");
    }

    [Fact]
    public void Type3FontMatrix_ScalesAndRotatesGlyphSpace()
    {
        // FontMatrix 0 0.001 -0.001 0 0 0 rotates glyph space 90°: the box
        // occupies x -10..0 relative to the pen, and the advance maps through
        // the matrix too: (1500, 0) → (0, 1.5), so the x advance is zero.
        var f = new MigrationFixture();
        var font = f.AddType3Font(new[] { Square }, new[] { 1500.0 }, fontMatrix: "0 0.001 -0.001 0 0 0");
        using var bmp = Render(f.Build($"/Font << /F1 {font} 0 R >>", "BT /F1 10 Tf 100 100 Td (AA) Tj ET"));
        var b = Ink.Bounds(bmp)!.Value;
        b.Left.Should().BeApproximately(90, 1);
        b.Right.Should().BeApproximately(100, 1);
        b.Bottom.Should().BeApproximately(100, 1);
        b.Top.Should().BeApproximately(110, 1);
    }

    [Fact]
    public void Type3GlyphWithResources_DrawsAFormFromTheFontsResources()
    {
        var f = new MigrationFixture();
        var form = f.AddForm("0 0 1000 1000", "0 0 1 rg 0 0 1000 1000 re f");
        var font = f.AddType3Font(new[] { "1500 0 d0 /Fm0 Do" }, new[] { 1500.0 },
            extra: $"/Resources << /XObject << /Fm0 {form} 0 R >> >>");
        using var bmp = Render(f.Build($"/Font << /F1 {font} 0 R >>", "BT /F1 20 Tf 20 100 Td (A) Tj ET"));
        Ink.Count(bmp, Ink.IsBlue).Should().BeInRange(390, 410, "a 20 x 20 box from the glyph's form");
    }

    [Fact]
    public void Type3GlyphFilledWithAPattern_AnchorsTheCellAtEachGlyphsOwnPen()
    {
        // §8.7.2: a pattern selected in a glyph procedure maps onto that glyph's
        // space, so every glyph starts its own cell. The cell's 300-unit red
        // corner sits at each pen (20 and 35); the 3000-unit step puts the next
        // cell beyond the glyph. Mutool, pdftocairo and Ghostscript agree. The
        // walker lays out the whole string before the renderer draws, so this
        // also pins that each glyph enters the walker at its own pen (#2386).
        var f = new MigrationFixture();
        var pattern = f.AddStream("<< /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 3000 3000] " +
                                  "/XStep 3000 /YStep 3000 /Resources << >> >>", "1 0 0 rg 0 0 300 300 re f");
        var font = f.AddType3Font(new[] { "1500 0 d0 /Pattern cs /P scn 0 0 1000 1000 re f" }, new[] { 1500.0 },
            extra: $"/Resources << /Pattern << /P {pattern} 0 R >> >>");
        using var bmp = Render(f.Build($"/Font << /F1 {font} 0 R >>", "BT /F1 10 Tf 20 100 Td (AA) Tj ET"));
        foreach (var pen in new[] { 20.0, 35.0 })
        {
            Ink.IsRed(Ink.At(bmp, pen + 1.5, 101.5)).Should().BeTrue($"the cell's corner at the pen x={pen}");
            Ink.IsInk(Ink.At(bmp, pen + 6, 106)).Should().BeFalse($"the rest of the cell at x={pen} is empty");
        }
    }

    [Fact]
    public void Type3GlyphThatShowsItsOwnFont_DoesNotRecurseForever()
    {
        // A CharProc that shows text in its own font: the nested glyph is the
        // same stream, which every reader refuses to re-enter.
        var f = new MigrationFixture();
        var font = f.AddType3Font(new[] { "1500 0 0 0 1000 1000 d1 0 0 1000 1000 re f BT /F1 1 Tf (A) Tj ET" },
            new[] { 1500.0 });
        var fontRef = font;
        var pdf = f.Build($"/Font << /F1 {fontRef} 0 R >>", "BT /F1 20 Tf 20 100 Td (A) Tj ET");
        using var bmp = Render(pdf);
        Ink.Count(bmp).Should().BeGreaterThan(300);
    }

    [Fact]
    public void Type3InvisibleText_StillAdvancesThePen()
    {
        using var bmp = Render(BoxFont("BT /F1 10 Tf 20 100 Td 3 Tr (A) Tj 0 Tr (A) Tj ET"));
        Ink.IsInk(Ink.At(bmp, 25, 105)).Should().BeFalse();
        BoxAt(bmp, 35, 100, 10, "visible glyph after an invisible one");
    }

    [Fact]
    public void Type3TextHiddenByOptionalContent_PaintsNothing()
    {
        var f = new MigrationFixture();
        var font = f.AddType3Font(new[] { Square }, new[] { 1500.0 });
        var ocg = f.Add("<< /Type /OCG /Name (off) >>");
        f.CatalogExtra = $"/OCProperties << /OCGs [{ocg} 0 R] /D << /OFF [{ocg} 0 R] >> >>";
        var pdf = f.Build($"/Font << /F1 {font} 0 R >> /Properties << /OC1 {ocg} 0 R >>",
            "/OC /OC1 BDC BT /F1 10 Tf 20 100 Td (A) Tj ET EMC BT /F1 10 Tf 20 50 Td (A) Tj ET");
        using var bmp = Render(pdf);
        Ink.IsInk(Ink.At(bmp, 25, 105)).Should().BeFalse("the OFF group hides the first glyph");
        BoxAt(bmp, 20, 50, 10, "content outside the marked section");
    }
}
