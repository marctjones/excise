using AwesomeAssertions;
using Excise.Core.Document;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Visual;

[Trait("Kind", "Unit")]
public class OptionalContentRenderingTests
{
    [Fact]
    public void RenderPage_OffOptionalContentGroup_SuppressesPaintByObjectReference()
    {
        var pdf = CreatePdfWithDuplicateNamedOptionalContentGroups();

        using var doc = PdfDocument.Open(pdf);
        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, AntiAlias = false });

        CountBlackPixels(bitmap).Should().BeGreaterThan(500,
            "the visible OCG should still paint even when another OCG has the same display name");
        CountGreenPixels(bitmap).Should().BeLessThan(20,
            "the OCG listed in /OCProperties /D /OFF should not paint");
    }

    [Fact]
    public void RenderPage_OffOptionalContentGroupOnFormXObject_SuppressesXObjectPaint()
    {
        var pdf = CreatePdfWithOptionalContentFormXObjects();

        using var doc = PdfDocument.Open(pdf);
        using var bitmap = new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = 72, AntiAlias = false });

        CountBlackPixels(bitmap).Should().BeGreaterThan(500,
            "the visible form XObject should still paint");
        CountGreenPixels(bitmap).Should().BeLessThan(20,
            "a form XObject with /OC pointing to an off OCG should not paint");
    }

    private static int CountBlackPixels(SKBitmap bitmap)
    {
        var count = 0;
        for (int y = 0; y < bitmap.Height; y++)
        {
            for (int x = 0; x < bitmap.Width; x++)
            {
                var pixel = bitmap.GetPixel(x, y);
                if (pixel.Red < 30 && pixel.Green < 30 && pixel.Blue < 30)
                    count++;
            }
        }
        return count;
    }

    private static int CountGreenPixels(SKBitmap bitmap)
    {
        var count = 0;
        for (int y = 0; y < bitmap.Height; y++)
        {
            for (int x = 0; x < bitmap.Width; x++)
            {
                var pixel = bitmap.GetPixel(x, y);
                if (pixel.Red < 40 && pixel.Green > 180 && pixel.Blue < 40)
                    count++;
            }
        }
        return count;
    }

    private static byte[] CreatePdfWithDuplicateNamedOptionalContentGroups()
    {
        var content = string.Join('\n',
            "q",
            "/OC /Visible BDC",
            "0 0 0 rg",
            "10 10 30 30 re f",
            "EMC",
            "/OC /Hidden BDC",
            "0 1 0 rg",
            "50 10 30 30 re f",
            "EMC",
            "Q",
            "");

        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [5 0 R 6 0 R] /D << /ON [5 0 R] "
                + "/OFF [6 0 R] >> >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << /Properties << "
                + "/Visible 5 0 R /Hidden 6 0 R >> >> /Contents 4 0 R >>",
            RawPdf.Stream(content),
            "<< /Type /OCG /Name (Layer) >>",
            "<< /Type /OCG /Name (Layer) >>",
        ]);
    }

    private static byte[] CreatePdfWithOptionalContentFormXObjects()
    {
        var pageContent = string.Join('\n',
            "q 1 0 0 1 10 10 cm /VisibleForm Do Q",
            "q 1 0 0 1 50 10 cm /HiddenForm Do Q",
            "");
        var visibleFormContent = "0 0 0 rg 0 0 30 30 re f\n";
        var hiddenFormContent = "0 1 0 rg 0 0 30 30 re f\n";

        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [5 0 R 6 0 R] /D << /ON [5 0 R] "
                + "/OFF [6 0 R] >> >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << /XObject << "
                + "/VisibleForm 7 0 R /HiddenForm 8 0 R >> >> /Contents 4 0 R >>",
            RawPdf.Stream(pageContent),
            "<< /Type /OCG /Name (Layer) >>",
            "<< /Type /OCG /Name (Layer) >>",
            RawPdf.Stream(visibleFormContent, "/Type /XObject /Subtype /Form /FormType 1 /BBox [0 0 30 30] /OC 5 0 R"),
            RawPdf.Stream(hiddenFormContent, "/Type /XObject /Subtype /Form /FormType 1 /BBox [0 0 30 30] /OC 6 0 R"),
        ]);
    }
}
