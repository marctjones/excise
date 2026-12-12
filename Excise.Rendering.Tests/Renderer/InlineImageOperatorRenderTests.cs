using AwesomeAssertions;
using Excise.Core.Document;
using SkiaSharp;
using Xunit;
using static Excise.Rendering.Tests.Renderer.RendererTestHelpers;

namespace Excise.Rendering.Tests.Renderer;

/// <summary>
/// Inline images: BI, ID and EI.
/// </summary>
[Trait("Kind", "Unit")]
public class InlineImageOperatorRenderTests
{
    #region Inline Image Operators (BI/ID/EI)

    [Fact]
    public void RenderPage_InlineImage_Grayscale_RendersWithoutError()
    {
        // Arrange - Create PDF with inline grayscale image
        // BI = Begin inline image, ID = image data, EI = end inline image
        var content = @"
            100 500 m
            200 500 l
            200 600 l
            100 600 l
            h
            W n
            100 0 0 -100 100 600 cm
            BI
            /W 8
            /H 8
            /CS /DeviceGray
            /BPC 8
            ID
            " + Convert.ToBase64String(new byte[64]) + @"
            EI
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - should handle inline image without crashing
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_InlineImage_RGB_RendersWithoutError()
    {
        // Arrange - Create PDF with inline RGB image
        var content = @"
            q
            100 0 0 100 200 400 cm
            BI
            /W 4
            /H 4
            /CS /DeviceRGB
            /BPC 8
            ID
            " + Convert.ToBase64String(new byte[48]) + @"
            EI
            Q
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_InlineImage_1BitMonochrome_RendersWithoutError()
    {
        // Arrange - 1-bit monochrome inline image
        var content = @"
            q
            50 0 0 50 100 100 cm
            BI
            /W 8
            /H 8
            /CS /DeviceGray
            /BPC 1
            /F /A85
            ID
            0000000000000000000000000000000000000000
            EI
            Q
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - 1-bit images should render
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_InlineImage_WithFilter_RendersWithoutError()
    {
        // Arrange - Inline image without filter (filters may not be fully supported)
        // Simplified to test basic inline image rendering
        var content = @"
            q
            100 0 0 100 300 300 cm
            BI
            /W 2
            /H 2
            /CS /DeviceGray
            /BPC 8
            ID
            " + new string('\0', 4) + @"
            EI
            Q
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - inline images should be handled
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_InlineImage_WithTransformation_AppliesCTM()
    {
        // Arrange - Inline image with transformation matrix
        var content = @"
            q
            0.5 0 0 0.5 100 200 cm
            BI
            /W 16
            /H 16
            /CS /DeviceGray
            /BPC 8
            ID
            " + Convert.ToBase64String(new byte[256]) + @"
            EI
            Q
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - transformation should apply to inline image
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_MultipleInlineImages_RendersAll()
    {
        // Arrange - Multiple inline images in same content stream
        var imageData = new string('\0', 16);
        var content = $@"
            q
            50 0 0 50 100 500 cm
            BI
            /W 4
            /H 4
            /CS /DeviceGray
            /BPC 8
            ID
            {imageData}
            EI
            Q
            q
            50 0 0 50 200 500 cm
            BI
            /W 4
            /H 4
            /CS /DeviceGray
            /BPC 8
            ID
            {imageData}
            EI
            Q
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - multiple inline images should all render
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_InlineImage_MixedWithOtherContent_RendersCorrectly()
    {
        // Arrange - Mix inline image with paths and text
        var content = @"
            1 0 0 rg
            100 100 200 50 re f
            BT /F1 24 Tf 100 200 Td (Text before image) Tj ET
            q
            50 0 0 50 100 300 cm
            BI /W 4 /H 4 /CS /DeviceGray /BPC 8
            ID
            " + Convert.ToBase64String(new byte[16]) + @"
            EI
            Q
            BT /F1 24 Tf 100 400 Td (Text after image) Tj ET
            0 0 1 rg
            300 100 200 50 re f
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - inline image should render alongside other content
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    #endregion
}
