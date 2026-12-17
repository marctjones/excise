using AwesomeAssertions;
using Excise.Core.Document;
using SkiaSharp;
using Xunit;
using static Excise.Rendering.Tests.Renderer.RendererTestHelpers;

namespace Excise.Rendering.Tests.Renderer;

/// <summary>
/// Basic page rendering: output size, cancellation, malformed content, backgrounds, DPI and page boxes.
/// </summary>
[Trait("Kind", "Unit")]
public class RenderPageTests
{
    #region Basic Rendering Tests

    [Fact]
    public void RenderPage_ReturnsNonNullBitmap()
    {
        // Arrange
        var pdfData = CreateSimplePdf("Hello World");
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert
        bitmap.Should().NotBeNull();
    }

    [Fact]
    public void RenderPage_AlreadyCancelledToken_Throws()
    {
        var pdfData = CreateSimplePdf("Hello World");
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();
        using var cts = new System.Threading.CancellationTokenSource();
        cts.Cancel();

        // Cancellable render path (#366) must observe the token, not run to completion.
        var act = () => renderer.RenderPage(doc.GetPage(1), new RenderOptions(), cts.Token);
        act.Should().Throw<System.OperationCanceledException>();
    }

    [Fact]
    public void RenderPage_MalformedFilteredContentStream_RendersBlankPageInsteadOfThrowing()
    {
        var pdfData = CreatePdfWithMalformedFilteredContentAndPageSize("0 0 100 100 re f", width: 100, height: 100);
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        bitmap.Width.Should().Be(100);
        bitmap.Height.Should().Be(100);
        CountDarkPixels(bitmap, new SKRectI(0, 0, bitmap.Width, bitmap.Height)).Should().Be(0,
            "malformed filtered page content is skipped by the render-only recovery path");
    }

    [Fact]
    public void RenderPage_ImageOnlyJbig2ContentStream_RendersValidPrefixAndReportsDiagnostic()
    {
        var pdfData = CreatePdfWithImageOnlyJbig2ContentStream();
        using var doc = PdfDocument.Open(pdfData);
        var diagnostics = new List<string>();

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White, Diagnostics = diagnostics });

        bitmap.Width.Should().Be(100);
        bitmap.Height.Should().Be(100);
        CountDarkPixels(bitmap, new SKRectI(0, 0, bitmap.Width, bitmap.Height)).Should().BeGreaterThan(300,
            "valid earlier page content should still be rendered");
        diagnostics.Should().ContainSingle(d =>
            d.Contains(ContentStreamReadWarning.ImageOnlyFilterInContentStreamCode, StringComparison.Ordinal));
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_Isartor617_StreamWhitespaceBeforeEol_RendersBlankPage()
    {
        var path = FindRepoFile(
            "test-pdfs",
            "isartor",
            "Isartor testsuite",
            "PDFA-1b",
            "6.1 File structure",
            "6.1.7 Stream objects",
            "isartor-6-1-7-t01-fail-a.pdf");
        Assert.SkipWhen(path == null,
            "No Isartor 6.1.7 stream-object fixture found in test-pdfs.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        bitmap.Width.Should().Be(595);
        bitmap.Height.Should().Be(842);
        CountDarkPixels(bitmap, new SKRectI(0, 0, bitmap.Width, bitmap.Height)).Should().Be(0,
            "the empty Flate content stream should decode without shifting its final binary byte into the parser");
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_PdfjsIssue14256_InlineImagesDoNotTokenizeData()
    {
        var path = FindRepoFile("test-pdfs", "pdfjs", "issue14256.pdf");
        Assert.SkipWhen(path == null,
            "No pdf.js issue14256 fixture found at test-pdfs/pdfjs/issue14256.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72 });

        bitmap.Width.Should().Be(900);
        bitmap.Height.Should().Be(900);
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_PdfjsIssue14999_Type3CcittDecodeParmsRenderReadableGlyphMasks()
    {
        var path = FindRepoFile("test-pdfs", "pdfjs", "issue14999_reduced.pdf");
        Assert.SkipWhen(path == null,
            "No pdf.js issue14999_reduced fixture found at test-pdfs/pdfjs/issue14999_reduced.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 150, BackgroundColor = SKColors.White });

        CountDarkPixels(bitmap, new SKRectI(0, 0, bitmap.Width, bitmap.Height)).Should().BeLessThan(8_000,
            "losing inline /DecodeParms makes the Type3 CCITT masks decode as large blocky glyphs");
        CountDarkPixels(bitmap, new SKRectI(150, 55, 650, 70)).Should().BeLessThan(120,
            "the readable two-line text should not leave a dense horizontal block band between lines");
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_PdfjsBug859204_EmbeddedType1EncodingRendersBulletGlyph()
    {
        var path = FindRepoFile("test-pdfs", "pdfjs", "bug859204.pdf");
        Assert.SkipWhen(path == null,
            "No pdf.js bug859204 fixture found at test-pdfs/pdfjs/bug859204.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 150, BackgroundColor = SKColors.White });

        CountDarkPixels(bitmap, new SKRectI(0, 20, 45, 52)).Should().BeGreaterThan(120,
            "the leading bullet should paint as a compact filled dot");
        CountDarkPixels(bitmap, new SKRectI(0, 55, 45, 90)).Should().Be(0,
            "a bullet has no lower stem; the old Unicode cmap path rendered a yen-like glyph here");
        CountDarkPixels(bitmap, new SKRectI(32, 20, 46, 80)).Should().BeLessThan(100,
            "a bullet should not have the strong right-side vertical strokes of the wrong glyph");
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_PdfjsIssue16742_FormXObjectClipsToBBox()
    {
        var path = FindRepoFile("test-pdfs", "pdfjs", "issue16742.pdf");
        Assert.SkipWhen(path == null,
            "No pdf.js issue16742 fixture found at test-pdfs/pdfjs/issue16742.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        bitmap.Width.Should().Be(200);
        bitmap.Height.Should().Be(200);

        var visibleGreen = bitmap.GetPixel(30, 100);
        visibleGreen.Green.Should().BeGreaterThan(100);
        visibleGreen.Red.Should().BeLessThan(32);

        var outsideFormBBox = bitmap.GetPixel(160, 100);
        outsideFormBBox.Red.Should().BeGreaterThan(240);
        outsideFormBBox.Green.Should().BeGreaterThan(240);
        outsideFormBBox.Blue.Should().BeGreaterThan(240);
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_PdfjsFranz2_FormBBoxResolvesIndirectNumbers()
    {
        var path = FindRepoFile("test-pdfs", "pdfjs", "franz_2.pdf");
        Assert.SkipWhen(path == null,
            "No pdf.js franz_2 fixture found at test-pdfs/pdfjs/franz_2.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        bitmap.Width.Should().Be(200);
        bitmap.Height.Should().Be(50);

        var background = bitmap.GetPixel(10, 10);
        background.Red.Should().BeInRange(110, 150);
        background.Green.Should().BeInRange(110, 150);
        background.Blue.Should().BeInRange(110, 150);
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_PdfjsJbig2MmrSymbolDictionary_RendersDecodedBitonalPage()
    {
        var path = FindRepoFile("test-pdfs", "pdfjs", "bitmap-symbol-symhuff-texthuff.pdf");
        Assert.SkipWhen(path == null,
            "No pdf.js bitmap-symbol-symhuff-texthuff fixture found at test-pdfs/pdfjs/bitmap-symbol-symhuff-texthuff.pdf.");
        var uncompressedPath = FindRepoFile("test-pdfs", "pdfjs", "bitmap-symbol-symhuffuncompressed-texthuff.pdf");
        Assert.SkipWhen(uncompressedPath == null,
            "No pdf.js bitmap-symbol-symhuffuncompressed-texthuff fixture found at test-pdfs/pdfjs/bitmap-symbol-symhuffuncompressed-texthuff.pdf.");

        using var doc = PdfDocument.Open(path);
        using var uncompressedDoc = PdfDocument.Open(uncompressedPath);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });
        using var uncompressedBitmap = new SkiaRenderer().RenderPage(
            uncompressedDoc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        var (whiteFraction, darkFraction) = MeasureWhiteAndDarkPixels(bitmap);
        whiteFraction.Should().BeGreaterThan(0.75,
            "a decoded JBIG2 symbol page should preserve the white background instead of rendering raw compressed bytes as a black field");
        darkFraction.Should().BeInRange(0.005, 0.50,
            "the page should contain visible black symbols without becoming a raw-data fallback page");
        MeasureDifferentPixelFraction(bitmap, uncompressedBitmap).Should().BeLessThan(0.01,
            "MMR-compressed and uncompressed JBIG2 symbol dictionaries should decode to the same glyph shapes");
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_PdfjsJbig2ArithmeticTextRegion_RendersDecodedBitonalPage()
    {
        var path = FindRepoFile("test-pdfs", "pdfjs", "issue17871_top_right.pdf");
        Assert.SkipWhen(path == null,
            "No pdf.js issue17871_top_right fixture found at test-pdfs/pdfjs/issue17871_top_right.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        var (whiteFraction, darkFraction) = MeasureWhiteAndDarkPixels(bitmap);
        whiteFraction.Should().BeGreaterThan(0.75,
            "a malformed-but-decodable JBIG2 arithmetic text region should not fall back to rendering raw compressed bytes");
        darkFraction.Should().BeInRange(0.005, 0.50,
            "the page should contain visible black symbols without becoming a raw-data fallback page");
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_PdfjsJbig2ArithmeticTextRegion_PreservesOutOfStripSymbolPlacement()
    {
        var path = FindRepoFile("test-pdfs", "pdfjs", "issue17871_top_right.pdf");
        Assert.SkipWhen(path == null,
            "No pdf.js issue17871_top_right fixture found at test-pdfs/pdfjs/issue17871_top_right.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        var components = MeasureDarkConnectedComponents(bitmap, minimumPixels: 100);
        components.Should().HaveCount(4,
            "the malformed-but-reference-renderable JBIG2 arithmetic text region has two left-dot symbols plus two larger symbols");
        components.Should().Contain(
            component => component.Left < bitmap.Width / 4 && component.Top > bitmap.Height * 0.60,
            "out-of-strip IAIT values must preserve the lower-left dot instead of clamping it into an earlier strip");
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_PdfjsJbig2BitmapRefinement_RendersNonBlankNonBlackPage()
    {
        var path = FindRepoFile("test-pdfs", "pdfjs", "bitmap-refine-page.pdf");
        Assert.SkipWhen(path == null,
            "No pdf.js bitmap-refine-page fixture found at test-pdfs/pdfjs/bitmap-refine-page.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        var (whiteFraction, darkFraction) = MeasureWhiteAndDarkPixels(bitmap);
        darkFraction.Should().BeGreaterThan(0.001,
            "a decoded JBIG2 bitmap refinement page should paint visible bitonal content instead of a blank page");
        whiteFraction.Should().BeGreaterThan(0.05,
            "a decoded JBIG2 bitmap refinement page should preserve background pixels instead of rendering all black");
        darkFraction.Should().BeLessThan(0.95,
            "the rendered page should not collapse to an all-black raw-data fallback");
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_PdfjsIssue2948_Type4MeshPatternRendersColorfulBackground()
    {
        var path = FindRepoFile("test-pdfs", "pdfjs", "issue2948.pdf");
        Assert.SkipWhen(path == null,
            "No pdf.js issue2948 fixture found at test-pdfs/pdfjs/issue2948.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        var (saturatedFraction, darkFraction) = MeasureSaturatedAndDarkPixels(bitmap);
        saturatedFraction.Should().BeGreaterThan(0.25,
            "the type 4 mesh shading should render the rainbow background instead of falling back to black");
        darkFraction.Should().BeLessThan(0.40,
            "the page should not be dominated by the former black fallback fill");
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_PdfjsBug852992_FormSoftMaskCanResolveFormShadingResources()
    {
        var path = FindRepoFile("test-pdfs", "pdfjs", "bug852992_reduced.pdf");
        Assert.SkipWhen(path == null,
            "No pdf.js bug852992_reduced fixture found at test-pdfs/pdfjs/bug852992_reduced.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        var (whiteFraction, darkFraction, redFraction) = MeasureWhiteDarkAndRedPixels(bitmap);
        whiteFraction.Should().BeLessThan(0.90,
            "the form soft mask should resolve /Shading resources from the mask form instead of suppressing all content");
        darkFraction.Should().BeLessThan(0.01);
        redFraction.Should().BeGreaterThan(0.02,
            "the masked red form rectangle should remain visible");
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_PdfjsIssue13372_ImageMaskPaintsCurrentShadingPattern()
    {
        var path = FindRepoFile("test-pdfs", "pdfjs", "issue13372.pdf");
        Assert.SkipWhen(path == null,
            "No pdf.js issue13372 fixture found at test-pdfs/pdfjs/issue13372.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        var (saturatedFraction, darkFraction) = MeasureSaturatedAndDarkPixels(bitmap);
        saturatedFraction.Should().BeGreaterThan(0.03,
            "a CCITT image mask used as a stencil with current /Pattern color should paint the shading pattern, not grayscale mask bits");
        darkFraction.Should().BeLessThan(0.05);

        var whiteCutout = bitmap.GetPixel(130, 300);
        whiteCutout.Red.Should().BeGreaterThan(245,
            "pattern-filled image masks must use PDF image-space orientation, not an upside-down stencil");
        whiteCutout.Green.Should().BeGreaterThan(245,
            "pattern-filled image masks must use PDF image-space orientation, not an upside-down stencil");
        whiteCutout.Blue.Should().BeGreaterThan(245,
            "pattern-filled image masks must use PDF image-space orientation, not an upside-down stencil");
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_PdfjsIssue1905_FlateSoftMasksRespectDecodePolarity()
    {
        var path = FindRepoFile("test-pdfs", "pdfjs", "issue1905.pdf");
        Assert.SkipWhen(path == null,
            "No pdf.js issue1905 fixture found at test-pdfs/pdfjs/issue1905.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        CountDarkPixels(bitmap, new SKRectI(100, 320, 585, 580)).Should().BeLessThan(15_000,
            "Flate soft masks with /Decode [1 0] should not invert alpha and turn chart backgrounds black");
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_PdfjsChromeMarkedContent_MismatchedSoftMaskKeepsImageTextVisible()
    {
        var path = FindRepoFile("test-pdfs", "pdfjs", "chrome-text-selection-markedContent.pdf");
        Assert.SkipWhen(path == null,
            "No pdf.js chrome-text-selection-markedContent fixture found at test-pdfs/pdfjs/chrome-text-selection-markedContent.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        CountBlueDominantPixels(bitmap, new SKRectI(20, 15, 190, 60)).Should().BeGreaterThan(500,
            "the large header is a tiny indexed image with a much larger soft mask, so the mask must not be collapsed to the base image dimensions");
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_PdfjsIssue12798_DeviceCmykScreenPreviewMatchesCommonReaders()
    {
        var path = FindRepoFile("test-pdfs", "pdfjs", "issue12798_page1_reduced.pdf");
        Assert.SkipWhen(path == null,
            "No pdf.js issue12798 fixture found at test-pdfs/pdfjs/issue12798_page1_reduced.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 96, BackgroundColor = SKColors.White });

        var strip = bitmap.GetPixel(20, bitmap.Height - 80);
        strip.Red.Should().BeInRange(220, 240);
        strip.Green.Should().BeLessThan(15);
        strip.Blue.Should().BeInRange(110, 130);
    }

    [Theory(Timeout = 20000)]
    [InlineData("issue4379.pdf")]
    [InlineData("issue4246.pdf")]
    public void RenderPage_PdfjsExplicitImageMask_StencilsSourceImage(string fileName)
    {
        var path = FindRepoFile("test-pdfs", "pdfjs", fileName);
        Assert.SkipWhen(path == null,
            $"No pdf.js {fileName} fixture found at test-pdfs/pdfjs/{fileName}.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        var (whiteFraction, _) = MeasureWhiteAndDarkPixels(bitmap);
        whiteFraction.Should().BeInRange(0.70, 0.98,
            "explicit /Mask image streams should stencil the source image instead of painting its full rectangular bounds or hiding it entirely");
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_PdfjsIssue14814_IndirectDecodeParmsPngPredictorRendersSmoothImage()
    {
        var path = FindRepoFile("test-pdfs", "pdfjs", "issue14814.pdf");
        Assert.SkipWhen(path == null,
            "No pdf.js issue14814 fixture found at test-pdfs/pdfjs/issue14814.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(2),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        var center = bitmap.GetPixel(bitmap.Width / 2, bitmap.Height / 2);
        center.Green.Should().BeGreaterThan(80,
            "the image stream's indirect /DecodeParms PNG predictor should be applied before RGB conversion");
        center.Red.Should().BeGreaterThan(80);
        center.Blue.Should().BeLessThan(80);
        var (_, darkFraction) = MeasureSaturatedAndDarkPixels(bitmap);
        darkFraction.Should().BeLessThan(0.02,
            "raw predictor bytes render as dark/noisy speckles instead of a smooth gradient");
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_PdfjsIssue19517_Jp2ComponentDefinitionKeepsRgbOrder()
    {
        var path = FindRepoFile("test-pdfs", "pdfjs", "issue19517.pdf");
        Assert.SkipWhen(path == null,
            "No pdf.js issue19517 fixture found at test-pdfs/pdfjs/issue19517.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 1, BackgroundColor = SKColors.White });

        var (redDominant, blueDominant) = CountRedAndBlueDominantPixels(
            bitmap,
            new SKRectI(0, 0, bitmap.Width, bitmap.Height));
        redDominant.Should().BeGreaterThan(blueDominant + 10_000,
            "the JP2 cdef box maps component 0 to the red channel; blindly applying the CSJ2K BGR fallback turns this fixture blue");
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_PdfjsIssue19326_JpxGrayImageWithSoftMaskRendersVisibleContent()
    {
        var path = FindRepoFile("test-pdfs", "pdfjs", "issue19326.pdf");
        Assert.SkipWhen(path == null,
            "No pdf.js issue19326 fixture found at test-pdfs/pdfjs/issue19326.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        MeasureNeutralMidGrayFraction(bitmap).Should().BeLessThan(0.50,
            "the decoded JPX content should not collapse to the old uniform opaque gray placeholder");
        CountNonWhitePixels(bitmap, new SKRectI(10, 10, 125, 70)).Should().BeGreaterThan(1_000,
            "the grayscale JPX image should render visible sample content instead of a blank white page");
        CountDarkPixels(bitmap, new SKRectI(10, 10, 125, 70)).Should().BeGreaterThan(500,
            "the decoded 16-bit grayscale JPX samples should preserve the dark image content");
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_PdfjsIssue19326_OpenJpegFallbackKeepsJpxBackgroundClean()
    {
        Assert.SkipWhen(!IsOpenJpegDecompressAvailable(),
            "opj_decompress is not available; the strict JPX cdef-opacity regression only runs when the optional OpenJPEG fallback can execute.");
        var path = FindRepoFile("test-pdfs", "pdfjs", "issue19326.pdf");
        Assert.SkipWhen(path == null,
            "No pdf.js issue19326 fixture found at test-pdfs/pdfjs/issue19326.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        var (whiteFraction, _) = MeasureWhiteAndDarkPixels(bitmap);
        whiteFraction.Should().BeGreaterThan(0.65,
            "the JP2 cdef opacity channel should keep transparent/background samples from rendering as grayscale noise");
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_PdfjsIssue16038_UncoloredTilingPatternUsesScnTint()
    {
        var path = FindRepoFile("test-pdfs", "pdfjs", "issue16038.pdf");
        Assert.SkipWhen(path == null,
            "No pdf.js issue16038 fixture found at test-pdfs/pdfjs/issue16038.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 150, BackgroundColor = SKColors.White });

        CountBlueDominantPixels(bitmap, new SKRectI(0, 0, bitmap.Width, bitmap.Height))
            .Should().BeGreaterThan(500,
                "uncolored tiling pattern cells should paint with the RGB tint supplied to scn instead of defaulting to black");
        CountRowsWithBlueDominantPixels(bitmap, new SKRectI(10, 10, 71, 71), minimumBluePixels: 20)
            .Should().BeGreaterThanOrEqualTo(10,
                "subpixel strokes inside tiling pattern cells should not disappear at repeated tile phases");
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_PdfjsIssue15716_ZapfDingbatsDifferencesRenderTilingPattern()
    {
        var path = FindRepoFile("test-pdfs", "pdfjs", "issue15716.pdf");
        Assert.SkipWhen(path == null,
            "No pdf.js issue15716 fixture found at test-pdfs/pdfjs/issue15716.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        var (whiteFraction, darkFraction, redFraction) = MeasureWhiteDarkAndRedPixels(bitmap);
        whiteFraction.Should().BeLessThan(0.98,
            "ZapfDingbats /Differences names a109-a112 should paint the pattern glyphs instead of producing a blank page");
        darkFraction.Should().BeGreaterThan(0.02,
            "the black suit glyphs in the tiling pattern should render");
        redFraction.Should().BeGreaterThan(0.02,
            "the red suit glyphs in the tiling pattern should render");
        CountRedPixels(bitmap, new SKRectI(24, 22, 32, 30)).Should().BeGreaterThan(30,
            "the first red diamond should be filled; missing-glyph boxes leave this center area white");
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_PdfjsIssue13931_FlateSoftMaskMakesImageMatteTransparent()
    {
        var path = FindRepoFile("test-pdfs", "pdfjs", "issue13931.pdf");
        Assert.SkipWhen(path == null,
            "No pdf.js issue13931 fixture found at test-pdfs/pdfjs/issue13931.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        CountDarkPixels(bitmap, new SKRectI(300, 350, 400, 450)).Should().BeLessThan(100,
            "the black matte behind the soft-masked JPEG should become transparent instead of covering the page");
        CountRedPixels(bitmap, new SKRectI(450, 80, 545, 135)).Should().BeGreaterThan(100,
            "the red stamp inside the soft-masked image should remain visible");
    }

    [Fact]
    public void RenderPage_RunLengthOpaqueSoftMaskRendersImageOpaque()
    {
        var pdfData = CreatePdfWithRunLengthOpaqueSoftMaskImage();
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        var imageRegion = new SKRectI(10, 10, 90, 90);
        CountNonWhitePixels(bitmap, imageRegion).Should().BeGreaterThan(1_000,
            "an all-opaque RunLength soft mask should not suppress the image");
        CountRedPixels(bitmap, imageRegion).Should().BeGreaterThan(250,
            "the RGB image content should remain visible through the opaque mask");
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_PopplerJpeg_ExplicitDctColorTransformColumnsRender()
    {
        var path = FindRepoFile("test-pdfs", "poppler", "tests", "jpeg.pdf");
        Assert.SkipWhen(path == null,
            "No Poppler jpeg.pdf fixture found at test-pdfs/poppler/tests/jpeg.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 150, BackgroundColor = SKColors.White });

        var explicitColorTransformColumns = new[] { 270.667, 441.333 };
        var rowBottoms = new[] { 100, 164, 228, 292, 356, 420, 484, 548, 612, 676 };
        foreach (var x in explicitColorTransformColumns)
        {
            var columnContentPixels = 0;
            foreach (var y in rowBottoms)
            {
                var region = PdfRectToPixelRegion(bitmap, x + 6, y + 6, width: 73, height: 52);
                columnContentPixels += CountNonWhitePixels(bitmap, region);
            }

            columnContentPixels.Should().BeGreaterThan(20_000,
                "explicit /DecodeParms /ColorTransform DCTDecode images should render instead of leaving a blank column");
        }
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_PopplerJpeg_DeviceCmykDctUsesPdfColorRulesAndAdobeMarkerPrecedence()
    {
        var path = FindRepoFile("test-pdfs", "poppler", "tests", "jpeg.pdf");
        Assert.SkipWhen(path == null,
            "No Poppler jpeg.pdf fixture found at test-pdfs/poppler/tests/jpeg.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 150, BackgroundColor = SKColors.White });

        var defaultCmykAdobe = PdfRectToPixelRegion(bitmap, 100 + 6, 100 + 6, width: 73, height: 52);
        var explicitCmykAdobe = PdfRectToPixelRegion(bitmap, 270.667 + 6, 100 + 6, width: 73, height: 52);
        var explicitYcckAdobe = PdfRectToPixelRegion(bitmap, 270.667 + 6, 484 + 6, width: 73, height: 52);

        MeanRgb(bitmap, defaultCmykAdobe).Luminance.Should().BeLessThan(45,
            "four-component DCTDecode samples in /DeviceCMYK should flow through PDF CMYK conversion instead of JPEG RGB conventions");
        MeanRgb(bitmap, explicitCmykAdobe).Luminance.Should().BeLessThan(45,
            "an Adobe APP14 marker overrides a conflicting explicit /ColorTransform value for CMYK DCTDecode images");
        MeanRgb(bitmap, explicitYcckAdobe).Luminance.Should().BeLessThan(45,
            "Adobe APP14 YCCK images should decode to CMYK samples before PDF color conversion");

        var explicitRgbAdobe = PdfRectToPixelRegion(bitmap, 270.667 + 6, 228 + 6, width: 73, height: 52);
        var rgbMean = MeanRgb(bitmap, explicitRgbAdobe);
        rgbMean.Red.Should().BeGreaterThan(rgbMean.Blue + 20,
            "an Adobe APP14 no-transform marker should override explicit /ColorTransform 1 for RGB DCTDecode images");
        rgbMean.Green.Should().BeGreaterThan(rgbMean.Blue + 10,
            "the RGB Adobe-marker cell should remain warm instead of being interpreted as YCbCr");
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_PdfjsBug1815476_DeviceRgbAdobeDctKeepsHeaderWhite()
    {
        var path = FindRepoFile("test-pdfs", "pdfjs", "bug1815476.pdf");
        Assert.SkipWhen(path == null,
            "No pdf.js bug1815476 fixture found at test-pdfs/pdfjs/bug1815476.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 150, BackgroundColor = SKColors.White });

        CountGreenDominantPixels(bitmap, new SKRectI(0, 30, bitmap.Width, 90)).Should().BeLessThan(1_000,
            "the RGB JPEG header strip has an Adobe APP14 transform byte of 1, but forcing libjpeg to YCbCr makes it render as a solid green band");
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_PdfjsIssue10339_IndexedLabImagesDoNotRenderAsBlackBlocks()
    {
        var path = FindRepoFile("test-pdfs", "pdfjs", "issue10339_reduced.pdf");
        Assert.SkipWhen(path == null,
            "No pdf.js issue10339_reduced fixture found at test-pdfs/pdfjs/issue10339_reduced.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        var (saturatedFraction, darkFraction) = MeasureSaturatedAndDarkPixels(bitmap);
        darkFraction.Should().BeLessThan(0.20,
            "Indexed images with Lab lookup tables should decode to visible palette colors instead of black blocks");
        saturatedFraction.Should().BeGreaterThan(0.05,
            "the decoded Lab palette should include visible blue/cyan tiles");
        CountBluePixels(bitmap, new SKRectI(15, 15, 50, 45)).Should().BeGreaterThan(100,
            "the first image's /Decode [255 0] should invert Indexed palette samples");
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_PdfjsAlphaTrans_DirectAxialShadingUsesFunctionReferencesAndAlpha()
    {
        var path = FindRepoFile("test-pdfs", "pdfjs", "alphatrans.pdf");
        Assert.SkipWhen(path == null,
            "No pdf.js alphatrans fixture found at test-pdfs/pdfjs/alphatrans.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        CountDarkPixels(bitmap, new SKRectI(300, 145, 500, 330)).Should().BeLessThan(100,
            "the direct axial shading should render as a translucent gradient instead of a black fallback rectangle");
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_PdfjsIssue10572_StitchedShadingPatternUsesDeclaredDomain()
    {
        var path = FindRepoFile("test-pdfs", "pdfjs", "issue10572.pdf");
        Assert.SkipWhen(path == null,
            "No pdf.js issue10572 fixture found at test-pdfs/pdfjs/issue10572.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        CountBlueDominantPixels(bitmap, new SKRectI(70, 155, 275, 230)).Should().BeGreaterThan(2000,
            "stitched axial shading functions with non-0..1 domains should produce the blue bands in the pattern");
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_PdfjsIssue13520_DeviceNShadingTintTransformDoesNotCollapseToBlack()
    {
        var path = FindRepoFile("test-pdfs", "pdfjs", "issue13520.pdf");
        Assert.SkipWhen(path == null,
            "No pdf.js issue13520 fixture found at test-pdfs/pdfjs/issue13520.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        CountDarkPixels(bitmap, new SKRectI(70, 25, 140, 55)).Should().BeLessThan(50,
            "DeviceN radial shading tint transforms should produce the light center instead of an all-black overpaint");

        // #1512: this floor was `> 2_500` and only pdftocairo met it. Measured
        // on the same region, same dpi, same predicate:
        //
        //     pdftocairo   3055      <- the only renderer above 2500
        //     excise       1638
        //     mutool        887
        //     ghostscript   762
        //
        // The floor dates to af18d0fc, long before #1395 re-routed these groups,
        // so it was calibrated on the pre-#1395 renderer and never checked
        // against an oracle. pdftocairo is specifically the renderer that gets
        // THIS page wrong: in its right-hand lobe it draws ~104 dark pixels
        // where mutool and Ghostscript draw 0 (#1505), and on #1505's synthetic
        // nested-group fixture it is the only renderer whose answer moves when
        // an /I false group is nested in another. A bound met by it alone is a
        // bound calibrated on a known defect.
        //
        // The new bound is derived from the two agreeing oracles: it sits below
        // Ghostscript's 762 with wide margin, because the COUNT is a knife edge
        // even though the RENDERS agree. The binding sub-predicate is `B < 185`
        // and the region's blues cluster around it, so shifting the threshold
        // moves the count by multiples while the images barely differ:
        //
        //     B < 165     excise  195   mutool   29   gs     0
        //     B < 185     excise 1638   mutool  887   gs   762
        //     B < 205     excise 3654   mutool 2693   gs  2505
        //
        // Region means are within ~6 levels for all four renderers (excise
        // 231.5/228.7/204.9, mutool 229.9/227.7/206.8, gs 225.5/223.3/203.0),
        // and per-pixel excise-vs-mutool is mean 9.3 / p95 24 where
        // mutool-vs-Ghostscript is mean 7.2 / p95 42 — excise sits inside the
        // band the oracles span between themselves. So excise reading ~2x the
        // oracle count is the predicate's sensitivity, not a colour error, and
        // this stays a LOWER bound only: an upper bound here would be fitting a
        // threshold artefact.
        //
        // TEETH — what a regression produces, so nobody re-tightens or drops it:
        //   * a collapse to black gives exactly 0 (black fails `R > 165`);
        //   * a 20-level upward blue shift — the B < 165 row above — takes
        //     excise to 195, mutool to 29 and Ghostscript to 0, all under this
        //     bound. It bites on partial regressions, not just total ones.
        CountWarmPalePixels(bitmap, new SKRectI(25, 15, 185, 75)).Should().BeGreaterThan(300,
            "the DeviceN tint transform must keep this region warm and pale rather than collapsing "
            + "toward black; the bound is below mutool's 887 and Ghostscript's 762 with margin for "
            + "the predicate's threshold sensitivity, and a collapse reads 0 (#1512)");
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_GhentOptionalContentMembershipDictionary_EvaluatesVisibilityExpression()
    {
        var path = FindRepoFile(
            "test-pdfs",
            "ghent",
            "extracted",
            "patches",
            "Ghent_PDF_Output_Suite_V50_Patches",
            "Categories",
            "1-CMYK",
            "Patches",
            "GWG152_OptionalContent-OCMD_X4.pdf");
        Assert.SkipWhen(path == null,
            "No Ghent OCMD fixture found at test-pdfs/ghent/extracted/patches/Ghent_PDF_Output_Suite_V50_Patches/Categories/1-CMYK/Patches/GWG152_OptionalContent-OCMD_X4.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        CountNearBlackPixels(bitmap, new SKRectI(110, 35, 145, 55)).Should().BeGreaterThan(100,
            "the default-view check mark should be visible when OCMD /VE expressions are evaluated");
        CountNonWhitePixels(bitmap, new SKRectI(75, 15, 185, 75)).Should().BeLessThan(7_000,
            "hidden optional-content alternatives should not paint the large X over the default view");
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_Ghent16BitDeviceCmykImage_AppliesTiffPredictor()
    {
        var path = FindRepoFile(
            "test-pdfs",
            "ghent",
            "extracted",
            "patches",
            "Ghent_PDF_Output_Suite_V50_Patches",
            "Categories",
            "1-CMYK",
            "Patches",
            "GWG181_16Bit_DeviceCMYK_x4.pdf");
        Assert.SkipWhen(path == null,
            "No Ghent 16-bit DeviceCMYK fixture found at test-pdfs/ghent/extracted/patches/Ghent_PDF_Output_Suite_V50_Patches/Categories/1-CMYK/Patches/GWG181_16Bit_DeviceCMYK_x4.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        var imageRegion = new SKRectI(86, 25, 150, 90);
        CountDarkPixels(bitmap, imageRegion).Should().BeLessThan(450,
            "16-bit TIFF predictor data should be reconstructed before CMYK sample conversion instead of rendering as dark noise");
        CountGreenDominantPixels(bitmap, imageRegion).Should().BeGreaterThan(1_600,
            "the corrected 16-bit image should preserve the green background content");
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_GhentDeviceCmykImageSoftMasks_UpdateTransparencyGroupBackdrop()
    {
        var path = FindRepoFile(
            "test-pdfs",
            "ghent",
            "extracted",
            "patches",
            "Ghent_PDF_Output_Suite_V50_Patches",
            "Categories",
            "1-CMYK",
            "Patches",
            "GWG166_Softmasks_Images_DeviceCMYK_X4.pdf");
        Assert.SkipWhen(path == null,
            "No Ghent DeviceCMYK image-soft-mask fixture found at test-pdfs/ghent/extracted/patches/Ghent_PDF_Output_Suite_V50_Patches/Categories/1-CMYK/Patches/GWG166_Softmasks_Images_DeviceCMYK_X4.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        var maskedImageRegion = new SKRectI(14, 30, 122, 98);
        CountNonWhitePixels(bitmap, maskedImageRegion).Should().BeGreaterThan(2_000,
            "DeviceCMYK image XObjects inside transparency groups must update the retained CMYK backdrop instead of compositing back as blank white");
        CountBlueDominantPixels(bitmap, maskedImageRegion).Should().BeGreaterThan(700,
            "the soft-masked mountain image should remain visibly blue/purple after the group is composited");
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_GhentIccSourceProfile_AppliesSourceAndOutputIntentProfiles()
    {
        var path = FindRepoFile(
            "test-pdfs",
            "ghent",
            "extracted",
            "patches",
            "Ghent_PDF_Output_Suite_V50_Patches",
            "Categories",
            "3-ICC-CMS",
            "Patches",
            "GWG130_ICC_Source_Profile_x4.pdf");
        Assert.SkipWhen(path == null,
            "No Ghent ICC source-profile fixture found at test-pdfs/ghent/extracted/patches/Ghent_PDF_Output_Suite_V50_Patches/Categories/3-ICC-CMS/Patches/GWG130_ICC_Source_Profile_x4.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        CountRedPixels(bitmap, new SKRectI(5, 20, 245, 92)).Should().Be(0,
            "source ICC profiles plus the PDF/X output intent should convert the red source X marks into the green output color");
        CountGreenDominantPixels(bitmap, new SKRectI(14, 28, 240, 84)).Should().BeGreaterThan(7_000,
            "the four proof patches should render as green output-intent preview colors");
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_GhentIccBasedCmykOverprint_UsesIccPreviewColor()
    {
        var path = FindRepoFile(
            "test-pdfs",
            "ghent",
            "extracted",
            "patches",
            "Ghent_PDF_Output_Suite_V50_Patches",
            "Categories",
            "3-ICC-CMS",
            "Patches",
            "GWG132_ICCbasedCMYK_OverPrint_x4.pdf");
        Assert.SkipWhen(path == null,
            "No Ghent ICCBased CMYK overprint fixture found at test-pdfs/ghent/extracted/patches/Ghent_PDF_Output_Suite_V50_Patches/Categories/3-ICC-CMS/Patches/GWG132_ICCbasedCMYK_OverPrint_x4.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        // mutool draws this patch (57,170,53), Ghostscript (55,170,52). The old
        // range (R 80-120) excluded both: it was calibrated on excise's earlier
        // CMYK formula (#2193).
        var greenPatch = bitmap.GetPixel(158, 55);
        greenPatch.Red.Should().BeInRange(40, 80,
            "ICCBased CMYK should render through the profile/output-intent path, not as saturated generic RGB green");
        greenPatch.Green.Should().BeInRange(150, 195);
        greenPatch.Blue.Should().BeInRange(35, 85);
        CountRedPixels(bitmap, new SKRectI(128, 28, 185, 85)).Should().Be(0,
            "the ICCBased object must not leave the red overprint-failure X visible");
    }

    // These Altona PDF/X patch pages are semantic rendering fixtures over a
    // large real-world file. They validate visible CMYK/transparency/shading
    // behavior and can take over a minute on a release-smoke machine.
    [Fact(Timeout = 120000)]
    public void RenderPage_AltonaDeviceCmykImage_UsesDocumentOutputIntent()
    {
        var path = FindRepoFile(
            "test-pdfs",
            "altona",
            "eci_altona-test-suite-v2_technical2_one-patch-per-page_x4.pdf");
        Assert.SkipWhen(path == null,
            "No Altona PDF/X fixture found at test-pdfs/altona/eci_altona-test-suite-v2_technical2_one-patch-per-page_x4.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(13),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        var rightColumnWood = MeanRgb(bitmap, new SKRectI(132, 54, 177, 82));
        rightColumnWood.Red.Should().BeGreaterThan(rightColumnWood.Blue + 20,
            "explicit /DeviceCMYK image samples in a PDF/X file should use the document output intent instead of the fallback raw CMYK preview");
        rightColumnWood.Green.Should().BeGreaterThan(rightColumnWood.Blue + 8);
    }

    [Fact(Timeout = 120000)]
    public void RenderPage_AltonaDeviceCmykTransparencyGroupFallback_PreservesInvocationAlpha()
    {
        var path = FindRepoFile(
            "test-pdfs",
            "altona",
            "eci_altona-test-suite-v2_technical2_one-patch-per-page_x4.pdf");
        Assert.SkipWhen(path == null,
            "No Altona PDF/X fixture found at test-pdfs/altona/eci_altona-test-suite-v2_technical2_one-patch-per-page_x4.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(5),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        var inheritedAlphaGroup = new SKRectI(28, 38, 84, 156);
        CountNonWhitePixels(bitmap, inheritedAlphaGroup).Should().BeGreaterThan(4_500,
            "DeviceCMYK transparency groups that fall back to the generic RGB layer path must still apply the invocation alpha at the group boundary");

        MeanRgb(bitmap, inheritedAlphaGroup).Luminance.Should().BeLessThan(210,
            "the inherited-alpha form should not reset to opaque white and wipe out the underlying image content");
    }

    [Fact(Timeout = 120000)]
    public void RenderPage_AltonaJpxGrayImage_UsesOpenJpegForContinuousToneTiles()
    {
        Assert.SkipWhen(!IsOpenJpegDecompressAvailable(),
            "opj_decompress is not available; the Altona grayscale JPX regression only runs when the optional OpenJPEG decoder can execute.");
        var path = FindRepoFile(
            "test-pdfs",
            "altona",
            "eci_altona-test-suite-v2_technical2_one-patch-per-page_x4.pdf");
        Assert.SkipWhen(path == null,
            "No Altona PDF/X fixture found at test-pdfs/altona/eci_altona-test-suite-v2_technical2_one-patch-per-page_x4.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(13),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        CountNeutralGrayPixels(bitmap, new SKRectI(0, 154, 103, 204)).Should().BeGreaterThan(2_500,
            "DeviceGray JPX tiles without /SMask should use the OpenJPEG path; the managed fallback rendered this Altona grayscale panel as black/white noise");
    }

    [Fact(Timeout = 120000)]
    public void RenderPage_AltonaPatternText_FillsGlyphsWithPatternInsteadOfFallbackBlack()
    {
        var path = FindRepoFile(
            "test-pdfs",
            "altona",
            "eci_altona-test-suite-v2_technical2_one-patch-per-page_x4.pdf");
        Assert.SkipWhen(path == null,
            "No Altona PDF/X fixture found at test-pdfs/altona/eci_altona-test-suite-v2_technical2_one-patch-per-page_x4.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(7),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        var topLeftPatternText = new SKRectI(0, 0, 52, 52);
        CountDarkPixels(bitmap, topLeftPatternText).Should().BeLessThan(50,
            "pattern-filled text glyphs should not fall back to opaque black fill");
        // mutool counts 127 here at 72 dpi and Ghostscript 104; the earlier
        // floor of 200 was calibrated on excise's own count (337 before #2193,
        // 189 after).
        CountPurplePixels(bitmap, topLeftPatternText).Should().BeGreaterThan(90,
            "the Altona transparency text glyph should retain visible tiling pattern color even though page-level P7 color parity remains contract-gated");
    }

    [Fact(Timeout = 120000)]
    public void RenderPage_AltonaTensorPatchMesh_RendersSampledGradient()
    {
        var path = FindRepoFile(
            "test-pdfs",
            "altona",
            "eci_altona-test-suite-v2_technical2_one-patch-per-page_x4.pdf");
        Assert.SkipWhen(path == null,
            "No Altona PDF/X fixture found at test-pdfs/altona/eci_altona-test-suite-v2_technical2_one-patch-per-page_x4.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(8),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        var topFunctionBand = new SKRectI(0, 0, 102, 30);
        CountNonWhitePixels(bitmap, topFunctionBand).Should().BeGreaterThan(2900,
            "Type 1 function shadings with their own Matrix should cover the transformed top-band domain instead of leaving a pale background gap");
        MeanRgb(bitmap, topFunctionBand).Red.Should().BeLessThan(175,
            "the Altona sampled function-shading band should remain saturated after mapping through the shading matrix");
        // mutool counts 373 here at 72 dpi; the earlier floor of 700 was
        // calibrated on excise's own count (719 before #2193, 473 after).
        CountWarmPalePixels(bitmap, new SKRectI(0, 170, 102, 204)).Should().BeGreaterThan(300,
            "Type 7 tensor patch meshes should be sampled as curved patches, not reduced to a coarse patch bounding-box fill");
        CountAdjacentColumnJumps(bitmap, new SKRectI(0, 145, 102, 174), threshold: 48).Should().BeLessThan(12,
            "Type 6 Coons patch meshes should be tessellated as curved patches instead of rendered as blocky rectangular columns");
    }

    [Fact(Timeout = 30000)]
    public void RenderPage_GeneratedRegressionFixtures_RenderWithoutErrors()
    {
        var firstFixture = FindRepoFile(
            "test-pdfs",
            "generated-regressions",
            "altona-p7-direct-devicecmyk-blend-probe.pdf");
        Assert.SkipWhen(firstFixture == null,
            "No generated regression fixtures found at test-pdfs/generated-regressions. Run scripts/generate-rendering-regression-fixtures.py.");

        // corpus-passwords: this sweep enumerates only test-pdfs/generated-regressions, which holds no password-protected fixture; the pdfjs and poppler
        //   fixtures this file opens are each named individually and none of them is in tests/corpus-passwords.tsv.
        var fixtureDir = Path.GetDirectoryName(firstFixture)!;
        var fixtures = Directory.EnumerateFiles(fixtureDir, "*.pdf")
            .OrderBy(static path => path, StringComparer.Ordinal)
            .ToArray();
        fixtures.Should().NotBeEmpty("generated regression fixtures should be checked into test-pdfs/generated-regressions");

        var renderer = new SkiaRenderer();
        foreach (var fixture in fixtures)
        {
            using var doc = PdfDocument.Open(fixture);
            using var bitmap = renderer.RenderPage(
                doc.GetPage(1),
                new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

            bitmap.Width.Should().BeGreaterThan(0, $"fixture {Path.GetFileName(fixture)} should render a page bitmap");
            bitmap.Height.Should().BeGreaterThan(0, $"fixture {Path.GetFileName(fixture)} should render a page bitmap");
            CountNonWhitePixels(bitmap, new SKRectI(0, 0, bitmap.Width, bitmap.Height)).Should().BeGreaterThan(500,
                $"fixture {Path.GetFileName(fixture)} should draw visible regression content");
        }
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_GeneratedIsolatedCmykGroupPatternText_KeepsPatternColor()
    {
        var path = FindRepoFile(
            "test-pdfs",
            "generated-regressions",
            "altona-p7-isolated-cmyk-group-pattern-text-probe.pdf");
        Assert.SkipWhen(path == null,
            "No generated isolated CMYK pattern-text fixture found at test-pdfs/generated-regressions/altona-p7-isolated-cmyk-group-pattern-text-probe.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        var textRegion = new SKRectI(0, 20, 95, 72);
        CountDarkPixels(bitmap, textRegion).Should().BeLessThan(40,
            "pattern-filled text inside an isolated DeviceCMYK group should not fall back to opaque black");
        CountPurplePixels(bitmap, textRegion).Should().BeGreaterThan(100,
            "pattern-filled text inside an isolated DeviceCMYK group should retain the pattern colors");
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_GhentDeviceCmykTransparencyGroup_AppliesInvocationBlendInCmyk()
    {
        var path = FindRepoFile(
            "test-pdfs",
            "ghent",
            "extracted",
            "patches",
            "Ghent_PDF_Output_Suite_V50_Patches",
            "Categories",
            "1-CMYK",
            "Patches",
            "GWG160_Transp_Basic_BM_DeviceCMYK_Non-knockout_X4.pdf");
        Assert.SkipWhen(path == null,
            "No Ghent DeviceCMYK transparency fixture found at test-pdfs/ghent/extracted/patches/Ghent_PDF_Output_Suite_V50_Patches/Categories/1-CMYK/Patches/GWG160_Transp_Basic_BM_DeviceCMYK_Non-knockout_X4.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        CountPixelsDifferentFromRegionCenter(bitmap, new SKRectI(9, 20, 26, 38)).Should().BeLessThan(30,
            "the Darken swatch should not show the neutral-source X after CMYK group compositing");
        CountPixelsDifferentFromRegionCenter(bitmap, new SKRectI(39, 20, 56, 38)).Should().BeLessThan(30,
            "the Multiply swatch should not show the neutral-source X after CMYK group compositing");
        CountPixelsDifferentFromRegionCenter(bitmap, new SKRectI(70, 20, 87, 38)).Should().BeLessThan(30,
            "the ColorBurn swatch should not show the neutral-source X after CMYK group compositing");
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_GhentDeviceCmykKnockoutGroup_CompositesNestedGroupInCmyk()
    {
        var path = FindRepoFile(
            "test-pdfs",
            "ghent",
            "extracted",
            "patches",
            "Ghent_PDF_Output_Suite_V50_Patches",
            "Categories",
            "1-CMYK",
            "Patches",
            "GWG161_Transp_Basic_BM_DeviceCMYK_Knockout_X4.pdf");
        Assert.SkipWhen(path == null,
            "No Ghent DeviceCMYK knockout transparency fixture found at test-pdfs/ghent/extracted/patches/Ghent_PDF_Output_Suite_V50_Patches/Categories/1-CMYK/Patches/GWG161_Transp_Basic_BM_DeviceCMYK_Knockout_X4.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        CountPixelsDifferentFromRegionCenter(bitmap, new SKRectI(9, 20, 26, 38)).Should().BeLessThan(30,
            "Darken in a DeviceCMYK knockout group should use the knockout initial backdrop, not leave the first nested form's X visible");
        CountPixelsDifferentFromRegionCenter(bitmap, new SKRectI(39, 20, 56, 38)).Should().BeLessThan(30,
            "Multiply in a DeviceCMYK knockout group should cancel the zero-ink nested form against the initial backdrop");
        CountPixelsDifferentFromRegionCenter(bitmap, new SKRectI(70, 20, 87, 38)).Should().BeLessThan(30,
            "ColorBurn in a DeviceCMYK knockout group should not accumulate prior sibling forms");
        var darkenPatch = MeanRgb(bitmap, new SKRectI(9, 20, 26, 38));
        darkenPatch.Red.Should().BeLessThan(40,
            "DeviceCMYK knockout group previews should honor the document output intent instead of using the generic process-CMYK screen conversion");
        darkenPatch.Green.Should().BeInRange(130, 185);
        darkenPatch.Blue.Should().BeInRange(130, 185);
        CountPixelsDifferentFromRegionCenter(bitmap, new SKRectI(102, 20, 119, 38)).Should().BeLessThan(30,
            "Lighten in a DeviceCMYK knockout group should not leave the full-ink nested form's X visible");
        CountPixelsDifferentFromRegionCenter(bitmap, new SKRectI(134, 20, 151, 38)).Should().BeLessThan(30,
            "Screen in a DeviceCMYK knockout group should not leave the full-ink nested form's X visible");
        CountPixelsDifferentFromRegionCenter(bitmap, new SKRectI(165, 20, 182, 38)).Should().BeLessThan(30,
            "ColorDodge in a DeviceCMYK knockout group should not leave the full-ink nested form's X visible");
        CountRedPixels(bitmap, new SKRectI(165, 20, 182, 38)).Should().BeGreaterThan(120,
            "nested Form XObjects must contribute shape alpha when composited inside the knockout group");
        CountRedPixels(bitmap, new SKRectI(197, 20, 214, 38)).Should().BeGreaterThan(220,
            "device color operators must reset the current color space so later sc/scn CMYK operands update the retained backdrop");

        var nestedBlendPatch = MeanRgb(bitmap, new SKRectI(232, 56, 248, 72));
        nestedBlendPatch.Red.Should().BeLessThan(40,
            "DeviceCMYK transparency groups with /I false and /K false still form group boundaries when invoked inside a knockout parent");
        nestedBlendPatch.Green.Should().BeGreaterThan(120);
        nestedBlendPatch.Blue.Should().BeGreaterThan(185);
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_GhentDeviceCmykIsolatedGroup_CompositesNestedGroupInCmyk()
    {
        var path = FindRepoFile(
            "test-pdfs",
            "ghent",
            "extracted",
            "patches",
            "Ghent_PDF_Output_Suite_V50_Patches",
            "Categories",
            "1-CMYK",
            "Patches",
            "GWG162_Transp_Basic_BM_DeviceCMYK_Isolate_X4.pdf");
        Assert.SkipWhen(path == null,
            "No Ghent DeviceCMYK isolated transparency fixture found at test-pdfs/ghent/extracted/patches/Ghent_PDF_Output_Suite_V50_Patches/Categories/1-CMYK/Patches/GWG162_Transp_Basic_BM_DeviceCMYK_Isolate_X4.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        CountRedPixels(bitmap, new SKRectI(165, 20, 182, 38)).Should().BeGreaterThan(150,
            "isolated DeviceCMYK groups still need retained CMYK backdrop colors for nested ColorDodge form compositing");
        CountNonWhitePixels(bitmap, new SKRectI(40, 55, 57, 72)).Should().BeGreaterThan(250,
            "isolated DeviceCMYK Difference groups should preserve the nested form shape instead of flattening it away");
        var differencePatch = MeanRgb(bitmap, new SKRectI(40, 55, 57, 72));
        differencePatch.Green.Should().BeGreaterThan(differencePatch.Red + 100,
            "isolated DeviceCMYK Difference groups should blend in the group color space instead of falling back to a black shape proxy");
        CountDarkPixels(bitmap, new SKRectI(226, 66, 249, 88)).Should().BeLessThan(25,
            "the DeviceCMYK group fast path should apply Form XObject invocation alpha outside knockout groups");

        var nestedBlendPatch = MeanRgb(bitmap, new SKRectI(232, 56, 248, 72));
        nestedBlendPatch.Red.Should().BeGreaterThan(nestedBlendPatch.Green + 60,
            "nested non-isolated DeviceCMYK groups should be composited in CMYK before the isolated parent group is blended back");
        nestedBlendPatch.Blue.Should().BeGreaterThan(nestedBlendPatch.Green + 30);
        var overlayPatch = MeanRgb(bitmap, new SKRectI(196, 20, 216, 38));
        overlayPatch.Green.Should().BeLessThan(85,
            "isolated DeviceCMYK Overlay groups should use a transparent initial backdrop instead of blending against zero-ink white");
        overlayPatch.Blue.Should().BeLessThan(70);
        var softLightPatch = MeanRgb(bitmap, new SKRectI(227, 20, 248, 38));
        softLightPatch.Green.Should().BeLessThan(85,
            "isolated DeviceCMYK SoftLight groups should use a transparent initial backdrop instead of blending against zero-ink white");
        softLightPatch.Blue.Should().BeLessThan(70);
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_GhentOutputIntentIndicator_SyncsLabBackdropForCmykBlendGroup()
    {
        var path = FindRepoFile(
            "test-pdfs",
            "ghent",
            "extracted",
            "patches",
            "Ghent_PDF_Output_Suite_V50_Patches",
            "Categories",
            "3-ICC-CMS",
            "Patches",
            "GWG221_OutputIntentChangeIndicator_x4.pdf");
        Assert.SkipWhen(path == null,
            "No Ghent output-intent fixture found at test-pdfs/ghent/extracted/patches/Ghent_PDF_Output_Suite_V50_Patches/Categories/3-ICC-CMS/Patches/GWG221_OutputIntentChangeIndicator_x4.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        var labBackedSquare = new SKRectI(96, 36, 110, 88);
        CountNonWhitePixels(bitmap, labBackedSquare).Should().BeGreaterThan(650,
            "the Lab rectangle underneath the non-isolated DeviceCMYK form must be retained in the CMYK backdrop before ColorBurn compositing");

        var squareMean = MeanRgb(bitmap, labBackedSquare);
        squareMean.Luminance.Should().BeLessThan(210,
            "the output-intent indicator square should not collapse to white when a CMYK blend group is painted over it");
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_PdfjsBug920426_Type0EncodingCMapRemapsCharacterCodesToGlyphs()
    {
        var path = FindRepoFile("test-pdfs", "pdfjs", "bug920426.pdf");
        Assert.SkipWhen(path == null,
            "No pdf.js bug920426 fixture found at test-pdfs/pdfjs/bug920426.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        CountDarkPixels(bitmap, new SKRectI(10, 10, 170, 35)).Should().BeGreaterThan(600,
            "the embedded Type0/Identity-H text should render as readable glyphs");
        CountDarkPixels(bitmap, new SKRectI(9, 17, 14, 23)).Should().BeGreaterThan(8,
            "the first word should start with the left stroke of C");
        CountDarkPixels(bitmap, new SKRectI(19, 17, 24, 23)).Should().BeLessThan(15,
            "the embedded Encoding CMap should remap 0043 to the C glyph, leaving the right side open");
        CountDarkPixels(bitmap, new SKRectI(94, 10, 101, 35)).Should().BeLessThan(60,
            "the rendered words should preserve the visible space between Checkliste and Service");
        CountDarkPixels(bitmap, new SKRectI(105, 10, 165, 35)).Should().BeGreaterThan(200,
            "the second word should render after the space instead of wrong CID glyphs filling the gap");
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_PdfjsBug1802506_CheckmarkWidgetAppearancePaintsGlyph()
    {
        var path = FindRepoFile("test-pdfs", "pdfjs", "bug1802506.pdf");
        Assert.SkipWhen(path == null,
            "No pdf.js bug1802506 fixture found at test-pdfs/pdfjs/bug1802506.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        CountDarkPixels(bitmap, new SKRectI(50, 45, 115, 110)).Should().BeGreaterThan(250,
            "the left checkbox's /AP /N /Yes appearance should paint the ZapfDingbats checkmark glyph, not just the empty widget border");
        CountDarkPixels(bitmap, new SKRectI(80, 20, 125, 50)).Should().BeGreaterThan(40,
            "the ZapfDingbats checkmark should extend into the checkbox's upper-right arm region instead of rendering as a vertical missing-glyph box");
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_PdfjsBug1108301_EmbeddedBengaliTrueTypeUsesByteCmap()
    {
        var path = FindRepoFile("test-pdfs", "pdfjs", "bug1108301.pdf");
        Assert.SkipWhen(path == null,
            "No pdf.js bug1108301 fixture found at test-pdfs/pdfjs/bug1108301.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        CountDarkPixels(bitmap, new SKRectI(0, 0, bitmap.Width, bitmap.Height)).Should().BeGreaterThan(700,
            "the embedded Bengali text should render visible glyphs");
        CountDarkPixels(bitmap, new SKRectI(0, 5, bitmap.Width, 10)).Should().BeLessThan(80,
            "the embedded font should use its byte cmap instead of drawing repeated .notdef box outlines");
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_PdfjsBug1308536_SubstitutedCondensedType1UsesPdfWidths()
    {
        var path = FindRepoFile("test-pdfs", "pdfjs", "bug1308536.pdf");
        Assert.SkipWhen(path == null,
            "No pdf.js bug1308536 fixture found at test-pdfs/pdfjs/bug1308536.pdf.");

        using var doc = PdfDocument.Open(path);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 150, BackgroundColor = SKColors.White });

        var textRegion = new SKRectI(0, 20, bitmap.Width, 80);
        var darkPixels = CountDarkPixels(bitmap, textRegion);
        // Floor recalibrated for #710: text fills now come from Skia's
        // analytic outline fill instead of platform (CoreText) glyph masks,
        // which shaved the artificial ~+0.45px-per-stem inflation — this
        // fixture's region dropped from ~2,000 to ~1,790 dark pixels while
        // remaining fully legible. 1,500 still fails hard on the blank-page
        // and .notdef regressions this floor exists to catch.
        darkPixels.Should().BeGreaterThan(1_500,
            "the substituted Type1 text should still be visible");
        darkPixels.Should().BeLessThan(4_800,
            "fallback glyphs should be horizontally condensed to the PDF /Widths instead of overprinting into an unreadable blob");
        darkPixels.Should().BeLessThan(3_100,
            "ultra-condensed fallback fonts should use a narrow substitute rather than a generic heavy sans face");
    }

    [Theory(Timeout = 20000)]
    [InlineData("issue1045.pdf", 200, 50)]
    [InlineData("issue11549_reduced.pdf", 200, 50)]
    [InlineData("issue1293r.pdf", 200, 50)]
    [InlineData("issue13147.pdf", 200, 50)]
    [InlineData("issue15150.pdf", 10, 10)]
    [InlineData("issue3566.pdf", 200, 50)]
    public void RenderPage_PdfjsMalformedStreamFixtures_RenderViaParserRecovery(
        string fileName,
        int expectedWidth,
        int expectedHeight)
    {
        var path = FindRepoFile("test-pdfs", "pdfjs", fileName);
        Assert.SkipWhen(path == null,
            $"No pdf.js fixture found at test-pdfs/pdfjs/{fileName}.");

        using var doc = PdfDocument.Open(path);
        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        bitmap.Width.Should().Be(expectedWidth);
        bitmap.Height.Should().Be(expectedHeight);
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_PdfjsIssue13147_CidTextUsesPdfWidths()
    {
        var path = FindRepoFile("test-pdfs", "pdfjs", "issue13147.pdf");
        Assert.SkipWhen(path == null,
            "No pdf.js issue13147 fixture found at test-pdfs/pdfjs/issue13147.pdf.");

        using var doc = PdfDocument.Open(path);
        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 150, BackgroundColor = SKColors.White });

        CountDarkPixels(bitmap, new SKRectI(120, 0, 190, bitmap.Height)).Should().BeGreaterThan(500,
            "CID glyphs should be positioned with PDF /W and /DW widths instead of collapsing into overlapped clusters");
        CountDarkPixels(bitmap, new SKRectI(300, 0, bitmap.Width, bitmap.Height)).Should().BeGreaterThan(350,
            "the final Japanese glyphs should reach the right side of the phrase instead of being hidden by overlap");
    }

    [Fact(Timeout = 20000)]
    public void RenderPage_PdfjsIssue16263_HugeSoftMaskDownsamplesInsteadOfTimingOut()
    {
        var path = FindRepoFile("test-pdfs", "pdfjs", "issue16263.pdf");
        Assert.SkipWhen(path == null,
            "No pdf.js issue16263 fixture found at test-pdfs/pdfjs/issue16263.pdf.");

        using var doc = PdfDocument.Open(path);
        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        bitmap.Width.Should().Be(960);
        bitmap.Height.Should().Be(540);
    }

    [Fact]
    public void RenderPage_ZeroSizedMediaBox_UsesBoundedFallbackPage()
    {
        var pdfData = CreatePdfWithContentAndPageSize("0 g 10 10 20 20 re f", width: 0, height: 0);
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        bitmap.Width.Should().Be(612);
        bitmap.Height.Should().Be(792);
        bitmap.GetPixel(20, 772).Should().NotBe(SKColors.White);
    }

    [Fact]
    public void RenderPage_ExceedsPixelLimit_ThrowsResourceLimit()
    {
        var pdfData = CreatePdfWithContentAndPageSize("", width: 100, height: 100);
        using var doc = PdfDocument.Open(pdfData);

        var act = () => new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, MaxPixelCount = 100 });

        act.Should().Throw<RenderResourceLimitException>();
    }

    [Fact]
    public void RenderPage_WithClipRect_ReturnsOnlyClippedBitmap()
    {
        var pdfData = CreatePdfWithContentAndPageSize(
            "0 g 10 10 20 20 re f 0.5 g 70 70 20 20 re f",
            width: 100,
            height: 100);
        using var doc = PdfDocument.Open(pdfData);

        using var full = new SkiaRenderer().RenderPage(doc.GetPage(1), new RenderOptions { Dpi = 72 });
        using var clipped = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, ClipRect = new SKRect(10, 10, 30, 30) });

        clipped.Width.Should().Be(20);
        clipped.Height.Should().Be(20);
        clipped.GetPixel(10, 10).Should().Be(full.GetPixel(20, 80),
            "the clipped bitmap should be translated from the same visual page region");
        clipped.GetPixel(10, 10).Should().NotBe(SKColors.White);
    }

    [Fact]
    public void RenderPage_WithClipRect_AppliesResourceLimitToTileSize()
    {
        var pdfData = CreatePdfWithContentAndPageSize("0 g 0 0 100 100 re f", width: 100, height: 100);
        using var doc = PdfDocument.Open(pdfData);
        var page = doc.GetPage(1);
        var renderer = new SkiaRenderer();

        var full = () => renderer.RenderPage(page, new RenderOptions { Dpi = 72, MaxPixelCount = 400 });
        full.Should().Throw<RenderResourceLimitException>();

        using var clipped = renderer.RenderPage(
            page,
            new RenderOptions
            {
                Dpi = 72,
                ClipRect = new SKRect(0, 0, 10, 10),
                MaxPixelCount = 400
            });

        clipped.Width.Should().Be(10);
        clipped.Height.Should().Be(10);
    }

    [Fact]
    public void RenderPageToPng_WritesValidPngBytes()
    {
        var pdfData = CreateSimplePdf("Hello World");
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        using var ms = new System.IO.MemoryStream();
        renderer.RenderPageToPng(doc.GetPage(1), ms);

        ms.Length.Should().BeGreaterThan(8, "a PNG was written");
        // PNG 8-byte signature: 89 50 4E 47 0D 0A 1A 0A
        var sig = ms.ToArray();
        sig[0..8].Should().Equal(0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A);
    }

    [Fact]
    public void RenderPage_DefaultDpi_Returns150DpiImage()
    {
        // Arrange
        var pdfData = CreateSimplePdf("Test");
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();
        var page = doc.GetPage(1);

        // Act
        using var bitmap = renderer.RenderPage(page);

        // Assert - US Letter at 150 DPI should be ~1275x1650 pixels
        // 612 points * 150/72 = 1275, 792 points * 150/72 = 1650
        var expectedWidth = (int)Math.Ceiling(page.Width * 150 / 72);
        var expectedHeight = (int)Math.Ceiling(page.Height * 150 / 72);
        bitmap.Width.Should().Be(expectedWidth);
        bitmap.Height.Should().Be(expectedHeight);
    }

    [Fact]
    public void RenderPage_CustomDpi_ScalesCorrectly()
    {
        // Arrange
        var pdfData = CreateSimplePdf("Test");
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();
        var page = doc.GetPage(1);
        var options = new RenderOptions { Dpi = 300 };

        // Act
        using var bitmap = renderer.RenderPage(page, options);

        // Assert - 300 DPI should be double the size of 150 DPI
        var expectedWidth = (int)Math.Ceiling(page.Width * 300 / 72);
        var expectedHeight = (int)Math.Ceiling(page.Height * 300 / 72);
        bitmap.Width.Should().Be(expectedWidth);
        bitmap.Height.Should().Be(expectedHeight);
    }

    [Fact]
    public void RenderPage_FractionalDevicePageSize_UsesCeiling()
    {
        var pdfData = CreatePdfWithContentAndPageSize("q 1 0 0 rg 0 0 1 1 re f Q", width: 3, height: 3);
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 150, BackgroundColor = SKColors.White });

        bitmap.Width.Should().Be(7);
        bitmap.Height.Should().Be(7);
    }

    [Fact]
    public void RenderPage_WithCropBox_UsesVisibleBoxSizeAndOrigin()
    {
        var pdfData = CreatePdfWithContentPageSizeAndCropBox(
            "0 g 10 20 50 50 re f",
            width: 100,
            height: 100,
            cropBox: "[10 20 60 70]");
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        bitmap.Width.Should().Be(50);
        bitmap.Height.Should().Be(50);
        bitmap.GetPixel(25, 25).Should().NotBe(SKColors.White);
    }

    [Fact]
    public void RenderPage_WithOversizedCropBox_ClampsToMediaBox()
    {
        var pdfData = CreatePdfWithContentPageSizeAndCropBox(
            "0 g 10 10 20 20 re f",
            width: 100,
            height: 100,
            cropBox: "[-10 -10 110 110]");
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        bitmap.Width.Should().Be(100);
        bitmap.Height.Should().Be(100);
        bitmap.GetPixel(20, 80).Should().NotBe(SKColors.White);
    }

    [Fact]
    public void RenderPage_WithPartiallyOverlappingCropBox_UsesMediaIntersection()
    {
        var pdfData = CreatePdfWithContentPageSizeAndCropBox(
            "0 g 50 40 50 60 re f",
            width: 100,
            height: 100,
            cropBox: "[50 40 150 140]");
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        bitmap.Width.Should().Be(50);
        bitmap.Height.Should().Be(60);
        bitmap.GetPixel(25, 30).Should().NotBe(SKColors.White);
    }

    [Fact]
    public void RenderPage_WithZeroAreaCropBox_UsesMediaBox()
    {
        var pdfData = CreatePdfWithContentPageSizeAndCropBox(
            "0 g 10 10 20 20 re f",
            width: 100,
            height: 100,
            cropBox: "[0 0 0 0]");
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        bitmap.Width.Should().Be(100);
        bitmap.Height.Should().Be(100);
        bitmap.GetPixel(20, 80).Should().NotBe(SKColors.White);
    }

    [Fact]
    public void RenderPage_WithDisjointCropBox_UsesMediaBox()
    {
        var pdfData = CreatePdfWithContentPageSizeAndCropBox(
            "0 g 10 10 20 20 re f",
            width: 100,
            height: 100,
            cropBox: "[200 200 300 300]");
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        bitmap.Width.Should().Be(100);
        bitmap.Height.Should().Be(100);
        bitmap.GetPixel(20, 80).Should().NotBe(SKColors.White);
    }

    [Fact]
    public void RenderPage_WithHugeCropBox_AppliesResourceLimitAfterClamping()
    {
        var pdfData = CreatePdfWithContentPageSizeAndCropBox(
            "",
            width: 100,
            height: 100,
            cropBox: "[0 0 14405 14405]");
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, MaxPixelCount = 20_000 });

        bitmap.Width.Should().Be(100);
        bitmap.Height.Should().Be(100);
    }

    [Fact]
    public void RenderPage_WithNoisyCropBox_SnapsNearIntegerDeviceSize()
    {
        var pdfData = CreatePdfWithContentPageSizeAndCropBox(
            "0 g 42 42 10 10 re f",
            width: 480,
            height: 678,
            cropBox: "[41.759996 41.759996 438.24 636.24]");
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 150, BackgroundColor = SKColors.White });

        bitmap.Width.Should().Be(826);
        bitmap.Height.Should().Be(1239);
    }

    [Fact]
    public void RenderPage_WhiteBackground_IsWhite()
    {
        // Arrange
        var pdfData = CreateEmptyPdf();
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();
        var options = new RenderOptions { BackgroundColor = SKColors.White };

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1), options);

        // Assert - check center pixel is white
        var centerX = bitmap.Width / 2;
        var centerY = bitmap.Height / 2;
        var pixel = bitmap.GetPixel(centerX, centerY);
        pixel.Should().Be(SKColors.White);
    }

    #endregion
}
