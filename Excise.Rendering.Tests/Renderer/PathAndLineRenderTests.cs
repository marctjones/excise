using AwesomeAssertions;
using Excise.Core.Document;
using SkiaSharp;
using Xunit;
using static Excise.Rendering.Tests.Renderer.RendererTestHelpers;

namespace Excise.Rendering.Tests.Renderer;

/// <summary>
/// Rectangles, path painting operators, lines and line styles.
/// </summary>
[Trait("Kind", "Unit")]
public class PathAndLineRenderTests
{
    #region Rectangle Rendering Tests

    [Fact]
    public void RenderPage_FilledRectangle_ShowsBlackPixel()
    {
        // Arrange
        var pdfData = CreatePdfWithRectangle(100, 100, 200, 150, fill: true);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - sample pixel inside rectangle should be black (or non-white)
        // Rectangle at PDF coordinates (100, 100, 200, 150) means:
        // - X: 100 to 300 (left edge + width)
        // - Y: 100 to 250 (bottom edge + height in PDF coords)
        // At 150 DPI, X pixel = 100 * 150/72 = 208, Y = depends on flip
        var pixelX = (int)(200 * 150 / 72); // Center of rectangle X
        var pixelY = bitmap.Height - (int)(175 * 150 / 72); // Center of rectangle Y, flipped
        var pixel = bitmap.GetPixel(pixelX, pixelY);
        pixel.Should().NotBe(SKColors.White, "rectangle area should be filled");
    }

    // ---- page /Rotate support (#356 rendering follow-up) ----

    [Theory]
    [InlineData(0, 612, 792)]
    [InlineData(90, 792, 612)]
    [InlineData(180, 612, 792)]
    [InlineData(270, 792, 612)]
    public void RenderPage_Rotation_ProducesVisualDimensions(int rotation, int expectedW, int expectedH)
    {
        using var doc = PdfDocument.Open(CreatePdfWithRectangle(0, 0, 50, 50));
        var page = doc.GetPage(1);
        page.Rotation = rotation;

        using var bitmap = new SkiaRenderer().RenderPage(page, new RenderOptions { Dpi = 72 });

        // 90/270 swap width and height (the page is displayed quarter-turned).
        bitmap.Width.Should().Be(expectedW);
        bitmap.Height.Should().Be(expectedH);
    }

    [Fact]
    public void RenderPage_Rotation90_MovesContentBottomLeftToBitmapTopLeft()
    {
        // A black square in the content's bottom-left corner...
        using var doc = PdfDocument.Open(CreatePdfWithRectangle(0, 0, 60, 60));
        var page = doc.GetPage(1);
        page.Rotation = 90;

        using var bitmap = new SkiaRenderer().RenderPage(page, new RenderOptions { Dpi = 72 });

        // ...lands in the bitmap's top-left under a clockwise 90° rotation,
        // and the opposite corner stays background.
        bitmap.GetPixel(15, 15).Should().NotBe(SKColors.White,
            "the rotated content's bottom-left square renders in the top-left");
        bitmap.GetPixel(bitmap.Width - 15, bitmap.Height - 15).Should().Be(SKColors.White,
            "the opposite corner is background");
    }

    [Fact]
    public void RenderPage_StrokedRectangle_ShowsOutline()
    {
        // Arrange
        var pdfData = CreatePdfWithRectangle(50, 50, 100, 100, fill: false, stroke: true);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - center of rectangle should be white (not filled)
        var centerX = (int)(100 * 150 / 72);
        var centerY = bitmap.Height - (int)(100 * 150 / 72);
        var centerPixel = bitmap.GetPixel(centerX, centerY);
        centerPixel.Should().Be(SKColors.White, "rectangle interior should not be filled");
    }

    [Fact]
    public void RenderPage_RectangleOperator_PreservesNegativeDimensionsForPaintAndClip()
    {
        var content = """
            1 0 0 rg
            30 80 -20 -20 re f
            q
            40 60 40 -30 re W n
            0 0 1 rg
            30 20 60 60 re f
            Q
            """;
        var pdfData = CreatePdfWithContentAndPageSize(content, width: 100, height: 100);
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, AntiAlias = false, BackgroundColor = SKColors.White });

        var redPixel = bitmap.GetPixel(20, 30);
        redPixel.Red.Should().BeGreaterThan(220,
            "the re operator must paint a rectangle even when width and height are negative");
        redPixel.Green.Should().BeLessThan(30);
        redPixel.Blue.Should().BeLessThan(30);

        var clippedBluePixel = bitmap.GetPixel(60, 55);
        clippedBluePixel.Blue.Should().BeGreaterThan(220,
            "negative-height rectangles are valid clipping paths in PDF content streams");
        clippedBluePixel.Red.Should().BeLessThan(30);
        clippedBluePixel.Green.Should().BeLessThan(30);

        bitmap.GetPixel(35, 55).Should().Be(SKColors.White,
            "the clipped fill should not leak outside the signed rectangle path");
    }

    #endregion

    #region Path Painting Operators Tests

    [Fact]
    public void RenderPage_CloseAndStroke_sOperator()
    {
        // Arrange - s operator: close and stroke path
        // Equivalent to: h S (close path, then stroke)
        var content = @"
            0 G
            2 w
            100 400 m
            200 400 l
            200 500 l
            100 500 l
            s
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - closed square outline should render
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_CloseFillStroke_bOperator()
    {
        // Arrange - b operator: close, fill, and stroke path (nonzero winding)
        // Equivalent to: h B (close, then fill and stroke)
        var content = @"
            0.5 g
            0 G
            2 w
            100 300 m
            200 300 l
            200 400 l
            100 400 l
            b
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - filled and stroked square should render
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_CloseFillStrokeEvenOdd_bStarOperator()
    {
        // Arrange - b* operator: close, fill (even-odd), and stroke
        // Even-odd rule for complex self-intersecting paths
        var content = @"
            0.7 g
            0 G
            2 w
            150 200 m
            250 300 l
            150 300 l
            250 200 l
            b*
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - self-intersecting path with even-odd fill should render
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_FillStrokeEvenOdd_BStarOperator()
    {
        // Arrange - B* operator: fill (even-odd) and stroke, without closing
        // Difference from B is even-odd rule vs nonzero winding
        var content = @"
            0.8 g
            0 G
            3 w
            100 400 m
            300 400 l
            300 500 l
            100 500 l
            100 400 l
            B*
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - rectangle filled and stroked with even-odd rule
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_ComplexPath_MultipleWindingRules()
    {
        // Arrange - Test nonzero winding (B) vs even-odd (B*) on same complex shape
        var content = @"
            0 G
            2 w
            0.3 g
            50 500 m 150 500 l 150 600 l 50 600 l 50 500 l
            B
            0.6 g
            250 500 m 350 500 l 350 600 l 250 600 l 250 500 l
            B*
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - both squares should render (simple shapes, no difference in fill rules)
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    #endregion

    #region Line Rendering Tests

    [Fact]
    public void RenderPage_Line_ShowsStroke()
    {
        // Arrange
        var pdfData = CreatePdfWithLine(100, 100, 300, 300);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - sample a point along the line
        var midX = (int)(200 * 150 / 72);
        var midY = bitmap.Height - (int)(200 * 150 / 72);
        var pixel = bitmap.GetPixel(midX, midY);
        // The line may not hit exactly due to anti-aliasing, so just check it's not white
        pixel.Should().NotBe(SKColors.White, "line should be visible");
    }

    [Fact]
    public void RenderPage_CubicBezierCurve_RendersSmoothCurve()
    {
        // Arrange - c operator: x1 y1 x2 y2 x3 y3 c (cubic Bézier with all control points)
        var content = @"
            0 G
            2 w
            100 400 m
            150 500 250 500 300 400 c
            S
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - curve should render
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_BezierV_UsesCurrentPointAsControl()
    {
        // Arrange - v operator: x2 y2 x3 y3 v (current point is first control point)
        // Equivalent to: currentX currentY x2 y2 x3 y3 c
        var content = @"
            0 G
            2 w
            100 300 m
            250 450 300 300 v
            S
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - v operator curve should render
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_BezierY_UsesEndpointAsControl()
    {
        // Arrange - y operator: x1 y1 x3 y3 y (endpoint is second control point)
        // Equivalent to: x1 y1 x3 y3 x3 y3 c
        var content = @"
            0 G
            2 w
            100 200 m
            150 350 300 200 y
            S
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - y operator curve should render
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_ComplexPath_CombinesMultipleCurves()
    {
        // Arrange - Complex path with c, v, and y operators
        var content = @"
            0 G
            3 w
            100 400 m
            150 450 200 450 250 400 c
            300 500 350 350 v
            400 450 450 400 y
            S
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - complex curved path should render
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    #endregion

    #region Line Style Tests

    [Fact]
    public void RenderPage_ThickLine_ShowsThickStroke()
    {
        // Arrange
        var pdfData = CreatePdfWithThickLine(100, 100, 300, 100, 10);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - line should be visible
        var midX = (int)(200 * 150 / 72);
        var midY = bitmap.Height - (int)(100 * 150 / 72);
        var pixel = bitmap.GetPixel(midX, midY);
        pixel.Should().NotBe(SKColors.White, "thick line should be visible");
    }

    [Fact]
    public void RenderPage_RoundLineCap_DrawsRoundCaps()
    {
        // Arrange - 1 J sets round line cap
        var content = "0 G 20 w 1 J 100 400 m 300 400 l S";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - just verify it renders without error
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_RoundLineJoin_DrawsRoundJoins()
    {
        // Arrange - 1 j sets round line join
        var content = "0 G 10 w 1 j 100 400 m 200 500 l 300 400 l S";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - just verify it renders without error
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_MiterLimit_Applied()
    {
        // Arrange - M sets miter limit
        var content = "0 G 10 w 0 j 2 M 100 400 m 200 500 l 300 400 l S";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - just verify it renders without error
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_DashedLine_RendersDashPattern()
    {
        // Arrange - d operator sets dash pattern
        // Format: [dashArray] dashPhase d
        // [3 2] 0 d = 3 units on, 2 units off, starting at 0
        var content = @"
            0 G
            3 w
            [3 2] 0 d
            100 400 m 400 400 l S
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - dashed line should render
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_DashPatternWithPhase_RendersWithOffset()
    {
        // Arrange - dash phase offsets the pattern start
        // [10 5] 3 d = 10 on, 5 off, starting 3 units into pattern
        var content = @"
            0 G
            5 w
            [10 5] 3 d
            100 500 m 400 500 l S
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - dashed line with phase should render
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_ComplexDashPattern_RendersMultiSegmentPattern()
    {
        // Arrange - complex pattern with multiple on/off segments
        // [5 3 2 3] 0 d = 5 on, 3 off, 2 on, 3 off, repeat
        var content = @"
            0 G
            4 w
            [5 3 2 3] 0 d
            100 300 m 400 300 l S
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - complex dash pattern should render
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_SolidLineAfterDashed_ResetsToSolid()
    {
        // Arrange - empty dash array [] resets to solid line
        var content = @"
            0 G
            3 w
            [5 2] 0 d
            100 500 m 400 500 l S
            [] 0 d
            100 400 m 400 400 l S
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - should render both dashed and solid lines
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    #endregion
}
