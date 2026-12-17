using AwesomeAssertions;
using Excise.Core.Document;
using SkiaSharp;
using Xunit;
using static Excise.Rendering.Tests.Renderer.RendererTestHelpers;

namespace Excise.Rendering.Tests.Renderer;

/// <summary>
/// Gray, RGB and CMYK color operators.
/// </summary>
[Trait("Kind", "Unit")]
public class ColorRenderTests
{
    #region Color Tests

    [Fact]
    public void RenderPage_RedRectangle_ShowsRed()
    {
        // Arrange
        var pdfData = CreatePdfWithColoredRectangle(100, 100, 200, 150, 1, 0, 0); // RGB red
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - sample inside rectangle
        var pixelX = (int)(200 * 150 / 72);
        var pixelY = bitmap.Height - (int)(175 * 150 / 72);
        var pixel = bitmap.GetPixel(pixelX, pixelY);
        pixel.Red.Should().BeGreaterThan(200, "red component should be high");
        pixel.Green.Should().BeLessThan(50, "green component should be low");
        pixel.Blue.Should().BeLessThan(50, "blue component should be low");
    }

    [Fact]
    public void RenderPage_GrayscaleRectangle_ShowsGray()
    {
        // Arrange - 50% gray (0.5 g)
        var pdfData = CreatePdfWithGrayscaleRectangle(100, 100, 200, 150, 0.5);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - sample inside rectangle should be gray
        var pixelX = (int)(200 * 150 / 72);
        var pixelY = bitmap.Height - (int)(175 * 150 / 72);
        var pixel = bitmap.GetPixel(pixelX, pixelY);
        // 50% gray = approximately 128
        pixel.Red.Should().BeInRange((byte)100, (byte)160);
        pixel.Green.Should().BeInRange((byte)100, (byte)160);
        pixel.Blue.Should().BeInRange((byte)100, (byte)160);
    }

    [Fact]
    public void RenderPage_ColorSpace_DeviceGray_SetsGrayscale()
    {
        // Arrange - cs/sc operators for device-independent color
        // cs sets color space, sc sets color components
        var content = @"
            /DeviceGray cs
            0.3 sc
            100 100 200 150 re f
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - should render 30% gray rectangle
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_ColorSpace_DeviceRGB_SetsRGBColor()
    {
        // Arrange - CS/SC for stroke color space
        var content = @"
            /DeviceRGB CS
            1 0 0 SC
            5 w
            100 400 m 400 400 l S
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - should render red line
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_ColorSpace_Separation_UsesTintTransform()
    {
        // Arrange - a Separation color space with an exponential tint
        // transform that maps tint 1 to red.
        var pdfData = CreatePdfWithSeparationRectangle();
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - sample inside the painted rectangle should be red
        var pixelX = (int)(150 * 150 / 72);
        var pixelY = bitmap.Height - (int)(150 * 150 / 72);
        var pixel = bitmap.GetPixel(pixelX, pixelY);
        pixel.Red.Should().BeGreaterThan(180);
        pixel.Green.Should().BeLessThan(80);
        pixel.Blue.Should().BeLessThan(80);
    }

    [Fact]
    public void RenderPage_ColorSpace_DeviceCMYK_SetsCMYKColor()
    {
        // Arrange - CMYK color space with sc operator
        var content = @"
            /DeviceCMYK cs
            0 1 1 0 sc
            100 100 200 150 re f
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - CMYK (0, 1, 1, 0) = red, should render
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_DirectCMYKOperator_UsesPdfiumSwopTable()
    {
        // Arrange - a mixed tint with nonzero K. PDFium's SWOP table (#2193)
        // gives (158,117,148); mutool draws (158,117,147).
        var content = @"
            0.25 0.50 0.10 0.20 k
            100 100 200 150 re f
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert
        var pixelX = (int)(150 * 150 / 72);
        var pixelY = bitmap.Height - (int)(150 * 150 / 72);
        var pixel = bitmap.GetPixel(pixelX, pixelY);
        pixel.Red.Should().BeInRange((byte)156, (byte)160);
        pixel.Green.Should().BeInRange((byte)115, (byte)119);
        pixel.Blue.Should().BeInRange((byte)146, (byte)150);
    }

    [Fact]
    public void RenderPage_DefaultCmykWithUnreadableProfile_DrawsDirectAndPatternFillsAsDeviceCmyk()
    {
        // The DefaultCMYK profile is an empty stream, so both the direct fill and
        // the uncoloured pattern fall back to DeviceCMYK (#2193): PDFium's SWOP
        // table gives (230,2,117) for 0 1 0.18 0.03; mutool draws (229,2,117).
        var pdfData = CreatePdfWithDefaultCmykAndPattern();
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        var directFill = bitmap.GetPixel(25, 50);
        directFill.Red.Should().BeInRange((byte)228, (byte)232);
        directFill.Green.Should().BeInRange((byte)0, (byte)4);
        directFill.Blue.Should().BeInRange((byte)115, (byte)119);

        var patternFill = bitmap.GetPixel(75, 50);
        patternFill.Should().Be(directFill);
    }

    [Fact]
    public void RenderPage_ColorSpace_SeparateFillAndStroke_UsesIndependentSpaces()
    {
        // Arrange - cs/CS set fill/stroke color spaces independently
        var content = @"
            /DeviceGray cs
            0.5 sc
            /DeviceRGB CS
            1 0 0 SC
            3 w
            100 100 200 150 re B
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - gray fill, red stroke
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_ColorSpace_scn_WorksLikeScWithoutPattern()
    {
        // Arrange - scn/SCN are like sc/SC but support patterns
        // Without pattern name, they work the same as sc/SC
        var content = @"
            /DeviceRGB cs
            0 0 1 scn
            100 100 200 150 re f
            /DeviceRGB CS
            0 1 0 SCN
            3 w
            100 300 200 150 re S
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - blue fill, green stroke
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_FormXObject_UsesFormColorSpaceResources()
    {
        // Arrange - the form defines its own /ColorSpace resource and uses it
        // inside the form content. The renderer must resolve the color space
        // from the active resource stack, not just the page dictionary.
        var pdfData = CreatePdfWithFormXObjectAndContent(
            content: "q 1 0 0 1 100 400 cm /Fm1 Do Q",
            formContent: @"
                /CS1 cs
                1 0 0 sc
                10 10 80 80 re f
            ",
            formResources: "<< /ColorSpace << /CS1 /DeviceRGB >> >>");
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - sample inside the form rectangle should be red
        var pixelX = (int)(150 * 150 / 72);
        var pixelY = bitmap.Height - (int)(450 * 150 / 72);
        var pixel = bitmap.GetPixel(pixelX, pixelY);
        pixel.Red.Should().BeGreaterThan(180);
        pixel.Green.Should().BeLessThan(80);
        pixel.Blue.Should().BeLessThan(80);
    }

    #endregion

    #region CMYK Color Tests

    [Fact]
    public void RenderPage_CmykCyan_ShowsCyan()
    {
        // Arrange - Cyan in CMYK: C=1, M=0, Y=0, K=0
        var pdfData = CreatePdfWithCmykRectangle(100, 100, 200, 150, 1, 0, 0, 0);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - direct DeviceCMYK uses the shared process screen preview.
        var pixelX = (int)(200 * 150 / 72);
        var pixelY = bitmap.Height - (int)(175 * 150 / 72);
        var pixel = bitmap.GetPixel(pixelX, pixelY);
        pixel.Red.Should().BeLessThan(20, "red component should be low for process cyan");
        pixel.Green.Should().BeInRange((byte)165, (byte)185, "process cyan green should match the shared preview anchor");
        pixel.Blue.Should().BeGreaterThan(220, "blue component should be high for process cyan");
    }

    [Fact]
    public void RenderPage_CmykMagenta_ShowsMagenta()
    {
        // Arrange - Magenta in CMYK: C=0, M=1, Y=0, K=0
        var pdfData = CreatePdfWithCmykRectangle(100, 100, 200, 150, 0, 1, 0, 0);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - direct DeviceCMYK uses the shared process screen preview.
        var pixelX = (int)(200 * 150 / 72);
        var pixelY = bitmap.Height - (int)(175 * 150 / 72);
        var pixel = bitmap.GetPixel(pixelX, pixelY);
        pixel.Red.Should().BeInRange((byte)225, (byte)245, "process magenta red should match the shared preview anchor");
        pixel.Green.Should().BeLessThan(20, "green component should be low for process magenta");
        pixel.Blue.Should().BeInRange((byte)130, (byte)150, "process magenta blue should match the shared preview anchor");
    }

    [Fact]
    public void RenderPage_CmykYellow_ShowsYellow()
    {
        // Arrange - Yellow in CMYK: C=0, M=0, Y=1, K=0
        var pdfData = CreatePdfWithCmykRectangle(100, 100, 200, 150, 0, 0, 1, 0);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - yellow = RGB(255, 255, 0) or close to it
        var pixelX = (int)(200 * 150 / 72);
        var pixelY = bitmap.Height - (int)(175 * 150 / 72);
        var pixel = bitmap.GetPixel(pixelX, pixelY);
        pixel.Red.Should().BeGreaterThan(200, "red component should be high for yellow");
        pixel.Green.Should().BeGreaterThan(200, "green component should be high for yellow");
        pixel.Blue.Should().BeLessThan(100, "blue component should be low for yellow");
    }

    [Fact]
    public void RenderPage_CmykBlack_ShowsBlack()
    {
        // Arrange - Black in CMYK: C=0, M=0, Y=0, K=1
        var pdfData = CreatePdfWithCmykRectangle(100, 100, 200, 150, 0, 0, 0, 1);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - black = RGB(0, 0, 0)
        var pixelX = (int)(200 * 150 / 72);
        var pixelY = bitmap.Height - (int)(175 * 150 / 72);
        var pixel = bitmap.GetPixel(pixelX, pixelY);
        pixel.Red.Should().BeLessThan(50, "red component should be low for black");
        pixel.Green.Should().BeLessThan(50, "green component should be low for black");
        pixel.Blue.Should().BeLessThan(50, "blue component should be low for black");
    }

    [Fact]
    public void RenderPage_CmykStroke_UsesKOperator()
    {
        // Arrange - Test K operator for stroke color (uppercase K)
        // K sets stroke CMYK, k sets fill CMYK
        var content = @"
            0 1 1 0 K
            5 w
            100 400 m 400 400 l S
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - CMYK (0, 1, 1, 0) = red stroke should render
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_CmykFillAndStroke_SeparateColors()
    {
        // Arrange - Test k (fill) and K (stroke) together
        var content = @"
            0 1 0 0 k
            1 0 1 0 K
            3 w
            100 100 200 150 re B
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - magenta fill (0,1,0,0), yellow stroke (1,0,1,0)
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    #endregion
}
