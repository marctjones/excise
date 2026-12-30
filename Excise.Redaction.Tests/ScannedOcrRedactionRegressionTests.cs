using System.IO;
using System.Linq;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Xunit;
using Excise.TestSupport;

namespace Excise.Core.Tests.Text.Segmentation;

/// <summary>
/// Adversarial scanned/OCR redaction coverage for #585.
/// </summary>
public sealed class ScannedOcrRedactionRegressionTests
{
    [Fact]
    public void RedactText_HiddenOcrLayerUnderRaster_RemovesTextAndRasterBytesFromSavedPdf()
    {
        const string ocrSecret = "OCRLAYERSECRET";
        const string rasterMarker = "RASTER_MARKER_585";
        var pdf = BuildPdfWithImageXObject(
            content:
                $"BT /F1 20 Tf 100 700 Td ({ocrSecret}) Tj ET\n" +
                "q 260 0 0 80 80 660 cm /Im0 Do Q\n",
            rasterMarker,
            includeFont: true);

        Encoding.Latin1.GetString(pdf).Should().Contain(ocrSecret).And.Contain(rasterMarker);

        using var doc = PdfDocument.Open(pdf);
        HiddenTextDetector.ScanPage(doc.GetPage(1)).Should().ContainSingle(r =>
            r.Text == ocrSecret && r.HiddenBy == "image /Im0");

        doc.RedactText(ocrSecret, RedactionOptions.Default with { DrawBox = false }).VerifiedRemovals.Should().Be(1);

        var saved = doc.SaveToBytes();
        SavedPdfLeakScanner.AllCarriersText(saved).Should()
            .NotContain(ocrSecret)
            .And.NotContain(rasterMarker,
                "a scanned-page image overlapping the targeted OCR text must not remain reachable after save");

        using var reopened = PdfDocument.Open(saved);
        string.Concat(reopened.GetPage(1).Letters.Select(l => l.Value))
            .Should().NotContain(ocrSecret);
        HiddenTextDetector.ScanPage(reopened.GetPage(1)).Should().BeEmpty();
    }

    [Fact]
    public void RedactArea_ImageOnlySensitiveRegion_RemovesRasterObjectBytesFromSavedPdf()
    {
        const string rasterMarker = "SCANNEDIMAGESECRET";
        var pdf = BuildPdfWithImageXObject(
            content: "q 160 0 0 80 100 640 cm /Im0 Do Q\n",
            rasterMarker,
            includeFont: false);

        Encoding.Latin1.GetString(pdf).Should().Contain(rasterMarker);

        using var doc = PdfDocument.Open(pdf);
        doc.GetPage(1).RedactArea(new PdfRectangle(110, 650, 150, 680), RedactionOptions.Default with { DrawBox = false });

        var saved = doc.SaveToBytes();
        SavedPdfLeakScanner.AllCarriersText(saved).Should().NotContain(rasterMarker,
            "image-only sensitive pixels must be redacted at object/reachability level, not only by dropping the Do operator");

        using var reopened = PdfDocument.Open(saved);
        reopened.GetPage(1).GetContentStream().Operators
            .Should().NotContain(op => op.Name == "Do" && op.GetName(0) == "Im0");
    }

    private static byte[] BuildPdfWithImageXObject(string content, string imageMarker, bool includeFont)
    {
        var contentBytes = Encoding.Latin1.GetBytes(content);
        var imageBytes = Encoding.Latin1.GetBytes(imageMarker);
        List<string> objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        ];

        var fontResources = includeFont ? " /Font << /F1 6 0 R >>" : string.Empty;
        objects.Add("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /XObject << "
            + $"/Im0 5 0 R >>{fontResources} >> >>");
        objects.Add(RawPdf.Stream(contentBytes));
        objects.Add(RawPdf.Stream(imageBytes, $"/Type /XObject /Subtype /Image /Width {imageBytes.Length} /Height 1 /ColorSpace /DeviceGray "
            + "/BitsPerComponent 8"));

        if (includeFont)
        {
            objects.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        }
        return RawPdf.FromObjects(objects);
    }
}
