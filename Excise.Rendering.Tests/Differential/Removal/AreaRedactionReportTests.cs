using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Text.Segmentation;
using Excise.Rendering.Differential;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Differential.Removal;

/// <summary>
/// What an AREA redaction's report says it did, checked against an independent
/// renderer and the saved bytes.
/// <para>#2142: an image the area cuts is counted, and one removed whole (a
/// filter excise cannot re-encode, so the part outside the area goes too) is on
/// the report, its summary line and the ledger the GUI's dialog reads.</para>
/// <para>#2065: a tiling pattern, soft-mask group or Type3 glyph procedure that
/// draws text is reported as not scrubbed only when the area may reach where it
/// puts that text, edges included; one the area does not reach is not listed.</para>
/// </summary>
[Trait("Kind", "Oracle")]
public class AreaRedactionReportTests : IDisposable
{
    private const int Dpi = 72;
    private readonly List<string> _temp = new();

    // ── #2142 ───────────────────────────────────────────────────────────
    // A 96 pt page drawing a 1×1 image at 36–56 pt; the area cuts it at x = 48.

    private static readonly PdfRectangle ImageCut = new(0, 24, 48, 72);
    private static readonly PdfRectangle ImageRightOfCut = new(50, 38, 54, 54);

    [Theory]
    [InlineData("dct-colotransform-image.pdf")]
    [InlineData("jbig2-globals-image.pdf")]
    public void ImageRemovedWhole_IsOnTheReportItsSummaryAndTheLedger(string fixture)
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        var source = File.ReadAllBytes(Fixture(fixture));
        InkFractionIn(Render(source), ImageRightOfCut, 96).Should().BeGreaterThan(0.9, "fixture sanity: the image paints there");

        using var doc = PdfDocument.Open(source);
        var report = doc.Pages[0].RedactAreaWithReport(ImageCut, RedactionOptions.Default with { DrawBox = false });
        var saved = doc.SaveToBytes();

        // The independent renderer: the part of the image outside the area is gone too.
        InkFractionIn(Render(saved), ImageRightOfCut, 96).Should().BeLessThan(0.001);
        report.ImagesDroppedWhole.Should().Be(1, report.ToString());
        report.ImageRegionsRedacted.Should().Be(0);
        report.ToString().Should().Contain("1 whole image(s) removed");
        doc.RedactionLedger.ImagesDroppedWhole.Should().Be(1, "the GUI's redacted-copy dialog reads the ledger");
    }

    [Fact]
    public void ImageEditedInPlace_IsCounted()
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        var source = File.ReadAllBytes(Fixture("flate-predictor-png-image.pdf"));

        using var doc = PdfDocument.Open(source);
        var report = doc.Pages[0].RedactAreaWithReport(ImageCut, RedactionOptions.Default with { DrawBox = false });
        var saved = doc.SaveToBytes();

        InkFractionIn(Render(saved), ImageRightOfCut, 96).Should().BeGreaterThan(0.9, "the image is kept, edited in place");
        report.ImageRegionsRedacted.Should().Be(1, report.ToString());
        report.ImagesDroppedWhole.Should().Be(0);
        report.ToString().Should().NotContain("whole image");
        doc.RedactionLedger.ImagesDroppedWhole.Should().Be(0);
    }

    // ── #2065 ───────────────────────────────────────────────────────────
    // A 400 × 200 page; every carrier puts its text in Drawn.

    private static readonly PdfRectangle Drawn = new(20, 100, 320, 160);
    private static readonly PdfRectangle Inside = new(100, 110, 200, 150);
    private static readonly PdfRectangle Outside = new(20, 5, 120, 25);
    private static readonly PdfRectangle Straddling = new(0, 90, 40, 130);

    public static TheoryData<string, string, string> TextCarriers() => new()
    {
        { "tiling-pattern", "PATTERNSECRET", "tiling pattern" },
        { "smask-group", "SMASKSECRET", "soft-mask group" },
        { "type3-charproc", "TYPETHREESECRET", "Type3 glyph procedure" },
    };

    [Theory]
    [MemberData(nameof(TextCarriers))]
    public void CarrierTheAreaDoesNotReach_IsNotListed(string carrier, string term, string kind)
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        var source = Build(carrier, term);
        InkFractionIn(Render(source), Outside, 200).Should().BeLessThan(0.001, "fixture sanity: nothing paints there");

        var saved = RedactArea(source, Outside, out var report);

        SavedPdfLeakScanner.FindTerm(saved, term).Should().NotBeEmpty($"the {kind} is untouched, as before");
        report.Carriers.Should().NotContain(c => c.Carrier.StartsWith("text inside"), report.ToString());
        report.IsCleanSuccess.Should().BeTrue(report.ToString());
    }

    [Theory]
    [MemberData(nameof(TextCarriers))]
    public void CarrierInsideTheArea_IsStillListed(string carrier, string term, string kind)
        => AssertListed(carrier, term, kind, Inside);

    [Theory]
    [MemberData(nameof(TextCarriers))]
    public void CarrierStraddlingTheAreaEdge_IsStillListed(string carrier, string term, string kind)
        => AssertListed(carrier, term, kind, Straddling);

    /// <summary>
    /// A carrier met inside another carrier's probe has no page-space bound,
    /// and is reported for an area that does not reach its parent.
    /// </summary>
    [Fact]
    public void CarrierWithNoBound_IsListedForAnyArea()
    {
        var source = Build("pattern-in-smask", "NESTEDPATTERNSECRET");

        var saved = RedactArea(source, Outside, out var report);

        SavedPdfLeakScanner.FindTerm(saved, "NESTEDPATTERNSECRET").Should().NotBeEmpty();
        report.Carriers.Should().Contain(c => c.Carrier.Contains("tiling pattern") && c.RefusedReason != null,
            report.ToString());
    }

    /// <summary>
    /// A pattern set inside a <c>q … Q</c> paints nothing after the <c>Q</c>:
    /// text drawn later in another colour does not widen where it reaches.
    /// </summary>
    [Fact]
    public void PatternColourEndsWithItsGraphicsState()
    {
        var source = Build("tiling-pattern-then-text", "PATTERNSECRET");

        RedactArea(source, Outside, out var report);

        report.Carriers.Should().NotContain(c => c.Carrier.StartsWith("text inside"), report.ToString());
    }

    private void AssertListed(string carrier, string term, string kind, PdfRectangle area)
    {
        var source = Build(carrier, term);

        var saved = RedactArea(source, area, out var report);

        SavedPdfLeakScanner.FindTerm(saved, term).Should().NotBeEmpty($"the {kind} is kept in the saved file");
        report.IsCleanSuccess.Should().BeFalse(report.ToString());
        report.Carriers.Should().Contain(c => c.RefusedReason != null && c.Carrier.Contains(kind) &&
                                              c.RefusedReason.Contains("may lie in the redacted area"), report.ToString());
    }

    private static byte[] RedactArea(byte[] source, PdfRectangle area, out RedactionReport report)
    {
        using var doc = PdfDocument.Open(source);
        report = doc.Pages[0].RedactAreaWithReport(area, RedactionOptions.Default with { DrawBox = false });
        return doc.SaveToBytes();
    }

    // ── Fixtures ────────────────────────────────────────────────────────
    // 1 catalog, 2 pages, 3 page, 4 page content, 5 Helvetica, 6.. carrier.

    private static byte[] Build(string carrier, string term)
    {
        var cellText = $"BT /F1 24 Tf 10 20 Td ({term}) Tj ET";
        var pattern = Stream(
            "/Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 300 60] /XStep 300 /YStep 60 " +
            "/Matrix [1 0 0 1 20 100] /Resources << /Font << /F1 5 0 R >> >>", "0 g " + cellText);
        return carrier switch
        {
            "tiling-pattern" => Pdf("/Pattern cs /P1 scn 20 100 300 60 re f", "/Pattern << /P1 6 0 R >>", null, pattern),
            "tiling-pattern-then-text" => Pdf(
                "q /Pattern cs /P1 scn 20 100 300 60 re f Q BT /F1 12 Tf 20 10 Td (Other) Tj ET",
                "/Pattern << /P1 6 0 R >>", null, pattern),
            "smask-group" => Pdf(
                "q /GS1 gs 0 0 1 rg 20 100 300 60 re f Q",
                "/ExtGState << /GS1 << /Type /ExtGState /SMask << /Type /Mask /S /Luminosity /G 6 0 R >> >> >>", null,
                Stream("/Type /XObject /Subtype /Form /BBox [20 100 320 160] /Group << /S /Transparency /CS /DeviceGray >> " +
                       "/Resources << /Font << /F1 5 0 R >> >>",
                    $"1 g BT /F1 24 Tf 30 120 Td ({term}) Tj ET")),
            // The pattern is met only inside the mask group's probe, so its placement is not known.
            "pattern-in-smask" => Pdf(
                "q /GS1 gs 0 0 1 rg 20 100 300 60 re f Q",
                "/ExtGState << /GS1 << /Type /ExtGState /SMask << /Type /Mask /S /Luminosity /G 6 0 R >> >> >>", null,
                Stream("/Type /XObject /Subtype /Form /BBox [20 100 320 160] /Group << /S /Transparency /CS /DeviceGray >> " +
                       "/Resources << /Pattern << /P1 7 0 R >> >>",
                    "/Pattern cs /P1 scn 20 100 300 60 re f"),
                pattern),
            "type3-charproc" => Pdf(
                "BT /T3 1 Tf 20 100 Td (a) Tj ET", null, "/T3 6 0 R",
                "<< /Type /Font /Subtype /Type3 /FontBBox [0 0 300 60] /FontMatrix [1 0 0 1 0 0] /CharProcs << /a 7 0 R >> " +
                "/Encoding << /Type /Encoding /Differences [97 /a] >> /FirstChar 97 /LastChar 97 /Widths [300] " +
                "/Resources << /Font << /F1 5 0 R >> >> >>",
                Stream("", "300 0 0 0 300 60 d1 " + cellText)),
            _ => throw new ArgumentOutOfRangeException(nameof(carrier)),
        };
    }

    private static byte[] Pdf(string content, string? resources, string? extraFonts, params string[] extra)
    {
        var bodies = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 200] /Contents 4 0 R " +
            $"/Resources << /Font << /F1 5 0 R {extraFonts} >> {resources} >> >>",
            Stream("", content),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        };
        bodies.AddRange(extra);

        using var ms = new MemoryStream();
        void Write(string value)
        {
            var bytes = Encoding.Latin1.GetBytes(value);
            ms.Write(bytes, 0, bytes.Length);
        }

        Write("%PDF-1.7\n");
        var offsets = new long[bodies.Count + 1];
        for (var i = 0; i < bodies.Count; i++)
        {
            offsets[i + 1] = ms.Position;
            Write($"{i + 1} 0 obj\n{bodies[i]}\nendobj\n");
        }

        var xref = ms.Position;
        Write($"xref\n0 {bodies.Count + 1}\n0000000000 65535 f \n");
        for (var i = 1; i <= bodies.Count; i++)
            Write($"{offsets[i]:D10} 00000 n \n");
        Write($"trailer\n<< /Root 1 0 R /Size {bodies.Count + 1} >>\nstartxref\n{xref}\n%%EOF");
        return ms.ToArray();
    }

    private static string Stream(string dict, string content)
    {
        var bytes = Encoding.Latin1.GetBytes(content);
        return $"<< {dict} /Length {bytes.Length} >>\nstream\n{content}\nendstream";
    }

    private static string Fixture(string name) =>
        TestRepoLayout.FindFileInLocalCheckout("test-pdfs", "pdf20", name)
        ?? throw new FileNotFoundException(TestRepoLayout.AbsenceReason(name, $"test-pdfs/pdf20/{name}"));

    private SKBitmap Render(byte[] pdf)
    {
        var bmp = MutoolReferenceRenderer.RenderPage(WriteTemp(pdf), 1, Dpi);
        bmp.Should().NotBeNull();
        return bmp!;
    }

    private static double InkFractionIn(SKBitmap bmp, PdfRectangle box, double pageHeight)
    {
        try
        {
            const double scale = Dpi / 72.0;
            int x0 = Math.Max(0, (int)Math.Floor(box.Left * scale));
            int x1 = Math.Min(bmp.Width - 1, (int)Math.Ceiling(box.Right * scale) - 1);
            int y0 = Math.Max(0, (int)Math.Floor((pageHeight - box.Top) * scale));
            int y1 = Math.Min(bmp.Height - 1, (int)Math.Ceiling((pageHeight - box.Bottom) * scale) - 1);
            int ink = 0, total = 0;
            for (var y = y0; y <= y1; y++)
                for (var x = x0; x <= x1; x++)
                {
                    var p = bmp.GetPixel(x, y);
                    total++;
                    if (p.Red < 200 || p.Green < 200 || p.Blue < 200) ink++;
                }
            return total == 0 ? 0 : (double)ink / total;
        }
        finally
        {
            bmp.Dispose();
        }
    }

    private string WriteTemp(byte[] bytes)
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-area-report-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, bytes);
        _temp.Add(path);
        return path;
    }

    public void Dispose()
    {
        foreach (var path in _temp)
        {
            try { File.Delete(path); } catch { /* best effort */ }
        }
    }
}
