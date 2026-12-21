using AwesomeAssertions;
using SkiaSharp;
using static Excise.Rendering.Tests.RendererMigration.MigrationFixture;

namespace Excise.Rendering.Tests.RendererMigration;

/// <summary>
/// Tiling patterns (ISO 32000-2 §8.7.3) as painted cells, for #2386: the
/// renderer replays each cell's content stream, and step 1 moves that replay
/// onto the walker. Every cell here is a 10 x 10 pattern-space tile whose
/// lower-left 5 x 5 quarter is painted, so the expected colour at any point
/// is arithmetic on the pattern matrix.
/// </summary>
[Trait("Kind", "Unit")]
public class TilingPatternMigrationTests
{
    private const string QuarterCell = "1 0 0 rg 0 0 5 5 re f";

    private static byte[] Tiled(string pageContent, string cell = QuarterCell, string patternExtra = "",
        string bbox = "0 0 10 10", string steps = "/XStep 10 /YStep 10", int paintType = 1,
        string pageResources = "", Action<MigrationFixture, int>? more = null)
    {
        var f = new MigrationFixture();
        var pattern = f.AddStream($"<< /Type /Pattern /PatternType 1 /PaintType {paintType} /TilingType 1 " +
                                  $"/BBox [{bbox}] {steps} /Resources << >> {patternExtra} >>", cell);
        more?.Invoke(f, pattern);
        return f.Build($"/Pattern << /P {pattern} 0 R >> /ColorSpace << /U [/Pattern /DeviceRGB] >> {pageResources}", pageContent);
    }

    private static bool Painted(SKBitmap bmp, double x, double y) => Ink.IsRed(Ink.At(bmp, x, y));

    [Fact]
    public void FilledRectangle_ShowsTheCellRepeatedFromThePatternOrigin()
    {
        // The pattern's origin is the page origin, not the rectangle's corner.
        using var bmp = Render(Tiled("/Pattern cs /P scn 23 23 100 100 re f"));
        Painted(bmp, 32, 32).Should().BeTrue("cell at 30..35");
        Painted(bmp, 37, 37).Should().BeFalse("the unpainted three quarters");
        Painted(bmp, 42, 32).Should().BeTrue();
        Painted(bmp, 21, 21).Should().BeFalse("outside the filled rectangle");
        Painted(bmp, 24, 24).Should().BeTrue("cell 20..25 clipped to the rectangle");
    }

    [Fact]
    public void PatternMatrix_ScalesAndOffsetsTheTiling()
    {
        // /Matrix [2 0 0 2 3 0]: 20 x 20 tiles whose painted quarter is x 3..13.
        using var bmp = Render(Tiled("/Pattern cs /P scn 0 0 200 200 re f", patternExtra: "/Matrix [2 0 0 2 3 0]"));
        Painted(bmp, 4, 1).Should().BeTrue();
        Painted(bmp, 2, 1).Should().BeFalse("the matrix offset moves the first painted column to x = 3");
        Painted(bmp, 12, 9).Should().BeTrue();
        Painted(bmp, 14, 9).Should().BeFalse();
        Painted(bmp, 24, 1).Should().BeTrue("next tile at 23");
    }

    [Fact]
    public void PatternSpace_IsThePagesDefaultSpace_NotTheCurrentCtm()
    {
        // §8.7.2: a page-level pattern maps to the page's default space, so a
        // cm before the fill moves the rectangle but not the tiling phase.
        using var bmp = Render(Tiled("/Pattern cs /P scn 3 0 0 3 7 7 cm 0 0 40 40 re f"));
        Painted(bmp, 12, 12).Should().BeTrue("cell 10..15 in page space");
        Painted(bmp, 17, 17).Should().BeFalse();
    }

    [Fact]
    public void PatternSelectedInsideAForm_MapsToTheFormsSpace()
    {
        // §8.7.2: a pattern used inside a form XObject maps to the form's
        // default space, which here is offset by the form /Matrix.
        using var bmp = Render(Tiled("/Fm Do", more: (f, pattern) =>
        {
            var form = f.AddForm("0 0 200 200", "/Pattern cs /P scn 0 0 100 100 re f",
                $"/Matrix [1 0 0 1 3 3] /Resources << /Pattern << /P {pattern} 0 R >> >>");
            form.Should().Be(5, "the page's /XObject entry names object 5");
        }, pageResources: "/XObject << /Fm 5 0 R >>"));
        Painted(bmp, 4, 4).Should().BeTrue("first cell 3..8 in page space");
        Painted(bmp, 2, 2).Should().BeFalse();
        Painted(bmp, 14, 14).Should().BeTrue("next cell 13..18");
    }

    [Fact]
    public void StepsLargerThanTheBBox_LeaveGapsBetweenCells()
    {
        using var bmp = Render(Tiled("/Pattern cs /P scn 0 0 200 200 re f", cell: "1 0 0 rg 0 0 10 10 re f",
            steps: "/XStep 20 /YStep 30"));
        Painted(bmp, 5, 5).Should().BeTrue();
        Painted(bmp, 15, 5).Should().BeFalse("x 10..20 is the gap");
        Painted(bmp, 25, 5).Should().BeTrue();
        Painted(bmp, 5, 20).Should().BeFalse("y 10..30 is the gap");
        Painted(bmp, 5, 35).Should().BeTrue();
    }

    [Fact]
    public void StepsSmallerThanTheBBox_OverlapTheCells_LaterCellsOnTop()
    {
        // A 20 x 20 cell (red left half, blue right half) stepped by 10:
        // every point is covered twice, and the cell to the right is drawn
        // later, so its red left half lies on top. The whole fill is red.
        using var bmp = Render(Tiled("/Pattern cs /P scn 0 0 100 100 re f",
            cell: "1 0 0 rg 0 0 10 20 re f 0 0 1 rg 10 0 10 20 re f", bbox: "0 0 20 20"));
        Ink.Count(bmp, Ink.IsBlue).Should().BeLessThan(250, "only the last column shows blue");
        Painted(bmp, 55, 55).Should().BeTrue();
    }

    [Fact]
    public void NegativeSteps_TileTheSameAsPositiveOnes()
    {
        using var bmp = Render(Tiled("/Pattern cs /P scn 0 0 200 200 re f", steps: "/XStep -10 /YStep -10"));
        Painted(bmp, 12, 12).Should().BeTrue();
        Painted(bmp, 17, 17).Should().BeFalse();
    }

    [Fact]
    public void UncolouredPattern_PaintsTheTint_AndIgnoresColourOperatorsInTheCell()
    {
        // PaintType 2 (§8.7.3.3): the cell's 0 1 0 rg is ignored; the tint
        // from scn is used for both fill and stroke operators in the cell.
        using var bmp = Render(Tiled("/U cs 0 0 1 /P scn 0 0 200 200 re f",
            cell: "0 1 0 rg 0 0 5 5 re f 0 1 0 RG 1 w 6 6 m 9 9 l S", paintType: 2));
        Ink.IsBlue(Ink.At(bmp, 12, 12)).Should().BeTrue();
        Ink.Count(bmp, Ink.IsGreen).Should().Be(0);
        Ink.Count(bmp, Ink.IsBlue).Should().BeGreaterThan(10000);
    }

    [Fact]
    public void StrokeWithAPattern_PaintsTheCellsInsideTheStrokeOutline()
    {
        // §8.7.3.1: a pattern stroke fills the stroke's outline with the pattern.
        using var bmp = Render(Tiled("/Pattern CS /P SCN 20 w 0 100 m 200 100 l S", cell: "1 0 0 rg 0 0 10 10 re f",
            steps: "/XStep 20 /YStep 20"));
        Painted(bmp, 5, 105).Should().BeTrue("cell 100..110 inside the 90..110 band");
        Painted(bmp, 15, 105).Should().BeFalse("x gap");
        Painted(bmp, 5, 95).Should().BeFalse("y gap 90..100");
        Painted(bmp, 5, 85).Should().BeFalse("cell 80..90 lies below the stroke");
        var b = Ink.Bounds(bmp)!.Value;
        b.Bottom.Should().BeApproximately(100, 1, "the only painted cell row inside the band");
        b.Top.Should().BeApproximately(110, 1, "the stroke's top edge");
    }

    [Fact]
    public void DashedPatternStroke_AndStrokeAlpha_ApplyToTheOutline()
    {
        using var bmp = Render(Tiled("/Pattern CS /P SCN /A gs 20 w [40 40] 0 d 0 100 m 200 100 l S",
            cell: "1 0 0 rg 0 0 10 10 re f", pageResources: "/ExtGState << /A << /CA 0.5 >> >>"));
        var halfRed = Ink.At(bmp, 20, 100);
        ((int)halfRed.Green).Should().BeInRange(118, 138, "CA 0.5 red over white");
        Ink.IsInk(Ink.At(bmp, 60, 100)).Should().BeFalse("dash gap 40..80");
        Ink.IsInk(Ink.At(bmp, 100, 100)).Should().BeTrue();
    }

    [Fact]
    public void UncolouredPatternStroke_UsesTheStrokeTint()
    {
        using var bmp = Render(Tiled("/U CS 0 0 1 /P SCN 20 w 0 100 m 200 100 l S", paintType: 2,
            cell: "0 0 10 10 re f"));
        Ink.IsBlue(Ink.At(bmp, 5, 105)).Should().BeTrue();
    }

    [Fact]
    public void PatternStrokeUnderASoftMask_IsMasked()
    {
        var pdf = Tiled("/Pattern CS /P SCN /SM gs 20 w 0 100 m 200 100 l S", cell: "1 0 0 rg 0 0 10 10 re f",
            more: (f, _) => f.AddForm("0 0 200 200", "1 g 0 0 100 200 re f", "/Group << /S /Transparency /CS /DeviceGray >>"),
            pageResources: "/ExtGState << /SM << /SMask << /S /Luminosity /G 5 0 R >> >> >>");
        using var bmp = Render(pdf);
        Painted(bmp, 5, 105).Should().BeTrue("left half: opaque mask");
        var right = Ink.Bounds(bmp)!.Value;
        right.Right.Should().BeLessThanOrEqualTo(101, "right half: black mask, transparent");
    }

    [Fact]
    public void PatternFillUnderConstantAlpha_IsBlended()
    {
        using var bmp = Render(Tiled("/Pattern cs /P scn /A gs 0 0 200 200 re f", pageResources: "/ExtGState << /A << /ca 0.5 >> >>"));
        var c = Ink.At(bmp, 12, 12);
        ((int)c.Red).Should().BeGreaterThan(240);
        ((int)c.Green).Should().BeInRange(118, 138);
    }

    [Fact]
    public void PatternInsideAPatternCell_MapsToTheOuterCellsSpace()
    {
        // §8.7.2 NOTE 1 (#2247): the inner pattern's /Matrix lands in the
        // outer cell. Outer: 40 x 40 cells, paint 0..20 with the inner
        // pattern; inner: 10 x 10 cells, painted quarter 0..5.
        var f = new MigrationFixture();
        var inner = f.AddStream("<< /Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 10 10] /XStep 10 /YStep 10 /Resources << >> >>",
            QuarterCell);
        var outer = f.AddStream("<< /Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 40 40] /XStep 40 /YStep 40 " +
                                $"/Matrix [1 0 0 1 5 0] /Resources << /Pattern << /In {inner} 0 R >> >> >>",
            "/Pattern cs /In scn 0 0 20 20 re f");
        using var bmp = Render(f.Build($"/Pattern << /P {outer} 0 R >>", "/Pattern cs /P scn 0 0 200 200 re f"));
        Painted(bmp, 7, 2).Should().BeTrue("inner cell at outer origin 5");
        Painted(bmp, 3, 2).Should().BeFalse();
        Painted(bmp, 30, 2).Should().BeFalse("outer cell paints only its 20 x 20 corner");
        Painted(bmp, 47, 2).Should().BeTrue("next outer cell at 45");
    }

    [Fact]
    public void TextInsideAPatternCell_IsDrawnInEveryCell()
    {
        var f = new MigrationFixture();
        var font = f.AddType3Font(new[] { TextPositioningMigrationTests.Square }, new[] { 1000.0 });
        var pattern = f.AddStream("<< /Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 20 20] /XStep 20 /YStep 20 " +
                                  $"/Resources << /Font << /F1 {font} 0 R >> >> >>", "1 0 0 rg BT /F1 5 Tf 2 2 Td (A) Tj ET");
        using var bmp = Render(f.Build($"/Pattern << /P {pattern} 0 R >>", "/Pattern cs /P scn 0 0 200 200 re f"));
        Ink.Count(bmp, Ink.IsRed).Should().Be(100 * 25, "one 5 x 5 glyph per 20 x 20 cell");
    }

    [Fact]
    public void ImageAndShadingInsideACell_AreDrawn()
    {
        var f = new MigrationFixture();
        var image = f.Add("<< /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceRGB /BitsPerComponent 8 >>",
            new byte[] { 0, 0, 255 });
        var pattern = f.AddStream("<< /Type /Pattern /PatternType 1 /PaintType 1 /TilingType 2 /BBox [0 0 20 20] /XStep 20 /YStep 20 " +
                                  $"/Resources << /XObject << /Im {image} 0 R >> >> >>", "q 10 0 0 10 0 0 cm /Im Do Q");
        using var bmp = Render(f.Build($"/Pattern << /P {pattern} 0 R >>", "/Pattern cs /P scn 0 0 200 200 re f"));
        Ink.Count(bmp, Ink.IsBlue).Should().BeInRange(10000 - 400, 10000 + 400);
    }

    [Theory]
    [InlineData("/BBox [0 0 0 10] /XStep 10 /YStep 10", "a zero-width /BBox")]
    [InlineData("/BBox [0 0 10 10] /XStep 0 /YStep 10", "a zero /XStep")]
    [InlineData("/BBox [0 0 10] /XStep 10 /YStep 10", "a short /BBox")]
    public void UnusableCellGeometry_DoesNotPaintTheCell(string geometry, string what)
    {
        var f = new MigrationFixture();
        var pattern = f.AddStream($"<< /Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 {geometry} /Resources << >> >>", QuarterCell);
        using var bmp = Render(f.Build($"/Pattern << /P {pattern} 0 R >>", "/Pattern cs /P scn 0 0 200 200 re f"));
        Ink.Count(bmp, Ink.IsRed).Should().Be(0, what);
    }

    [Fact]
    public void UnknownPatternName_AndNonStreamPattern_DoNotPaintTheirCells()
    {
        var f = new MigrationFixture();
        var dictOnly = f.Add("<< /Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 10 10] /XStep 10 /YStep 10 >>");
        var unknownType = f.Add("<< /Type /Pattern /PatternType 9 >>");
        var empty = f.AddStream("<< /Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 10 10] /XStep 10 /YStep 10 >>", "");
        using var bmp = Render(f.Build($"/Pattern << /D {dictOnly} 0 R /T {unknownType} 0 R /E {empty} 0 R >>",
            "/Pattern cs /D scn 0 0 50 50 re f /T scn 60 0 50 50 re f /E scn 120 0 50 50 re f /Nope scn 0 60 50 50 re f " +
            "/Pattern CS /Nope SCN 0 150 m 200 150 l S"));
        // #2421: the unknown stroke pattern still draws a black line here.
        Ink.Count(bmp, Ink.IsRed).Should().Be(0);
    }

    [Fact(Skip = "#2420: sub-pixel cells hit the 4,096-tile cap; mutool, pdftocairo and Ghostscript cover the shape")]
    public void ManyTinyCells_StillCoverTheShape()
    {
        // 0.5 pt cells over a 150 x 150 fill: far more than one cell per pixel.
        using var bmp = Render(Tiled("/Pattern cs /P scn 0 0 150 150 re f", cell: "1 0 0 rg 0 0 0.5 0.5 re f",
            bbox: "0 0 0.5 0.5", steps: "/XStep 0.5 /YStep 0.5"));
        Ink.Count(bmp, Ink.IsRed).Should().BeGreaterThan(150 * 150 * 9 / 10);
    }

    [Fact]
    public void PatternFillOnADeviceCmykPage_IsPainted()
    {
        var f = new MigrationFixture();
        var pattern = f.AddStream("<< /Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 10 10] /XStep 10 /YStep 10 /Resources << >> >>",
            "0 1 1 0 k 0 0 5 5 re f");
        using var bmp = Render(f.Build($"/Pattern << /P {pattern} 0 R >>", "0 0 1 0 k 0 0 200 200 re f /Pattern cs /P scn 0 0 200 200 re f",
            pageExtra: "/Group << /S /Transparency /CS /DeviceCMYK >>"));
        Ink.IsRed(Ink.At(bmp, 12, 12)).Should().BeTrue();
        var yellow = Ink.At(bmp, 17, 17);
        ((int)yellow.Blue).Should().BeLessThan(80, "the yellow backdrop shows between cells");
        ((int)yellow.Green).Should().BeGreaterThan(200);
    }
}
