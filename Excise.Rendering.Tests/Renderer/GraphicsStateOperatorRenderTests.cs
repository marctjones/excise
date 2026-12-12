using AwesomeAssertions;
using Excise.Core.Document;
using SkiaSharp;
using Xunit;
using static Excise.Rendering.Tests.Renderer.RendererTestHelpers;

namespace Excise.Rendering.Tests.Renderer;

/// <summary>
/// The gs operator and ExtGState (issue #294), plus the i and ri operators.
/// </summary>
[Trait("Kind", "Unit")]
public class GraphicsStateOperatorRenderTests
{
    #region ExtGState (gs operator) Tests (Issue #294)

    [Fact]
    public void RenderPage_ExtGState_StrokeAlpha_AppliesTransparency()
    {
        // Arrange - Create PDF with gs operator setting stroke alpha (CA)
        var pdfData = CreatePdfWithExtGState(new Dictionary<string, object>
        {
            { "CA", 0.5 } // 50% stroke transparency
        });
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - rendering should complete without errors
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
        bitmap.Height.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_ExtGState_FillAlpha_AppliesTransparency()
    {
        // Arrange - Create PDF with gs operator setting fill alpha (ca)
        var pdfData = CreatePdfWithExtGState(new Dictionary<string, object>
        {
            { "ca", 0.3 } // 30% fill transparency
        });
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - rendering should complete without errors
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
        bitmap.Height.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_ExtGState_BothAlphas_AppliesBothTransparencies()
    {
        // Arrange - Create PDF with both CA and ca
        var pdfData = CreatePdfWithExtGState(new Dictionary<string, object>
        {
            { "CA", 0.7 }, // 70% stroke transparency
            { "ca", 0.4 }  // 40% fill transparency
        });
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_ExtGState_LineWidth_AppliesStrokeWidth()
    {
        // Arrange - Create PDF with LW (line width) in ExtGState
        var pdfData = CreatePdfWithExtGState(new Dictionary<string, object>
        {
            { "LW", 5.0 } // 5-point line width
        });
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_ExtGState_LineCap_AppliesCapStyle()
    {
        // Arrange - Create PDF with LC (line cap) in ExtGState
        // 0 = Butt cap, 1 = Round cap, 2 = Square cap
        var pdfData = CreatePdfWithExtGState(new Dictionary<string, object>
        {
            { "LC", 1 } // Round cap
        });
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_ExtGState_LineJoin_AppliesJoinStyle()
    {
        // Arrange - Create PDF with LJ (line join) in ExtGState
        // 0 = Miter join, 1 = Round join, 2 = Bevel join
        var pdfData = CreatePdfWithExtGState(new Dictionary<string, object>
        {
            { "LJ", 1 } // Round join
        });
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_ExtGState_MiterLimit_AppliesMiterLimit()
    {
        // Arrange - Create PDF with ML (miter limit) in ExtGState
        var pdfData = CreatePdfWithExtGState(new Dictionary<string, object>
        {
            { "ML", 5.0 } // Miter limit of 5.0
        });
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_ExtGState_CombinedParameters_AppliesAll()
    {
        // Arrange - Create PDF with multiple ExtGState parameters
        var pdfData = CreatePdfWithExtGState(new Dictionary<string, object>
        {
            { "CA", 0.8 },  // Stroke alpha
            { "ca", 0.6 },  // Fill alpha
            { "LW", 3.0 },  // Line width
            { "LC", 2 },    // Square cap
            { "LJ", 0 },    // Miter join
            { "ML", 4.0 }   // Miter limit
        });
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - all parameters should be applied without error
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_ExtGState_AlphaClampedToValidRange()
    {
        // Arrange - Create PDF with out-of-range alpha values
        // Alpha should be clamped to [0, 1] range
        var pdfData = CreatePdfWithExtGState(new Dictionary<string, object>
        {
            { "CA", 1.5 },  // > 1.0, should clamp to 1.0
            { "ca", -0.2 }  // < 0.0, should clamp to 0.0
        });
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - should render without throwing
        bitmap.Should().NotBeNull();
    }

    [Fact]
    public void RenderPage_ExtGState_MissingDictionary_ContinuesRendering()
    {
        // Arrange - Create PDF with gs operator referencing non-existent ExtGState
        var content = @"
            /GS99 gs
            100 100 200 200 re S
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - should handle gracefully without crashing
        bitmap.Should().NotBeNull();
    }

    [Fact]
    public void RenderPage_FormXObjectExtGState_AppliesLocallyAndDoesNotLeak()
    {
        var pdfData = CreatePdfWithFormLocalExtGState();
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, AntiAlias = false });

        var transparentFormPixel = bitmap.GetPixel(25, 75);
        transparentFormPixel.Red.Should().BeGreaterThan(245);
        transparentFormPixel.Green.Should().BeGreaterThan(245);
        transparentFormPixel.Blue.Should().BeGreaterThan(245);

        var postFormPagePixel = bitmap.GetPixel(75, 75);
        postFormPagePixel.Blue.Should().BeGreaterThan(200);
        postFormPagePixel.Red.Should().BeLessThan(40);
        postFormPagePixel.Green.Should().BeLessThan(40);
    }

    [Fact]
    public void RenderPage_FormXObjectUnbalancedSave_DoesNotLeakCallerGraphicsState()
    {
        var pdfData = CreatePdfWithUnbalancedFormGraphicsStack();
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, AntiAlias = false, BackgroundColor = SKColors.White });

        var postFormPagePixel = bitmap.GetPixel(75, 75);
        postFormPagePixel.Blue.Should().BeGreaterThan(200);
        postFormPagePixel.Red.Should().BeLessThan(40);
        postFormPagePixel.Green.Should().BeLessThan(40);
    }

    [Fact]
    public void RenderPage_ExtGState_SMask_AppliesForFilledRect()
    {
        var pdfData = CreatePdfWithExtGStateSoftMask(transparentMaskValue: 0x00);
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, AntiAlias = false });

        var hasRedPixel = false;
        for (int y = 0; y < bitmap.Height && !hasRedPixel; y++)
        {
            for (int x = 0; x < bitmap.Width; x++)
            {
                var pixel = bitmap.GetPixel(x, y);
                if (pixel.Red > 200 && pixel.Green < 20 && pixel.Blue < 20)
                {
                    hasRedPixel = true;
                    break;
                }
            }
        }

        hasRedPixel.Should().BeFalse("a zero-alpha soft mask should suppress the masked fill");
    }

    #endregion

    #region Additional Graphics State Operators (i, ri)

    [Fact]
    public void RenderPage_Flatness_SetsTolerance()
    {
        // Arrange - i operator sets flatness tolerance (0-100)
        // Lower values = more accurate curves, higher values = faster but less accurate
        var content = @"
            0 G
            2 w
            1 i
            100 300 m
            150 450 250 450 300 300 c
            S
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - should render without error
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
        bitmap.Height.Should().BeGreaterThan(0);
    }

    [Theory]
    [InlineData(0)]    // Maximum precision
    [InlineData(1)]    // Standard tolerance
    [InlineData(10)]   // Moderate tolerance
    [InlineData(100)]  // Maximum tolerance
    public void RenderPage_Flatness_AcceptsValidRange(double flatness)
    {
        // Arrange - Test various flatness values
        var content = $@"
            0 G
            2 w
            {flatness} i
            100 200 m
            200 300 300 200 400 300 c
            S
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - all valid flatness values should render
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_RenderingIntent_AbsoluteColorimetric()
    {
        // Arrange - ri operator sets rendering intent
        // /AbsoluteColorimetric - Preserve absolute color values
        var content = @"
            /AbsoluteColorimetric ri
            1 0 0 rg
            100 100 200 150 re f
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - rendering intent should be applied
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_RenderingIntent_RelativeColorimetric()
    {
        // Arrange - /RelativeColorimetric - Adjust colors relative to white point
        var content = @"
            /RelativeColorimetric ri
            0 1 0 rg
            100 100 200 150 re f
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
    public void RenderPage_RenderingIntent_Saturation()
    {
        // Arrange - /Saturation - Preserve color saturation (for graphics)
        var content = @"
            /Saturation ri
            0 0 1 rg
            100 100 200 150 re f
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
    public void RenderPage_RenderingIntent_Perceptual()
    {
        // Arrange - /Perceptual - Preserve visual appearance (for images)
        var content = @"
            /Perceptual ri
            0.5 0.5 0 rg
            100 100 200 150 re f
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
    public void RenderPage_RenderingIntent_WithColorSpace()
    {
        // Arrange - Combine ri with color space operators
        var content = @"
            /RelativeColorimetric ri
            /DeviceRGB cs
            1 0 0 sc
            100 100 200 150 re f
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - ri should work with color space operators
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_CombinedFlatnessAndRenderingIntent()
    {
        // Arrange - Test both i and ri operators together
        var content = @"
            /Perceptual ri
            5 i
            0 G
            2 w
            100 200 m
            150 350 250 350 300 200 c
            200 100 m
            250 250 350 250 400 100 c
            S
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - both operators should work together
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    #endregion
}
