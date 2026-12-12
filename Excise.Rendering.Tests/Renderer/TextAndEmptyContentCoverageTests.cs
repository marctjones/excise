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
/// Text rendering, and empty or minimal page content.
/// </summary>
[Trait("Kind", "Unit")]
public class TextAndEmptyContentCoverageTests
{
    #region Text Rendering Tests

    [Fact]
    public void RenderPage_SimpleText_SingleFont()
    {
        // Arrange - Basic text rendering with Helvetica
        var content = @"
            BT
            /F1 12 Tf
            100 700 Td
            (Hello World) Tj
            ET
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - text should render
        bitmap.Should().NotBeNull();
    }

    #endregion

    #region Empty and Minimal Content Tests

    [Fact]
    public void RenderPage_EmptyContent_ShowsWhiteBackground()
    {
        // Arrange - Page with no content operators
        var pdfData = CreatePdfWithContent("");
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();
        var options = new RenderOptions { BackgroundColor = SKColors.White };

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1), options);

        // Assert - background only
        var centerPixel = bitmap.GetPixel(bitmap.Width / 2, bitmap.Height / 2);
        centerPixel.Should().Be(SKColors.White);
    }

    [Fact]
    public void RenderPage_SingleOperator_JustRectangle()
    {
        // Arrange - Minimal content: one filled rectangle
        var content = @"
            0.5 g
            100 100 200 200 re f
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - simple rectangle renders
        bitmap.Should().NotBeNull();
    }

    #endregion
}
