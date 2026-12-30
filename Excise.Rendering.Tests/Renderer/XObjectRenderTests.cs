using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using SkiaSharp;
using Xunit;
using static Excise.Rendering.Tests.Renderer.RendererTestHelpers;

namespace Excise.Rendering.Tests.Renderer;

/// <summary>
/// Form and image XObject rendering through Do (issue #299).
/// </summary>
[Trait("Kind", "Unit")]
public class XObjectRenderTests
{
    #region XObject Rendering Tests (Issue #299)

    [Fact]
    public void RenderPage_ImageXObject_RendersImage()
    {
        // Arrange - Create PDF with a grayscale image XObject
        var pdfData = CreatePdfWithImageXObject(width: 10, height: 10, grayscale: true);
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - image should be rendered (non-white pixels somewhere)
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);

        // Image XObjects render successfully - check for non-white pixels
        bool hasNonWhitePixels = false;
        for (int y = 0; y < bitmap.Height && !hasNonWhitePixels; y++)
        {
            for (int x = 0; x < bitmap.Width; x++)
            {
                if (bitmap.GetPixel(x, y) != SKColors.White)
                {
                    hasNonWhitePixels = true;
                    break;
                }
            }
        }

        hasNonWhitePixels.Should().BeTrue("Image XObject should render non-white pixels");
    }

    [Fact]
    public void RenderPage_FormXObject_RendersContent()
    {
        // Arrange - Create PDF with Form XObject containing a rectangle
        var pdfData = CreatePdfWithFormXObject();
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - Form's content should be rendered
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);

        // Check if any non-white pixels exist (form rendering working)
        bool hasNonWhitePixels = false;
        for (int y = 0; y < bitmap.Height && !hasNonWhitePixels; y++)
        {
            for (int x = 0; x < bitmap.Width; x++)
            {
                if (bitmap.GetPixel(x, y) != SKColors.White)
                {
                    hasNonWhitePixels = true;
                    break;
                }
            }
        }

        hasNonWhitePixels.Should().BeTrue("Form XObject content should render");
    }

    [Fact(Timeout = 5000)]
    public void RenderPage_SelfReferentialFormXObject_SkipsRecursiveDoAndKeepsOuterPaint()
    {
        var pdfData = CreatePdfWithFormXObjectAndContent(
            content: "/Fm1 Do",
            formContent: "0 g 10 10 80 80 re f /Fm1 Do",
            formResources: "<< /XObject << /Fm1 6 0 R >> >>");
        using var doc = PdfDocument.Open(pdfData);

        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        CountDarkPixels(bitmap, new SKRectI(10, bitmap.Height - 90, 90, bitmap.Height - 10))
            .Should().BeGreaterThan(5_000,
                "the outer form paint must survive while its recursive Do invocation is skipped");
    }

    [Fact]
    public void RenderPage_ScaledImageXObject_AppliesCTM()
    {
        // Arrange - Image XObject with scaling transformation
        var pdfData = CreatePdfWithScaledImageXObject();
        using var doc = PdfDocument.Open(pdfData);
        var renderer = new SkiaRenderer();

        // Act
        using var bitmap = renderer.RenderPage(doc.GetPage(1));

        // Assert - verify rendering completed successfully
        bitmap.Should().NotBeNull();
        bitmap.Width.Should().BeGreaterThan(0);
    }

    #endregion

    /// <summary>
    /// render fuzz target: a tiling pattern painted with itself, and a soft mask whose group is
    /// masked by itself, recursed until the stack overflowed, which ends the process.
    /// </summary>
    [Theory]
    [InlineData("/Pattern cs /P1 scn 0 0 600 700 re f")]
    [InlineData("/G1 gs 0 0 600 700 re f")]
    public void ContentThatInvokesItself_FinishesTheRestOfThePage(string invokesItself)
    {
        using var doc = PdfDocument.Open(CreatePdfWithContent(invokesItself + " /None gs 0 g 0 720 600 60 re f"));
        var resources = new PdfDictionary();
        var bbox = new PdfArray(new PdfInteger(0), new PdfInteger(0), new PdfInteger(600), new PdfInteger(700));
        var self = System.Text.Encoding.ASCII.GetBytes(invokesItself);
        var pattern = new PdfStream(new PdfDictionary
        {
            ["PatternType"] = new PdfInteger(1),
            ["PaintType"] = new PdfInteger(1),
            ["TilingType"] = new PdfInteger(1),
            ["BBox"] = bbox,
            ["XStep"] = new PdfInteger(600),
            ["YStep"] = new PdfInteger(700),
            ["Resources"] = resources,
        }, self);
        var group = new PdfStream(new PdfDictionary
        {
            ["Subtype"] = new PdfName("Form"),
            ["BBox"] = bbox,
            ["Resources"] = resources,
            ["Group"] = new PdfDictionary { ["S"] = new PdfName("Transparency"), ["CS"] = new PdfName("DeviceGray") },
        }, self);
        resources["Pattern"] = new PdfDictionary { ["P1"] = pattern };
        resources["ExtGState"] = new PdfDictionary
        {
            ["G1"] = new PdfDictionary { ["SMask"] = new PdfDictionary { ["S"] = new PdfName("Luminosity"), ["G"] = group } },
            ["None"] = new PdfDictionary { ["SMask"] = new PdfName("None") },
        };
        doc.GetPage(1).Dictionary["Resources"] = resources;

        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1), new RenderOptions { Dpi = 72 });

        bitmap.GetPixel(300, 40).Red.Should().BeLessThan(50, "what follows on the page is still drawn");
    }

    /// <summary>dct fuzz target: an image whose first filter fails cost the whole page.</summary>
    [Theory]
    [InlineData("DCTDecode")]
    [InlineData("JPXDecode")]
    public void ImageBehindAnUndecodableFilter_LeavesTheRestOfThePage(string codec)
    {
        using var doc = PdfDocument.Open(CreatePdfWithContent("q 100 0 0 100 0 0 cm /Im1 Do Q 0 g 0 720 600 60 re f"));
        var image = new PdfStream(new PdfDictionary
        {
            ["Subtype"] = new PdfName("Image"),
            ["Width"] = new PdfInteger(8),
            ["Height"] = new PdfInteger(8),
            ["BitsPerComponent"] = new PdfInteger(8),
            ["ColorSpace"] = new PdfName("DeviceGray"),
            ["Filter"] = new PdfArray(new PdfName("Unknown"), new PdfName(codec)),
        }, [1, 2, 3, 4]);
        doc.GetPage(1).Dictionary["Resources"] = new PdfDictionary { ["XObject"] = new PdfDictionary { ["Im1"] = image } };

        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1), new RenderOptions { Dpi = 72 });

        bitmap.GetPixel(300, 40).Red.Should().BeLessThan(50);
    }
}
