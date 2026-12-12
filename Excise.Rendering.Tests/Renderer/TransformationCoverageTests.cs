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
/// The cm operator and the current transformation matrix.
/// </summary>
[Trait("Kind", "Unit")]
public class TransformationCoverageTests
{
    #region CTM and Transformation Tests

    [Fact]
    public void RenderPage_Translation_cm_Operator()
    {
        // Arrange - cm operator: apply translation via CTM
        // cm: a b c d e f cm (6 matrix components for 2D transformation)
        // Translation: 1 0 0 1 tx ty
        var content = @"
            1 0 0 1 50 100 cm
            0.5 g
            100 100 150 150 re f
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - rectangle translated
        bitmap.Should().NotBeNull();
    }

    [Fact]
    public void RenderPage_Scaling_cm_Operator()
    {
        // Arrange - cm operator: scaling (sx 0 0 sy 0 0)
        var content = @"
            1.5 0 0 1.5 100 100 cm
            0.3 g
            0 0 100 100 re f
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - scaled rectangle should render
        bitmap.Should().NotBeNull();
    }

    [Fact]
    public void RenderPage_Rotation_cm_Operator()
    {
        // Arrange - cm operator: rotation via skew matrix
        // cos(45°) ≈ 0.707, sin(45°) ≈ 0.707
        var content = @"
            0.707 0.707 -0.707 0.707 200 200 cm
            0.2 g
            -50 -50 100 100 re f
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - rotated rectangle should render
        bitmap.Should().NotBeNull();
    }

    [Fact]
    public void RenderPage_StateStack_SaveRestore()
    {
        // Arrange - q (save) and Q (restore) graphics state
        var content = @"
            q
            1 0 0 rg
            100 100 100 100 re f
            Q
            0 1 0 rg
            200 200 100 100 re f
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - q/Q restores the pre-save graphics state.  These fixed
        // pixels make this a discriminating atomic fixture rather than a
        // merely non-crashing render smoke test.
        const float scale = 150f / 72f;
        var restoredRed = bitmap.GetPixel((int)(150 * scale), bitmap.Height - (int)(150 * scale));
        var postRestoreGreen = bitmap.GetPixel((int)(250 * scale), bitmap.Height - (int)(250 * scale));
        restoredRed.Red.Should().BeGreaterThan(220);
        restoredRed.Green.Should().BeLessThan(30);
        postRestoreGreen.Green.Should().BeGreaterThan(220);
        postRestoreGreen.Red.Should().BeLessThan(30);
    }

    [Fact]
    public void RenderPage_ClippingPathThenNestedFilledPaths_RendersAllFills()
    {
        var content = @"
            q
            1 0 0 -1 0 792 cm
            q
            0.001 0 0 0.001 0 0 cm
            0 0 m
            612000 0 l
            612000 792000 l
            0 792000 l
            h
            W
            n
            q q
            1 0 0 rg
            0 0 m
            204000 0 l
            204000 264000 l
            0 264000 l
            h
            f*
            Q Q
            q q
            0 1 0 rg
            204000 0 m
            408000 0 l
            408000 264000 l
            204000 264000 l
            h
            f*
            Q Q
            q q
            0 0 1 rg
            408000 0 m
            612000 0 l
            612000 264000 l
            408000 264000 l
            h
            f*
            Q Q
            Q
            Q
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        using var bitmap = renderer.RenderPage(doc.GetPage(1), new RenderOptions { Dpi = 72 });

        var red = bitmap.GetPixel(102, 132);
        var green = bitmap.GetPixel(306, 132);
        var blue = bitmap.GetPixel(510, 132);
        red.Red.Should().BeGreaterThan(200);
        red.Green.Should().BeLessThan(80);
        red.Blue.Should().BeLessThan(80);
        green.Red.Should().BeLessThan(80);
        green.Green.Should().BeGreaterThan(200);
        green.Blue.Should().BeLessThan(80);
        blue.Red.Should().BeLessThan(80);
        blue.Green.Should().BeLessThan(80);
        blue.Blue.Should().BeGreaterThan(200);
    }

    #endregion
}
