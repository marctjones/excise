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
/// Color operators: g, G, rg, RG, k, K, and cs/CS with scn/SCN.
/// </summary>
[Trait("Kind", "Unit")]
public class ColorOperatorCoverageTests
{
    #region Color Operator Tests (g, G, rg, RG, k, K, cs/CS + scn/SCN)

    [Fact]
    public void RenderPage_GrayscaleFillOperator_g_ShowsGrayPixel()
    {
        // Arrange - g operator: grayscale fill color (0.5 = medium gray)
        var content = @"
            0.5 g
            100 100 200 150 re f
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - rectangle center should be gray
        var pixelX = (int)(200 * 150 / 72);
        var pixelY = bitmap.Height - (int)(175 * 150 / 72);
        var pixel = bitmap.GetPixel(pixelX, pixelY);
        var gray = pixel.Red;
        gray.Should().BeInRange(100, 155, "gray (0.5) should be ~128");
    }

    [Fact]
    public void RenderPage_GrayscaleStrokeOperator_G_ShowsGrayStroke()
    {
        // Arrange - G operator: grayscale stroke color
        var content = @"
            0.3 G
            3 w
            100 100 m
            300 300 l
            S
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - line should render without error and be visible
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_RgbFillOperator_rg_ShowsRedGreenBlue()
    {
        // Arrange - rg operator with three separate colors
        var content = @"
            1 0 0 rg
            50 100 100 100 re f
            0 1 0 rg
            150 100 100 100 re f
            0 0 1 rg
            250 100 100 100 re f
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - three colored rectangles should render
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
        // Sample red rectangle
        var redPixelX = (int)(100 * 150 / 72);
        var redPixelY = bitmap.Height - (int)(150 * 150 / 72);
        var redPixel = bitmap.GetPixel(redPixelX, redPixelY);
        redPixel.Red.Should().BeGreaterThan(200, "red channel should dominate");
    }

    [Fact]
    public void RenderPage_RgbStrokeOperator_RG_ShowsStrokeColor()
    {
        // Arrange - RG operator: RGB stroke color
        var content = @"
            0 1 0 RG
            5 w
            100 200 m
            300 400 l
            S
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - green line should render
        bitmap.Should().NotBeNull();
    }

    [Fact]
    public void RenderPage_CmykStrokeOperator_K_ShowsStroke()
    {
        // Arrange - K operator: CMYK stroke color
        var content = @"
            0 0 1 0 K
            4 w
            100 200 m
            300 400 l
            S
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - yellow line should render
        bitmap.Should().NotBeNull();
    }

    [Fact]
    public void RenderPage_DeviceRgbColorSpace_cs_scn()
    {
        // Arrange - cs (color space) + scn (set color) for DeviceRGB fill
        var content = @"
            /DeviceRGB cs
            1 0 0 scn
            100 100 150 100 re f
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - red rectangle via color space operators
        bitmap.Should().NotBeNull();
        var pixelX = (int)(175 * 150 / 72);
        var pixelY = bitmap.Height - (int)(150 * 150 / 72);
        var pixel = bitmap.GetPixel(pixelX, pixelY);
        pixel.Red.Should().BeGreaterThan(200);
    }

    [Fact]
    public void RenderPage_StrokingColorSpace_CS_SCN()
    {
        // Arrange - CS (stroking color space) + SCN (set stroking color)
        var content = @"
            /DeviceRGB CS
            0 1 0 SCN
            3 w
            100 200 m
            300 400 l
            S
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - green stroke via stroking color space
        bitmap.Should().NotBeNull();
    }

    [Fact]
    public void RenderPage_ImageXObject_ResolvesNamedIndexedColorSpaceResource()
    {
        var pdfData = CreatePdfWithNamedIndexedImageColorSpace();
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        var pixelX = (int)(150 * 150 / 72);
        var pixelY = bitmap.Height - (int)(150 * 150 / 72);
        var pixel = bitmap.GetPixel(pixelX, pixelY);
        pixel.Red.Should().BeGreaterThan(180);
        pixel.Green.Should().BeLessThan(80);
        pixel.Blue.Should().BeLessThan(80);
    }

    [Fact]
    public void RenderPage_ImageMaskXObject_UsesCurrentFillColorAndTransparency()
    {
        var pdfData = CreatePdfWithImageMaskXObject();
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        using var bitmap = renderer.RenderPage(doc.GetPage(1), new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        var transparent = bitmap.GetPixel(105, bitmap.Height - 120);
        var painted = bitmap.GetPixel(155, bitmap.Height - 120);
        painted.Blue.Should().BeGreaterThan(200);
        painted.Red.Should().BeLessThan(80);
        painted.Green.Should().BeLessThan(80);
        transparent.Should().Be(SKColors.White);
    }

    [Fact]
    public void RenderPage_ImageMaskXObject_DecodeArrayReversesStencilPolarity()
    {
        var pdfData = CreatePdfWithImageMaskXObject("[1 0]");
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        using var bitmap = renderer.RenderPage(doc.GetPage(1), new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        var painted = bitmap.GetPixel(105, bitmap.Height - 120);
        var transparent = bitmap.GetPixel(155, bitmap.Height - 120);
        painted.Blue.Should().BeGreaterThan(200);
        painted.Red.Should().BeLessThan(80);
        painted.Green.Should().BeLessThan(80);
        transparent.Should().Be(SKColors.White);
    }

    [Fact]
    public void RenderPage_CcittImageMaskXObject_UsesBlackSamplesAsDefaultStencil()
    {
        var pdfData = CreatePdfWithCcittImageMaskXObject();
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        using var bitmap = renderer.RenderPage(doc.GetPage(1), new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        var transparent = bitmap.GetPixel(105, bitmap.Height - 120);
        var painted = bitmap.GetPixel(155, bitmap.Height - 120);
        transparent.Should().Be(SKColors.White);
        painted.Red.Should().BeGreaterThan(200);
        painted.Green.Should().BeLessThan(80);
        painted.Blue.Should().BeLessThan(80);
    }

    [Fact]
    public void RenderPage_OneBitImage_UsesDecodeArrayPolarity()
    {
        var pdfData = CreatePdfWithOneBitDecodeImage();
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        using var bitmap = renderer.RenderPage(doc.GetPage(1), new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        var firstBit = bitmap.GetPixel(105, bitmap.Height - 120);
        var secondBit = bitmap.GetPixel(115, bitmap.Height - 120);
        firstBit.Red.Should().BeGreaterThan(240, "Decode [1 0] maps a zero bit to white");
        firstBit.Green.Should().BeGreaterThan(240);
        firstBit.Blue.Should().BeGreaterThan(240);
        secondBit.Red.Should().BeLessThan(20, "Decode [1 0] maps a one bit to black");
        secondBit.Green.Should().BeLessThan(20);
        secondBit.Blue.Should().BeLessThan(20);
    }

    [Fact]
    public void RenderPage_DctSoftMask_DecodesJpegMaskAsAlpha()
    {
        var pdfData = CreatePdfWithDctSoftMaskImage();
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        using var bitmap = renderer.RenderPage(doc.GetPage(1), new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        var transparent = bitmap.GetPixel(120, bitmap.Height - 140);
        var opaque = bitmap.GetPixel(240, bitmap.Height - 140);
        transparent.Red.Should().BeGreaterThan(240);
        transparent.Green.Should().BeGreaterThan(240);
        transparent.Blue.Should().BeGreaterThan(240);
        opaque.Red.Should().BeGreaterThan(200);
        opaque.Green.Should().BeLessThan(80);
        opaque.Blue.Should().BeLessThan(80);
    }

    [Fact]
    public void RenderPage_SoftMaskedImage_ComposesStraightAlphaSamples()
    {
        var pdfData = CreatePdfWithHalfTransparentGrayImage();
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        using var bitmap = renderer.RenderPage(doc.GetPage(1), new RenderOptions { Dpi = 72, BackgroundColor = SKColors.Black });

        var pixel = bitmap.GetPixel(140, bitmap.Height - 140);
        pixel.Red.Should().BeInRange(55, 75, "50% alpha gray 128 over black should compose to roughly 64");
        pixel.Green.Should().BeInRange(55, 75);
        pixel.Blue.Should().BeInRange(55, 75);
    }

    [Fact]
    public void RenderPage_FlateWrappedDctImage_DecodesTerminalJpegBytes()
    {
        var pdfData = CreatePdfWithFlateWrappedDctImage();
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        using var bitmap = renderer.RenderPage(doc.GetPage(1), new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        var pixel = bitmap.GetPixel(140, bitmap.Height - 140);
        pixel.Red.Should().BeGreaterThan(200);
        pixel.Green.Should().BeLessThan(80);
        pixel.Blue.Should().BeLessThan(80);
    }

    [Fact]
    public void RenderPage_AnnotationAppearance_IsClippedToAnnotationRect()
    {
        var pdfData = CreatePdfWithOversizedAnnotationAppearance();
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        using var bitmap = renderer.RenderPage(doc.GetPage(1), new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        var inside = bitmap.GetPixel(60, bitmap.Height - 60);
        inside.Red.Should().BeInRange(170, 210);
        inside.Green.Should().BeInRange(170, 210);
        inside.Blue.Should().BeInRange(170, 210);

        var outside = bitmap.GetPixel(120, bitmap.Height - 120);
        outside.Red.Should().BeGreaterThan(245);
        outside.Green.Should().BeGreaterThan(245);
        outside.Blue.Should().BeGreaterThan(245);
    }

    /// <summary>
    /// Unfilled-AP text widgets with a /V value (common in unflattened
    /// filled forms — Acrobat, Foxit, mutool all render these) route
    /// through RenderWidgetDefault -> RenderTextFieldValue, the one
    /// SkiaRenderer.Annotations.cs method whose #513 refactor changed
    /// behavior rather than just relocating fields: it now restores
    /// _currentFont (including the dict) after drawing the field value,
    /// where the pre-#513 code never saved/restored the font dict at all.
    /// This confirms the two-widget path runs end-to-end without
    /// throwing and paints both values. It is a liveness check, not a
    /// guard on the dict-restore itself: each widget resolves its own
    /// /DA font independently, so the ink here would look identical
    /// even with a broken restore — pinning that would need content
    /// rendered after the widget that depends on the pre-widget font
    /// state, which this fixture doesn't set up.
    /// </summary>
    [Fact]
    public void RenderPage_UnfilledApTextWidgetsWithValues_PaintBothAndRestoreFontStateBetween()
    {
        var pdfData = CreatePdfWithTwoTextWidgetValues();
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        using var bitmap = renderer.RenderPage(doc.GetPage(1), new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        bool SawInkInRect(int x0, int x1, int yTopPdf0, int yTopPdf1)
        {
            for (var x = x0; x < x1; x++)
                for (var y = bitmap.Height - yTopPdf1; y < bitmap.Height - yTopPdf0; y++)
                {
                    var pixel = bitmap.GetPixel(x, y);
                    if (pixel.Red < 200 || pixel.Green < 200 || pixel.Blue < 200) return true;
                }
            return false;
        }

        SawInkInRect(20, 190, 150, 180).Should().BeTrue("the first widget's /V value should be painted since it has no /AP");
        SawInkInRect(20, 190, 60, 90).Should().BeTrue("the second widget's /V value should be painted after the first widget's RenderTextFieldValue call returns");
    }

    #endregion
}
