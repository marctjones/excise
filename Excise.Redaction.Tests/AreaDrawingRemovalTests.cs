using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Redaction;

/// <summary>
/// What an area redaction does with lines, shapes and shadings. The coordinates inside the area are looked for in the
/// saved file with <see cref="SavedPdfLeakScanner"/>, which doesn't use Excise's reader.
/// </summary>
public class AreaDrawingRemovalTests
{
    private static readonly PdfRectangle Area = new(100, 150, 250, 230);

    /// <summary>A triangle inside the area, by a number that appears nowhere else.</summary>
    private const string Triangle = "120 160 m 200 160 l 161.37 220 l h ";
    private const string Mark = "161.37";

    [Theory]
    [InlineData(Triangle + "f")]
    [InlineData(Triangle + "f*")]
    [InlineData(Triangle + "S")]
    [InlineData("120 160 m 200 160 l 161.37 220 l s")]
    [InlineData(Triangle + "B")]
    [InlineData("120 160 m 200 160 l 161.37 220 l b*")]
    [InlineData(Triangle + "n")]
    [InlineData("120 160 m 200 160 l 161.37 220 l")]                       // never painted
    [InlineData("120 160 m 130 170 161.37 200 200 160 c f")]
    [InlineData("120 160 161.37 40 re f")]
    [InlineData("100 150 m 250 150 l 161.37 230 l f")]                      // up to the area's edges
    [InlineData("q 0 1 -1 0 0 0 cm 160 -120 m 160 -200 l 220 -161.37 l h f Q")]
    [InlineData("q " + Triangle + "W n 0 0 400 400 re f Q")]                 // letters used as a clip
    [InlineData("120 160 m 200 160 l 161.37 220 l 300 300 l h f")]          // reaches out of the area
    public void ADrawingInTheArea_LeavesTheFile(string drawing)
    {
        var file = PdfOf(drawing);
        SavedPdfLeakScanner.FindTerm(file, Mark).Should().NotBeEmpty("guard: the drawing is in the input");
        using var document = PdfDocument.Open(file);

        document.GetPage(1).RedactAreaWithReport(Area, RedactionOptions.Default);

        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), Mark).Should().BeEmpty();
    }

    [Theory]
    // A background, a frame around the area and a line beside it say nothing about what is in it.
    [InlineData("0 0 400 400 re f", "0 0 400 400 re f")]
    [InlineData("50 100 300 200 re S", "50 100 300 200 re S")]
    [InlineData("50 240 m 350 240 l S", "50 240 m 350 240 l S")]
    [InlineData("50 230 m 350 230 l S", "50 230 m 350 230 l S")]
    // A side of a filled shape that runs straight through is the same line after a cut.
    [InlineData("50 190 300 200 re f", "50 190 300 200 re f")]
    // The clip of a line of text only says where the line ends.
    [InlineData("q 50 180 100 20 re W n 0 0 400 400 re f Q", "50 180 100 20 re")]
    public void ADrawingAroundTheArea_Stays(string drawing, string kept)
    {
        using var document = PdfDocument.Open(PdfOf(drawing));

        document.GetPage(1).RedactAreaWithReport(Area, RedactionOptions.Default);

        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), kept).Should().NotBeEmpty();
        document.RedactionLedger.DrawingsRemoved.Should().Be(0);
    }

    [Fact]
    public void ALineThroughTheArea_IsCutAtItsEdges()
    {
        using var document = PdfDocument.Open(PdfOf("50 190 m 350 190 l S"));

        var report = document.GetPage(1).RedactAreaWithReport(Area, RedactionOptions.Default with { DrawBox = false });

        Numbers(document).Should().Equal([50, 190, 100, 190, 250, 190, 350, 190], (a, b) => Math.Abs(a - b) < 0.01);
        report.Removals.Should().ContainSingle(r => r.Feature.Contains("shape")).Which.Count.Should().Be(1);
        document.RedactionLedger.DrawingsRemoved.Should().Be(1, "the window reads the ledger, not this report");
    }

    [Fact]
    public void AClosedOutlineOverTheEdge_KeepsWhatIsOutside()
    {
        using var document = PdfDocument.Open(PdfOf("200 170 100 40 re S"));

        document.GetPage(1).RedactAreaWithReport(Area, RedactionOptions.Default with { DrawBox = false });

        Numbers(document).Should().Equal([250, 170, 300, 170, 300, 210, 250, 210], (a, b) => Math.Abs(a - b) < 0.01);
    }

    [Theory]
    [InlineData("120 160 50 40 re f", 300, false)]
    [InlineData("60 160 100 40 re f", 300, true)]
    [InlineData("0 0 400 400 re f", 300, true)]
    [InlineData("0 0 400 400 re f", 20, null)]     // a hatching: the page shows the same beside the area
    [InlineData("300 300 50 50 re f", 300, null)]
    public void APatternThatPaintsAcrossTheEdge_IsReportedUnlessItsCellShowsElsewhere(string drawing, int cell, bool? reported)
    {
        using var document = PdfDocument.Open(PdfOf("/Pattern cs /P scn " + drawing, "/Pattern << /P 5 0 R >>",
            RawPdf.Stream("0 0 m 7.77 20 l S", "/PatternType 1 /PaintType 1 /TilingType 1 /Resources << >> " +
                $"/BBox [0 0 {cell} {cell}] /XStep {cell} /YStep {cell}")));

        var report = document.GetPage(1).RedactAreaWithReport(Area, RedactionOptions.Default);

        report.Carriers.Any(c => !c.Scrubbed && c.Carrier.StartsWith("pattern", StringComparison.Ordinal)).Should().Be(reported == true);
        document.RedactionLedger.DrawingRefusals.Any().Should().Be(reported == true);
        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), "7.77").Any().Should().Be(reported != false);
    }

    [Theory]
    [InlineData("q 110 155 130 70 re W n /S sh Q", 4, false)]
    [InlineData("/S sh", 4, true)]
    [InlineData("/S sh", 2, false)]
    public void AShading_GoesOrIsReportedUnlessItIsARamp(string drawing, int type, bool reported)
    {
        using var document = PdfDocument.Open(PdfOf(drawing, "/Shading << /S 5 0 R >>", type == 2
            ? "<< /ShadingType 2 /ColorSpace /DeviceGray /Coords [0 0 400 400] /Function << /FunctionType 2 /Domain [0 1] /C0 [0] /C1 [1] /N 1 >> >>"
            : RawPdf.Stream("SHAPEDATA!", "/ShadingType 4 /ColorSpace /DeviceGray /BitsPerCoordinate 8 /BitsPerComponent 8 /BitsPerFlag 8 /Decode [0 400 0 400 0 1]")));

        var report = document.GetPage(1).RedactAreaWithReport(Area, RedactionOptions.Default);

        report.Carriers.Any(c => !c.Scrubbed && c.Carrier.StartsWith("shading", StringComparison.Ordinal)).Should().Be(reported);
        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), "SHAPEDATA").Any().Should().Be(reported);
    }

    [Theory]
    [InlineData(Triangle + "f", true)]
    [InlineData("0 0 400 400 re f", false)]
    public void ASoftMaskWithADrawing_IsReported(string mask, bool reported)
    {
        using var document = PdfDocument.Open(PdfOf("/G gs 0 0 400 400 re f",
            "/ExtGState << /G << /SMask << /S /Luminosity /G 5 0 R >> >> >>",
            RawPdf.Stream("1 g " + mask, "/Type /XObject /Subtype /Form /BBox [0 0 400 400] /Group << /S /Transparency /CS /DeviceGray >>")));

        document.GetPage(1).RedactAreaWithReport(Area, RedactionOptions.Default);

        document.RedactionLedger.DrawingRefusals.Any(r => r.Carrier.StartsWith("soft mask", StringComparison.Ordinal))
            .Should().Be(reported);
    }

    [Theory]
    [InlineData(Triangle + "f", true)]
    [InlineData("0 0 400 400 re f", false)]
    public void ADrawingInASharedForm_IsReportedWhereTheFormStays(string drawing, bool reported)
    {
        const string page = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 400] /Contents 5 0 R /Resources << /XObject << /Fx 6 0 R >> >> >>";
        using var document = PdfDocument.Open(RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>", page, page,
            RawPdf.Stream("/Fx Do"), RawPdf.Stream(drawing, "/Type /XObject /Subtype /Form /BBox [0 0 400 400]")]));

        var report = document.GetPage(1).RedactAreaWithReport(Area, RedactionOptions.Default);

        report.Carriers.Any(c => c.Carrier.Contains("still drawn", StringComparison.Ordinal)).Should().Be(reported);
    }

    /// <summary>A word found by search, whose letters the page may draw as shapes under text that doesn't show.</summary>
    [Theory]
    [InlineData("105 201 m 125 201 l 116.37 208 l f", false)]
    [InlineData("105 201 m 125 201 l 116.37 208 l f 20 201 m 30 208 l 40 201 l f", false)]
    [InlineData("105 201 m 125 201 l 116.37 208 l h 20 201 m 30 208 l 300 201 l f", false)]   // one path for the sentence
    [InlineData("108 194 m 119 206 l 116.37 206 l f", false)]                  // hangs out of the word's box
    [InlineData("108 194 m 119 206 l 116.37 206 l h 110 195 m 112 196 l 111.37 195.5 l f", false)]
    [InlineData("20 196 m 390 196 l S 116.37 300 m 200 300 l S", true)]
    [InlineData("20 201.5 m 390 201.5 l S 116.37 300 m 200 300 l S", true)]    // struck through as a whole sentence
    [InlineData("20 197 370 9 re f 116.37 300 m 200 300 l S", true)]           // a highlight of it
    public void ASearchedWord_TakesItsDrawingsAlongAndNoOthers(string drawing, bool stays)
    {
        foreach (var options in new[] { RedactionOptions.ForProfile(RedactionProfile.Standard), RedactionOptions.ForProfile(RedactionProfile.Maximum) })
        {
            using var document = PdfDocument.Open(PdfOf(drawing + " BT 3 Tr /F1 12 Tf 60 200 Td (Buyer Quigley signs) Tj ET",
                "/Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >>"));

            var report = document.RedactText("Quigley", options);

            var saved = document.SaveToBytes();
            SavedPdfLeakScanner.FindTerm(saved, "116.37").Any().Should().Be(stays);
            SavedPdfLeakScanner.FindTerm(saved, "111.37").Should().BeEmpty("the hole in a letter goes with it");
            report.Removals.Any(r => r.Feature.Contains("shape")).Should().Be(!stays);
            if (stays) Numbers(document)[0].Should().Be(20, "the line of the whole sentence isn't cut");
        }
    }

    [Fact]
    public void APatternUnderASearchedWord_IsReported()
    {
        using var document = PdfDocument.Open(PdfOf(
            "/Pattern cs /P scn 0 0 400 400 re f 0 g BT /F1 12 Tf 60 200 Td (Buyer Quigley signs, says Quigley) Tj ET",
            "/Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >> /Pattern << /P 5 0 R >>",
            RawPdf.Stream("0 0 m 7.77 20 l S", "/PatternType 1 /PaintType 1 /TilingType 1 /Resources << >> /BBox [0 0 300 300] /XStep 300 /YStep 300")));

        var report = document.RedactText("Quigley", RedactionOptions.Default);

        report.Carriers.Should().ContainSingle(c => !c.Scrubbed && c.Carrier.StartsWith("pattern", StringComparison.Ordinal));
        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), "7.77").Should().NotBeEmpty();
    }

    private static List<double> Numbers(PdfDocument document) =>
        document.GetPage(1).GetContentStream().Operators.Where(op => op.Name is "m" or "l" or "c" or "re")
            .SelectMany(op => Enumerable.Range(0, op.Operands.Count).Select(op.GetNumber)).ToList();

    private static byte[] PdfOf(string content, string resources = "", params string[] objects) => RawPdf.FromObjects([
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 400] /Contents 4 0 R /Resources << {resources} >> >>",
        RawPdf.Stream(content),
        .. objects]);
}
