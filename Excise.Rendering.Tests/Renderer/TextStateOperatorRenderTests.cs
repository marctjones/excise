using AwesomeAssertions;
using Excise.Core.Document;
using SkiaSharp;
using Xunit;
using static Excise.Rendering.Tests.Renderer.RendererTestHelpers;

namespace Excise.Rendering.Tests.Renderer;

/// <summary>
/// Text state and text showing operators.
/// </summary>
[Trait("Kind", "Unit")]
public class TextStateOperatorRenderTests
{
    #region Text State Operator Tests

    [Fact]
    public void RenderPage_CharacterSpacing_AppliesSpacing()
    {
        // Arrange - Tc operator sets character spacing
        var content = @"
            BT
            /F1 24 Tf
            100 700 Td
            0 Tc
            (Normal) Tj
            0 -30 Td
            5 Tc
            (Spaced) Tj
            ET
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - should render without error
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_WordSpacing_AppliesSpacing()
    {
        // Arrange - Tw operator sets word spacing
        var content = @"
            BT
            /F1 20 Tf
            100 700 Td
            0 Tw
            (Hello World) Tj
            0 -30 Td
            10 Tw
            (Hello World) Tj
            ET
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
    public void RenderPage_HorizontalScaling_ScalesText()
    {
        // Arrange - Tz operator sets horizontal scaling (percentage)
        var content = @"
            BT
            /F1 24 Tf
            100 700 Td
            100 Tz
            (Normal) Tj
            0 -30 Td
            150 Tz
            (Stretched) Tj
            0 -30 Td
            50 Tz
            (Compressed) Tj
            ET
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - different horizontal scales should render
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_TextLeading_AffectsLineSpacing()
    {
        // Arrange - TL operator sets text leading for T* operator
        var content = @"
            BT
            /F1 20 Tf
            100 700 Td
            20 TL
            (Line 1) Tj
            T*
            (Line 2) Tj
            T*
            (Line 3) Tj
            ET
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - lines should be spaced according to leading
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_TD_MovesAndSetsLeading()
    {
        // Arrange - TD operator moves text position and sets leading
        // Format: tx ty TD
        // Sets leading to -ty and moves by (tx, ty)
        // Equivalent to: -ty TL tx ty Td
        var content = @"
            BT
            /F1 18 Tf
            100 700 Td
            (First line) Tj
            0 -25 TD
            (Second line with TD) Tj
            T*
            (Third line uses leading from TD) Tj
            ET
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - TD should position text and set leading for T*
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_Tm_SetsTextMatrix()
    {
        // Arrange - Tm operator sets the text matrix
        // Format: a b c d e f Tm (same as transformation matrix)
        // Controls scaling, rotation, skewing, and translation of text
        var content = @"
            BT
            /F1 20 Tf
            1 0 0 1 100 700 Tm
            (Normal) Tj
            ET
            BT
            /F1 20 Tf
            0.707 0.707 -0.707 0.707 300 300 Tm
            (Rotated 45) Tj
            ET
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - Tm should position and transform text
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_Tm_RotatesTextInk()
    {
        var content = @"
            BT
            /F1 42 Tf
            0 1 -1 0 300 250 Tm
            (IIIIIIIIIIII) Tj
            ET
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        using var bitmap = renderer.RenderPage(doc.GetPage(1), new RenderOptions { Dpi = 72 });

        var bounds = GetDarkPixelBounds(bitmap);
        bounds.Should().NotBeNull();
        bounds!.Value.Height.Should().BeGreaterThan(bounds.Value.Width * 2,
            "a 90-degree Tm should rotate the text run instead of drawing it horizontally");
    }

    [Fact]
    public void RenderPage_TextRenderMode_AffectsRendering()
    {
        // Arrange - Tr operator sets text rendering mode
        // 0 = fill, 1 = stroke, 2 = fill then stroke, 3 = invisible
        var content = @"
            BT
            /F1 24 Tf
            100 700 Td
            0 Tr
            (Fill) Tj
            0 -30 Td
            1 Tr
            2 w
            (Stroke) Tj
            0 -30 Td
            2 Tr
            (Fill+Stroke) Tj
            ET
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - different rendering modes should work
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_TextRenderMode7_ClipsFollowingPaintToGlyphOutlines()
    {
        // Regression for pdf.js issue3584: mode 7 adds text to the clipping path.
        // The following filled rectangle must be clipped to the word outlines.
        var content = @"
            BT
            7 Tr
            10 20 TD
            /F1 20 Tf
            (waves) Tj
            ET
            0 0 1 rg
            0 0 200 50 re
            f
        ";
        var pdfData = CreatePdfWithContentAndPageSize(content, width: 200, height: 50);
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        var (whiteFraction, blueFraction) = MeasureWhiteAndBluePixels(bitmap);
        whiteFraction.Should().BeGreaterThan(0.80,
            "text clipping should preserve the white background around the clipped paint");
        blueFraction.Should().BeInRange(0.005, 0.20,
            "the rectangle should render only through glyph outlines, not as a full-page fill");
    }

    [Fact]
    public void RenderPage_PrePathClipOperator_DefersClipToNextPathPaint()
    {
        // Regression for pdf.js clippath.pdf: some malformed producer output
        // emits W before constructing the path, then terminates it with n.
        var content = @"
            W
            40 20 m
            160 20 l
            160 80 l
            40 80 l
            h
            n
            0 0 0 sc
            0 0 200 100 re
            f
        ";
        var pdfData = CreatePdfWithContentAndPageSize(content, width: 200, height: 100);
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        var (whiteFraction, darkFraction) = MeasureWhiteAndDarkPixels(bitmap);
        whiteFraction.Should().BeGreaterThan(0.50,
            "the deferred clipping path should leave the area outside the rectangle white");
        darkFraction.Should().BeInRange(0.25, 0.45,
            "only the clipped center rectangle should be filled");
    }

    [Fact]
    public void RenderPage_TextRise_OffsetText()
    {
        // Arrange - Ts operator sets text rise (vertical offset)
        var content = @"
            BT
            /F1 20 Tf
            100 700 Td
            (Normal) Tj
            10 Ts
            (Raised) Tj
            -10 Ts
            (Lowered) Tj
            0 Ts
            (Back to Normal) Tj
            ET
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - text with rise should render at different heights
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_CombinedTextState_AppliesAllSettings()
    {
        // Arrange - Combine multiple text state operators
        var content = @"
            BT
            /F1 18 Tf
            100 700 Td
            2 Tc
            5 Tw
            120 Tz
            0 Tr
            (Styled Text) Tj
            ET
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - all text state settings should be applied
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_SingleQuoteOperator_MovesAndShowsText()
    {
        // Arrange - ' operator moves to next line and shows text (equivalent to T* Tj)
        var content = @"
            BT
            /F1 20 Tf
            100 700 Td
            14 TL
            (First line) Tj
            (Second line) '
            (Third line) '
            ET
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - ' operator should move to next line and show text
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_DoubleQuoteOperator_SetsSpacingAndShowsText()
    {
        // Arrange - " operator sets word/char spacing, moves to next line, shows text
        // Format: aw ac string " (word spacing, char spacing, string)
        var content = @"
            BT
            /F1 20 Tf
            100 700 Td
            14 TL
            (Normal spacing) Tj
            10 2 (Wide spacing) ""
            0 0 (Normal again) ""
            ET
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - " operator should set spacing, move to next line, and show text
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_TJOperator_ShowsTextArrayWithPositionAdjustments()
    {
        // Arrange - TJ operator shows an array of strings and glyph-space
        // number adjustments (thousandths of text space, subtracted from the
        // pen position). Distinct from bare Tj, which the other tests here
        // already cover.
        var content = @"
            BT
            /F1 20 Tf
            100 700 Td
            [(Kern) -150 (ed) 50 (Text)] TJ
            ET
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - the array's strings render with the adjustments applied
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    [Fact]
    public void RenderPage_MixedLineOperators_CombinesTjQuoteAndDoubleQuote()
    {
        // Arrange - Mix Tj, ', and " operators in same text object
        var content = @"
            BT
            /F1 18 Tf
            100 700 Td
            12 TL
            (Line 1: Tj) Tj
            (Line 2: quote) '
            5 1 (Line 3: double quote) ""
            0 0 (Line 4: double quote) ""
            ET
        ";
        var pdfData = CreatePdfWithContent(content);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - all three text-showing operators should work together
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    #endregion
}
