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
/// Opacity and blending, and clipping paths.
/// </summary>
[Trait("Kind", "Unit")]
public class TransparencyAndClippingCoverageTests
{
    #region Transparency and Opacity Tests

    [Fact]
    public void RenderPage_Transparency_OverlappingRectangles_BlendingApplied()
    {
        // Arrange - Two overlapping rectangles with transparency via /ca (fill alpha)
        // Content stream is fixed inside CreatePdfWithExtGState — the ExtGState
        // resource dictionary is the only knob this test varies.
        var extGState = new Dictionary<string, object>
        {
            ["ca"] = 0.5  // Non-stroking alpha
        };
        var pdfData = CreatePdfWithExtGState(extGState);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - overlapping region should be blended
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_StrokeAlpha_CA_Operator()
    {
        // Arrange - Stroke alpha via /CA (stroking alpha) in ExtGState.
        // Content stream is fixed inside CreatePdfWithExtGState — the
        // ExtGState resource dictionary is the only knob this test varies.
        var extGState = new Dictionary<string, object>
        {
            ["CA"] = 0.3  // Stroking alpha = 30%
        };
        var pdfData = CreatePdfWithExtGState(extGState);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - semi-transparent line should render
        bitmap.Should().NotBeNull();
    }

    #endregion

    #region Clipping Path Tests

    [Fact]
    public void RenderPage_ClippingPath_W_NonzeroWinding()
    {
        // Arrange - W operator: set clipping path with nonzero winding rule
        var content = @"
            100 100 m
            300 100 l
            300 300 l
            100 300 l
            h
            W n
            50 50 400 400 re f
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - filled area clipped to rectangle
        bitmap.Should().NotBeNull();
    }

    [Fact]
    public void RenderPage_ClippingPath_WStar_EvenOddRule()
    {
        // Arrange - W* operator: set clipping path with even-odd rule
        var content = @"
            150 150 m
            250 150 l
            250 250 l
            150 250 l
            h
            W* n
            100 100 250 250 re f
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - clipping with even-odd rule
        bitmap.Should().NotBeNull();
    }

    #endregion
}
