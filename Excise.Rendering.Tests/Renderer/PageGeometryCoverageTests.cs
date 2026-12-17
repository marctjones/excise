using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using Xunit;
using static Excise.Rendering.Tests.Renderer.CoverageTestHelpers;

namespace Excise.Rendering.Tests.Renderer;

/// <summary>
/// Output scaling at various DPIs, and page sizes and boxes.
/// </summary>
[Trait("Kind", "Unit")]
public class PageGeometryCoverageTests
{
    #region DPI Scaling Tests

    [Theory]
    [InlineData(72)]
    [InlineData(96)]
    [InlineData(150)]
    [InlineData(300)]
    [InlineData(600)]
    public void RenderPage_VariousDpis_ScalesDimensionsCorrectly(int dpi)
    {
        // Arrange
        var content = "0.5 g\n100 100 200 200 re f";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();
        var page = doc.GetPage(1);
        var options = new RenderOptions { Dpi = dpi };

        // Act
        using var bitmap = renderer.RenderPage(page, options);

        // Assert - dimensions should scale linearly with DPI
        var expectedWidth = (int)Math.Ceiling(page.Width * dpi / 72);
        var expectedHeight = (int)Math.Ceiling(page.Height * dpi / 72);
        bitmap.Width.Should().Be(expectedWidth, $"at {dpi} DPI");
        bitmap.Height.Should().Be(expectedHeight, $"at {dpi} DPI");
    }

    #endregion

    #region Page Size Tests

    [Fact]
    public void RenderPage_LetterSize_612x792Points()
    {
        // Arrange - US Letter (612 x 792 points)
        var content = "0 G\n2 w\n100 100 m\n500 700 l\nS";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();
        var page = doc.GetPage(1);
        var options = new RenderOptions { Dpi = 72 };

        // Act
        using var bitmap = renderer.RenderPage(page, options);

        // Assert - should be exactly 612 x 792 pixels at 72 DPI
        bitmap.Width.Should().Be(612);
        bitmap.Height.Should().Be(792);
    }

    [Fact]
    public void RenderPage_CustomSmallPage_50x50Points()
    {
        // Arrange - Create PDF with custom small page size
        var pdfData = CreatePdfWithCustomPageSize(50, 50);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();
        var page = doc.GetPage(1);
        var options = new RenderOptions { Dpi = 72 };

        // Act
        using var bitmap = renderer.RenderPage(page, options);

        // Assert - small page should render at correct size
        bitmap.Width.Should().Be(50);
        bitmap.Height.Should().Be(50);
    }

    [Fact]
    public void RenderPage_CustomLargePage_1200x1600Points()
    {
        // Arrange - Large page size
        var pdfData = CreatePdfWithCustomPageSize(1200, 1600);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();
        var page = doc.GetPage(1);
        var options = new RenderOptions { Dpi = 150 };

        // Act
        using var bitmap = renderer.RenderPage(page, options);

        // Assert - dimensions should scale correctly
        var expectedWidth = (int)Math.Ceiling(1200 * 150 / 72.0);
        var expectedHeight = (int)Math.Ceiling(1600 * 150 / 72.0);
        bitmap.Width.Should().Be(expectedWidth);
        bitmap.Height.Should().Be(expectedHeight);
    }

    [Fact]
    public void RenderPage_PatternType6CoonsMesh_RendersMeshArea()
    {
        var path = FindRepoFile("test-pdfs", "pdfjs", "coons-allflags-withfunction.pdf");
        Assert.SkipWhen(path == null,
            "No pdf.js Coons mesh fixture found at test-pdfs/pdfjs/coons-allflags-withfunction.pdf.");

        using var doc = PdfDocument.Open(path);
        var renderer = new SkiaRenderer();

        using var bitmap = renderer.RenderPage(doc.GetPage(1), new RenderOptions { Dpi = 72 });

        var inside = bitmap.GetPixel(300, 400);
        var outside = bitmap.GetPixel(100, 100);
        outside.Red.Should().BeGreaterThan(245);
        outside.Green.Should().BeGreaterThan(245);
        outside.Blue.Should().BeGreaterThan(245);
        inside.Green.Should().BeGreaterThan(80);
        inside.Blue.Should().BeGreaterThan(40);
        inside.Red.Should().BeLessThan(80);
    }

    [Fact]
    public void RenderPage_PatternType2AxialShadingFill_UsesPatternResource()
    {
        var pdfData = CreatePdfWithAxialShadingPatternFill();
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        var y = bitmap.Height - (int)(150 * 150 / 72);
        var left = bitmap.GetPixel((int)(125 * 150 / 72), y);
        var right = bitmap.GetPixel((int)(275 * 150 / 72), y);

        left.Red.Should().BeGreaterThan(left.Blue, "left side of the axial shading should be red-dominant");
        right.Blue.Should().BeGreaterThan(right.Red, "right side of the axial shading should be blue-dominant");
    }

    [Fact]
    public void RenderPage_PatternType1TilingFill_UsesDirectPatternColorSpace()
    {
        var pdfData = CreatePdfWithTilingPatternFill();
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        var pixel = bitmap.GetPixel((int)(150 * 150 / 72), bitmap.Height - (int)(150 * 150 / 72));
        pixel.Blue.Should().BeGreaterThan(180, "the Type 1 pattern cell should paint through direct /Pattern cs");
        pixel.Red.Should().BeLessThan(80);
    }

    [Fact]
    public void RenderPage_PatternType1TilingFill_ClipsContentToPatternBBox()
    {
        var pdfData = CreatePdfWithTilingPatternBBoxClip();
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        using var bitmap = renderer.RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        var redCellPixel = bitmap.GetPixel(106, bitmap.Height - 106);
        redCellPixel.Red.Should().BeGreaterThan(200,
            "pattern content inside the declared BBox should paint");
        redCellPixel.Blue.Should().BeLessThan(80);

        var outsideBBoxPixel = bitmap.GetPixel(116, bitmap.Height - 106);
        outsideBBoxPixel.Red.Should().BeGreaterThan(240,
            "pattern content outside the BBox should be clipped rather than leaking into the step gap");
        outsideBBoxPixel.Green.Should().BeGreaterThan(240);
        outsideBBoxPixel.Blue.Should().BeGreaterThan(240);
    }

    [Fact]
    public void RenderPage_PatternType1ColoredTilingFill_ComposesOverlappingCell()
    {
        var pdfData = CreatePdfWithOverlappingColoredTilingPattern();
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        using var bitmap = renderer.RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        // The cell is 1 0 1 0 k, which mutool draws (0,165,80) and PDFium's SWOP
        // table (#2193) the same; the earlier bound of 180 was set on excise's
        // older CMYK formula, which drew (51,199,103).
        var center = bitmap.GetPixel(250, bitmap.Height - 250);
        center.Green.Should().BeGreaterThan(150,
            "colored tiling patterns with a BBox larger than XStep/YStep should render a composed cell instead of falling back to a solid fill");
        center.Red.Should().BeLessThan(80);
        center.Blue.Should().BeLessThan((byte)130);
        ((int)center.Green).Should().BeGreaterThan(center.Blue + 60);
    }

    [Fact]
    public void RenderPage_MissingPatternFill_DoesNotFallbackToSolidCurrentColor()
    {
        var pdfData = CreatePdfWithMissingTilingPatternFill();
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        using var bitmap = renderer.RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        var center = bitmap.GetPixel(120, bitmap.Height - 120);
        center.Red.Should().BeGreaterThan(240);
        center.Green.Should().BeGreaterThan(240);
        center.Blue.Should().BeGreaterThan(240);
    }

    [Fact]
    public void RenderPage_FunctionBasedShading_EvaluatesAcrossDomain()
    {
        var pdfData = CreatePdfWithFunctionBasedShading();
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        var y = bitmap.Height - (int)(150 * 150 / 72);
        var left = bitmap.GetPixel((int)(125 * 150 / 72), y);
        var right = bitmap.GetPixel((int)(275 * 150 / 72), y);

        ((int)right.Red).Should().BeGreaterThan((int)left.Red + 80,
            "Type 1 shading should evaluate the function at each domain coordinate");
    }

    [Fact]
    public void RenderPage_FunctionBasedShading_MapsVerticalDomainUpwards()
    {
        var pdfData = CreatePdfWithFunctionBasedShading("{ exch pop }\n");
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        var x = (int)(200 * 150 / 72);
        var top = bitmap.GetPixel(x, bitmap.Height - (int)(175 * 150 / 72));
        var bottom = bitmap.GetPixel(x, bitmap.Height - (int)(125 * 150 / 72));

        ((int)top.Red).Should().BeGreaterThan((int)bottom.Red + 80,
            "PDF function-shading domain y should increase upward in page space");
    }

    #endregion
}
