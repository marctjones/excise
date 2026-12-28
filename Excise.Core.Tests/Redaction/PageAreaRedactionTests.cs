using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.Core.Tests.Text.Segmentation;
using Excise.Core.Text;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Redaction;

/// <summary>#2864: one area, several areas and the same area twice go through the same steps.</summary>
public class PageAreaRedactionTests
{
    private static readonly PdfRectangle Word = new(70, 695, 130, 715);

    [Fact]
    public void WithoutAreas_NothingChanges()
    {
        using var document = PdfDocument.Open(Page());

        var counts = Redact(document, []).Counts;

        counts.Should().Be(default(ImageRedactionCounts));
        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), "Secretman").Should().NotBeEmpty();
    }

    [Fact]
    public void AnAreaGivenTwice_CutsTheSameAsOnce()
    {
        using var once = PdfDocument.Open(Page());
        using var twice = PdfDocument.Open(Page());

        Redact(once, [Word]);
        Redact(twice, [Word, Word]);

        SavedPdfLeakScanner.FindTerm(Page(), "Secretman").Should().NotBeEmpty("guard: the word is in the input");
        SavedPdfLeakScanner.FindTerm(once.SaveToBytes(), "Secretman").Should().BeEmpty();
        Content(once).Should().Contain("Kept");
        Content(twice).Should().Be(Content(once));

        static string Content(PdfDocument document) =>
            Encoding.Latin1.GetString(document.GetPage(1).GetContentStreamBytes());
    }

    [Fact]
    public void OriginalsTheFileStillUses_AreReportedInOneOrder()
    {
        using var one = PdfDocument.Open(SharedFormAndPicture());
        using var several = PdfDocument.Open(SharedFormAndPicture());
        var area = new PdfRectangle(60, 680, 300, 740);

        var forOne = StillDrawn(one.GetPage(1).RedactAreasWithReport([area], new RedactionOptions()));
        var forSeveral = StillDrawn(several.GetPage(1).RedactAreasWithReport([area, area], new RedactionOptions()));

        forOne.Should().HaveCount(2);
        forOne[0].Should().StartWith("form XObject");
        forOne[1].Should().StartWith("image XObject");
        forSeveral.Should().Equal(forOne);

        static List<string> StillDrawn(RedactionReport report) =>
            report.Carriers.Select(c => c.Carrier).Where(c => c.Contains("still drawn", StringComparison.Ordinal)).ToList();
    }

    [Fact]
    public void AMarkerMovesWithItsLine_ForOneAreaAndForSeveral()
    {
        using var one = PdfDocument.Open(Page());
        using var several = PdfDocument.Open(Page());
        var elsewhere = new PdfRectangle(5, 5, 6, 6);

        var shifts = Redact(one, [Word]).MarkerShifts;

        Redact(several, [Word, elsewhere]).MarkerShifts.Should().BeEquivalentTo(shifts);
    }

    private static (ImageRedactionCounts Counts, IReadOnlyDictionary<int, (double Dx, double Dy)> MarkerShifts) Redact(
        PdfDocument document, PdfRectangle[] areas)
    {
        var redaction = new PageAreaRedaction(document.GetPage(1), GlyphArea.Of(areas), areas)
        {
            Strategy = GlyphRemovalStrategy.AnyOverlap,
            Width = WidthPolicy.CloseGap,
        };
        return (redaction.Run(), redaction.MarkerShifts);
    }

    private static byte[] Page() => AttachmentRedactionTests.RawPdf(
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
        AttachmentRedactionTests.Stream("", "BT /F1 12 Tf 72 700 Td (Secretman) Tj 80 0 Td (Kept text) Tj ET"),
        "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");

    /// <summary>Two pages that draw the same form and the same picture.</summary>
    private static byte[] SharedFormAndPicture()
    {
        const string page = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 5 0 R " +
            "/Resources << /XObject << /Fx 6 0 R /Im 7 0 R >> >> >>";
        return AttachmentRedactionTests.RawPdf(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>",
            page,
            page,
            AttachmentRedactionTests.Stream("", "/Fx Do q 60 0 0 40 200 690 cm /Im Do Q"),
            AttachmentRedactionTests.Stream(
                "/Type /XObject /Subtype /Form /BBox [0 0 612 792] /Resources << /Font << /F1 8 0 R >> >>",
                "BT /F1 12 Tf 72 700 Td (Secretman) Tj ET"),
            AttachmentRedactionTests.Stream(
                "/Type /XObject /Subtype /Image /Width 4 /Height 4 /ColorSpace /DeviceGray /BitsPerComponent 8", "0123456789abcdef"),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
    }
}
