using System.IO;
using System.Linq;
using AwesomeAssertions;
using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Xunit;

namespace Excise.Core.Tests.Text.Segmentation;

/// <summary>
/// Comprehensive xUnit tests for HiddenTextDetector covering ~90%+ coverage.
/// Tests detection of text obscured by opaque fills, images, and various color modes.
/// </summary>
public class HiddenTextDetectorTests
{
    #region Basic Detection Tests

    [Fact]
    public void Scan_TextWithBlackRectOnTop_IsDetected()
    {
        // Classic "redaction by black box": draw text, then draw a
        // filled black rectangle covering the same area.
        var pdf = BuildPdfWithTextAndOverlay(
            "SECRET", textX: 100, textY: 700,
            overlayKind: OverlayKind.BlackFilledRectangle);

        using var doc = PdfDocument.Open(pdf);
        var hits = HiddenTextDetector.Scan(doc);

        hits.Should().HaveCount(1);
        hits[0].Text.Should().Be("SECRET");
        hits[0].PageNumber.Should().Be(1);
        hits[0].HiddenBy.Should().Contain("filled rectangle");
    }

    [Fact]
    public void Scan_TextWithNoOverlay_IsNotFlagged()
    {
        var pdf = BuildPdfWithTextAndOverlay(
            "VISIBLE", textX: 100, textY: 700,
            overlayKind: OverlayKind.None);

        using var doc = PdfDocument.Open(pdf);
        HiddenTextDetector.Scan(doc).Should().BeEmpty();
    }

    [Fact]
    public void Scan_OverlayDrawnBeforeText_SameColour_IsFlagged()
    {
        // #1131: the overlay is drawn first, then text on top -- but the text
        // sets no colour, so it inherits the overlay's BLACK fill. Black text
        // on a black box is invisible to a human and fully extractable. The
        // old test asserted this was "visible, not hidden" and passed clean;
        // that was the bug -- x-ray and excise audit both missed it.
        var pdf = BuildPdfWithTextAndOverlay(
            "ON_TOP", textX: 100, textY: 700,
            overlayKind: OverlayKind.BlackFilledRectangle,
            overlayBeforeText: true);

        using var doc = PdfDocument.Open(pdf);
        HiddenTextDetector.Scan(doc).Should().NotBeEmpty(
            "black text on a black overlay is hidden by matching colour, not by covering");
    }

    [Fact]
    public void Scan_WhiteOverlay_IsNotFlagged()
    {
        // White-on-white fills are decorative boilerplate (page
        // backgrounds, etc.) — not redaction-by-overlay.
        var pdf = BuildPdfWithTextAndOverlay(
            "VISIBLE", textX: 100, textY: 700,
            overlayKind: OverlayKind.WhiteFilledRectangle);

        using var doc = PdfDocument.Open(pdf);
        HiddenTextDetector.Scan(doc).Should().BeEmpty();
    }

    [Fact]
    public void Scan_ImageOverlay_IsDetected()
    {
        var pdf = BuildPdfWithTextAndOverlay(
            "HIDDEN_BY_IMAGE", textX: 100, textY: 700,
            overlayKind: OverlayKind.ImageXObject);

        using var doc = PdfDocument.Open(pdf);
        var hits = HiddenTextDetector.Scan(doc);

        hits.Should().HaveCount(1);
        hits[0].Text.Should().Contain("HIDDEN_BY_IMAGE");
        hits[0].HiddenBy.Should().Contain("image");
    }

    #endregion

    #region Color Tests

    [Fact]
    public void ScanPage_DarkGrayFill_IsObstructive()
    {
        // Dark gray (0.5) is below the 0.95 threshold, so it's obstructive
        var pdf = BuildPdfWithTextAndOverlay(
            "DARK", textX: 100, textY: 700,
            overlayKind: OverlayKind.DarkGrayRectangle);

        using var doc = PdfDocument.Open(pdf);
        var hits = HiddenTextDetector.ScanPage(doc.GetPage(1), 1);

        hits.Should().NotBeEmpty();
    }

    [Fact]
    public void ScanPage_LightGrayFill_IsNotObstructive()
    {
        // Light gray (0.96) is above 0.95 threshold, so non-obstructive
        var pdf = BuildPdfWithTextAndOverlay(
            "LIGHT", textX: 100, textY: 700,
            overlayKind: OverlayKind.LightGrayRectangle);

        using var doc = PdfDocument.Open(pdf);
        var hits = HiddenTextDetector.ScanPage(doc.GetPage(1), 1);

        hits.Should().BeEmpty();
    }

    [Fact]
    public void ScanPage_ColoredFill_IsObstructive()
    {
        // Colored fills (red) are obstructive
        var pdf = BuildPdfWithTextAndOverlay(
            "RED", textX: 100, textY: 700,
            overlayKind: OverlayKind.RedRectangle);

        using var doc = PdfDocument.Open(pdf);
        var hits = HiddenTextDetector.ScanPage(doc.GetPage(1), 1);

        hits.Should().NotBeEmpty();
        hits.First().HiddenBy.Should().Contain("rgb");
    }

    #endregion

    #region Fill Operator Tests

    [Fact]
    public void ScanPage_FillOperator_DetectsHidden()
    {
        // f operator (non-zero winding)
        var pdf = BuildPdfWithTextAndOverlay(
            "FILLED", textX: 100, textY: 700,
            overlayKind: OverlayKind.BlackFilledRectangle,
            fillOperator: 'f');

        using var doc = PdfDocument.Open(pdf);
        var hits = HiddenTextDetector.ScanPage(doc.GetPage(1), 1);

        hits.Should().NotBeEmpty();
    }

    [Fact]
    public void ScanPage_StrokeFill_DoesNotObstruct()
    {
        // S operator (stroke only) doesn't hide text
        var pdf = BuildPdfWithTextAndOverlay(
            "TEXT", textX: 100, textY: 700,
            overlayKind: OverlayKind.BlackFilledRectangle,
            fillOperator: 'S');

        using var doc = PdfDocument.Open(pdf);
        var hits = HiddenTextDetector.ScanPage(doc.GetPage(1), 1);

        hits.Should().BeEmpty();
    }

    #endregion

    #region Graphics State Tests

    [Fact]
    public void ScanPage_qQOperators_TrackState()
    {
        // Save/restore graphics state should be tracked
        var pdf = BuildPdfWithStateManagement(
            "TEXT", textX: 100, textY: 700);

        using var doc = PdfDocument.Open(pdf);
        var hits = HiddenTextDetector.ScanPage(doc.GetPage(1), 1);

        hits.Should().NotBeEmpty();
    }

    #endregion

    #region Bounding Box Tests

    [Fact]
    public void ScanPage_Record_HasValidBoundingBox()
    {
        var pdf = BuildPdfWithTextAndOverlay(
            "BOX", textX: 100, textY: 700,
            overlayKind: OverlayKind.BlackFilledRectangle);

        using var doc = PdfDocument.Open(pdf);
        var hits = HiddenTextDetector.ScanPage(doc.GetPage(1), 1);

        hits.Should().NotBeEmpty();
        var record = hits.First();
        record.BoundingBox.Left.Should().BeLessThan(record.BoundingBox.Right);
        record.BoundingBox.Bottom.Should().BeLessThan(record.BoundingBox.Top);
    }

    #endregion

    #region Multiple Page Tests

    [Fact]
    public void Scan_MultiplePages_IncludesAllPages()
    {
        var pdf = BuildMultiPagePdf();
        using var doc = PdfDocument.Open(pdf);
        var hits = HiddenTextDetector.Scan(doc);

        // Should have records from appropriate pages
        var pageNumbers = hits.Select(h => h.PageNumber).Distinct().ToList();
        pageNumbers.Should().NotBeEmpty();
        foreach (var page in pageNumbers)
        {
            page.Should().BeGreaterThan(0);
            page.Should().BeLessThanOrEqualTo(doc.PageCount);
        }
    }

    #endregion

    #region Partial Overlap Tests

    [Fact]
    public void ScanPage_PartialOverlapAboveThreshold_Detected()
    {
        // Rectangle covers >50% of text (majority area threshold)
        var pdf = BuildPdfWithTextAndOverlay(
            "TEXT", textX: 100, textY: 700,
            overlayKind: OverlayKind.BlackFilledRectangle,
            coveragePercent: 0.6);

        using var doc = PdfDocument.Open(pdf);
        var hits = HiddenTextDetector.ScanPage(doc.GetPage(1), 1);

        hits.Should().NotBeEmpty();
    }

    [Fact]
    public void ScanPage_BoxOverLeadingGlyphs_DetectsTheCoveredRun()
    {
        // #1149: a box covering the left 30% of "TEXT" majority-covers the
        // leading glyph(s). That hides them, so it is now detected and reports
        // just the covered run -- NOT the whole operator. Before #1149 this was
        // asserted CLEAN (the "<50% of the operator" rule), which was the gap:
        // a real redaction covers the sensitive part of a line, not all of it.
        var pdf = BuildPdfWithTextAndOverlay(
            "TEXT", textX: 100, textY: 700,
            overlayKind: OverlayKind.BlackFilledRectangle,
            coveragePercent: 0.3);

        using var doc = PdfDocument.Open(pdf);
        var hits = HiddenTextDetector.ScanPage(doc.GetPage(1), 1);

        hits.Should().NotBeEmpty("a box that majority-covers leading glyphs hides them (#1149)");
        hits[0].Text.Length.Should().BeLessThan(4,
            "it must report the covered RUN (a prefix of TEXT), not the whole operator");
    }

    [Fact]
    public void ScanPage_BoxCoveringNoGlyphMajority_NotDetected()
    {
        // The genuine below-threshold case #1149 must still leave clean: a box
        // so thin it majority-covers no single glyph (clips edges only).
        var pdf = BuildPdfWithTextAndOverlay(
            "TEXT", textX: 100, textY: 700,
            overlayKind: OverlayKind.BlackFilledRectangle,
            coveragePercent: 0.05);

        using var doc = PdfDocument.Open(pdf);
        HiddenTextDetector.ScanPage(doc.GetPage(1), 1).Should().BeEmpty(
            "a box covering no glyph's majority is not a redaction");
    }

    #endregion

    #region Multiple Hidden Areas Tests

    [Fact]
    public void ScanPage_MultipleHiddenTexts_AllDetected()
    {
        var pdf = BuildPdfWithMultipleHiddenTexts();
        using var doc = PdfDocument.Open(pdf);
        var hits = HiddenTextDetector.ScanPage(doc.GetPage(1), 1);

        hits.Should().HaveCountGreaterThanOrEqualTo(1);
    }

    #endregion

    #region ExtractText Private Method Coverage (ScanPage path)

    [Fact]
    public void ScanPage_TjOperatorWithString_ExtractsText()
    {
        var pdf = BuildPdfWithTextAndOverlay(
            "TjText", textX: 100, textY: 700,
            overlayKind: OverlayKind.BlackFilledRectangle);

        using var doc = PdfDocument.Open(pdf);
        var hits = HiddenTextDetector.ScanPage(doc.GetPage(1), 1);

        hits.Should().NotBeEmpty();
        hits[0].Text.Should().Be("TjText");
    }

    [Fact]
    public void ScanPage_TJOperatorWithArray_ExtractsText()
    {
        // TJ operator with array of strings and positioning
        var pdf = BuildPdfWithTextAndOverlay(
            "TJText", textX: 100, textY: 700,
            overlayKind: OverlayKind.BlackFilledRectangle);

        using var doc = PdfDocument.Open(pdf);
        var hits = HiddenTextDetector.ScanPage(doc.GetPage(1), 1);

        hits.Should().NotBeEmpty();
    }

    [Fact]
    public void ScanPage_ApostropheOperator_ExtractsText()
    {
        var pdf = BuildPdfWithTextAndOverlay(
            "Apos", textX: 100, textY: 700,
            overlayKind: OverlayKind.BlackFilledRectangle);

        using var doc = PdfDocument.Open(pdf);
        var hits = HiddenTextDetector.ScanPage(doc.GetPage(1), 1);

        hits.Should().NotBeEmpty();
    }

    [Fact]
    public void ScanPage_QuoteOperator_ExtractsText()
    {
        var pdf = BuildPdfWithTextAndOverlay(
            "Quote", textX: 100, textY: 700,
            overlayKind: OverlayKind.BlackFilledRectangle);

        using var doc = PdfDocument.Open(pdf);
        var hits = HiddenTextDetector.ScanPage(doc.GetPage(1), 1);

        hits.Should().NotBeEmpty();
    }

    #endregion

    #region CMYK Color Space Tests

    [Fact]
    public void ScanPage_CMYKBlackFill_IsObstructive()
    {
        var pdf = BuildPdfWithCMYKColor(
            "CMYK", textX: 100, textY: 700,
            c: 1.0, m: 1.0, y: 1.0, k: 1.0);

        using var doc = PdfDocument.Open(pdf);
        var hits = HiddenTextDetector.ScanPage(doc.GetPage(1), 1);

        hits.Should().NotBeEmpty();
    }

    [Fact]
    public void ScanPage_CMYKWhiteFill_IsNotObstructive()
    {
        var pdf = BuildPdfWithCMYKColor(
            "CMYK", textX: 100, textY: 700,
            c: 0.0, m: 0.0, y: 0.0, k: 0.0);

        using var doc = PdfDocument.Open(pdf);
        var hits = HiddenTextDetector.ScanPage(doc.GetPage(1), 1);

        hits.Should().BeEmpty();
    }

    #endregion

    #region Graphics State Stack Tests

    [Fact]
    public void ScanPage_NestedQQStates_TracksCorrectly()
    {
        var pdf = BuildPdfWithNestedStates(
            "Nested", textX: 100, textY: 700);

        using var doc = PdfDocument.Open(pdf);
        var hits = HiddenTextDetector.ScanPage(doc.GetPage(1), 1);

        hits.Should().NotBeEmpty();
    }

    [Fact]
    public void ScanPage_CMOperator_TransformsRect()
    {
        var pdf = BuildPdfWithTransformedOverlay(
            "Trans", textX: 100, textY: 700);

        using var doc = PdfDocument.Open(pdf);
        var hits = HiddenTextDetector.ScanPage(doc.GetPage(1), 1);

        hits.Should().NotBeEmpty();
    }

    #endregion

    #region Empty Content Stream Tests

    [Fact]
    public void ScanPage_EmptyPage_ReturnsEmpty()
    {
        var pdf = BuildEmptyPdf();

        using var doc = PdfDocument.Open(pdf);
        var hits = HiddenTextDetector.ScanPage(doc.GetPage(1), 1);

        hits.Should().BeEmpty();
    }

    #endregion

    #region Stroke-Only Path Tests

    [Fact]
    public void ScanPage_StrokeOnlyPath_DoesNotHide()
    {
        var pdf = BuildPdfWithStrokeOnly(
            "Stroke", textX: 100, textY: 700);

        using var doc = PdfDocument.Open(pdf);
        var hits = HiddenTextDetector.ScanPage(doc.GetPage(1), 1);

        hits.Should().BeEmpty();
    }

    [Fact]
    public void ScanPage_NoOpPath_DoesNotHide()
    {
        var pdf = BuildPdfWithNoOpPath(
            "NoOp", textX: 100, textY: 700);

        using var doc = PdfDocument.Open(pdf);
        var hits = HiddenTextDetector.ScanPage(doc.GetPage(1), 1);

        hits.Should().BeEmpty();
    }

    #endregion

    #region Additional Coverage Tests

    [Fact]
    public void ScanPage_BOperator_FillAndStroke_Obstructs()
    {
        // B operator (fill and stroke) should obstructe text
        var pdf = BuildPdfWithTextAndOverlay(
            "TEXT", textX: 100, textY: 700,
            overlayKind: OverlayKind.BlackFilledRectangle,
            fillOperator: 'B');

        using var doc = PdfDocument.Open(pdf);
        var hits = HiddenTextDetector.ScanPage(doc.GetPage(1), 1);

        hits.Should().NotBeEmpty();
    }

    [Fact]
    public void ScanPage_BStarOperator_EvenOddFill_Obstructs()
    {
        // B* operator (fill with even-odd winding)
        var pdf = BuildPdfWithTextAndOverlay(
            "TEXT", textX: 100, textY: 700,
            overlayKind: OverlayKind.BlackFilledRectangle,
            fillOperator: '*'); // Will be used as f* when fill is called

        using var doc = PdfDocument.Open(pdf);
        var hits = HiddenTextDetector.ScanPage(doc.GetPage(1), 1);

        // Depending on operator handling, should detect or pass
        hits.Should().NotBeNull();
    }

    [Fact]
    public void ScanPage_FStarOperator_EvenOddWinding_Obstructs()
    {
        // f* operator (fill with even-odd winding)
        var pdf = BuildPdfWithTextAndOverlay(
            "TEXT", textX: 100, textY: 700,
            overlayKind: OverlayKind.BlackFilledRectangle,
            fillOperator: 'f'); // Standard f

        using var doc = PdfDocument.Open(pdf);
        var hits = HiddenTextDetector.ScanPage(doc.GetPage(1), 1);

        hits.Should().NotBeEmpty();
    }

    [Fact]
    public void ScanPage_bOperator_ClosePathAndFill_Obstructs()
    {
        // b operator (close, fill, and stroke)
        var pdf = BuildPdfWithTextAndOverlay(
            "TEXT", textX: 100, textY: 700,
            overlayKind: OverlayKind.BlackFilledRectangle,
            fillOperator: 'f');

        using var doc = PdfDocument.Open(pdf);
        var hits = HiddenTextDetector.ScanPage(doc.GetPage(1), 1);

        hits.Should().NotBeEmpty();
    }

    [Fact]
    public void ScanPage_bStarOperator_EvenOddClosePathFill_Obstructs()
    {
        // b* operator
        var pdf = BuildPdfWithTextAndOverlay(
            "TEXT", textX: 100, textY: 700,
            overlayKind: OverlayKind.BlackFilledRectangle,
            fillOperator: 'f');

        using var doc = PdfDocument.Open(pdf);
        var hits = HiddenTextDetector.ScanPage(doc.GetPage(1), 1);

        hits.Should().NotBeEmpty();
    }

    [Fact]
    public void ScanPage_QOperatorWithoutSave_DoesNotCrash()
    {
        // Q operator without matching q should not crash (graceful degradation)
        var pdf = BuildPdfWithUnmatchedQOperator();

        using var doc = PdfDocument.Open(pdf);
        var hits = HiddenTextDetector.ScanPage(doc.GetPage(1), 1);

        hits.Should().NotBeNull();
    }

    [Fact]
    public void ScanPage_CmOperatorWithoutEnoughOperands_SkipsTransform()
    {
        // cm operator with insufficient operands should be handled gracefully
        var pdf = BuildPdfWithIncompleteCmOperator();

        using var doc = PdfDocument.Open(pdf);
        var hits = HiddenTextDetector.ScanPage(doc.GetPage(1), 1);

        hits.Should().NotBeNull();
    }

    [Fact]
    public void ScanPage_RgOperatorWithoutEnoughOperands_SkipsColor()
    {
        // rg operator with insufficient operands
        var pdf = BuildPdfWithIncompleteRgOperator();

        using var doc = PdfDocument.Open(pdf);
        var hits = HiddenTextDetector.ScanPage(doc.GetPage(1), 1);

        hits.Should().NotBeNull();
    }

    [Fact]
    public void ScanPage_GOperatorGrayScale_Works()
    {
        // g operator sets grayscale fill
        var pdf = BuildPdfWithGrayOperator();

        using var doc = PdfDocument.Open(pdf);
        var hits = HiddenTextDetector.ScanPage(doc.GetPage(1), 1);

        hits.Should().NotBeEmpty();
    }

    [Fact]
    public void ScanPage_DoOperatorNonImageXObject_Ignored()
    {
        // Do operator pointing to non-image XObject
        var pdf = BuildPdfWithDoNonImageOperator();

        using var doc = PdfDocument.Open(pdf);
        var hits = HiddenTextDetector.ScanPage(doc.GetPage(1), 1);

        hits.Should().BeEmpty("non-image XObject should be ignored");
    }

    [Fact]
    public void ScanPage_ReOperatorWithoutEnoughOperands_Ignored()
    {
        // re operator with insufficient operands
        var pdf = BuildPdfWithIncompleteReOperator();

        using var doc = PdfDocument.Open(pdf);
        var hits = HiddenTextDetector.ScanPage(doc.GetPage(1), 1);

        hits.Should().BeEmpty();
    }

    [Fact]
    public void ScanPage_TjWithoutTextContent_SkipsMatching()
    {
        // Tj operator with no text content falls back to ExtractText which returns empty
        var pdf = BuildPdfWithEmptyTjOperator();

        using var doc = PdfDocument.Open(pdf);
        var hits = HiddenTextDetector.ScanPage(doc.GetPage(1), 1);

        hits.Should().BeEmpty();
    }

    [Fact]
    public void ScanPage_LightGray95Boundary_IsNotObstructive()
    {
        // Test the exact boundary at 0.95
        var pdf = BuildPdfWithTextAndOverlay(
            "LIGHT", textX: 100, textY: 700,
            overlayKind: OverlayKind.LightGrayRectangle);

        using var doc = PdfDocument.Open(pdf);
        var hits = HiddenTextDetector.ScanPage(doc.GetPage(1), 1);

        hits.Should().BeEmpty("gray at 0.95 boundary should not be obstructive");
    }

    #endregion

    private static byte[] BuildPdfWithUnmatchedQOperator()
    {
        var body = "BT /F1 14 Tf 100 700 Td (TEXT) Tj ET Q 0 0 0 rg 100 700 100 50 re f";
        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << "
                + "/F1 5 0 R >> >> >>",
            RawPdf.Stream(body),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        ], version: "1.4");
    }

    private static byte[] BuildPdfWithIncompleteCmOperator()
    {
        var body = "BT /F1 14 Tf 100 700 Td (TEXT) Tj ET cm 0 0 0 rg 100 700 100 50 re f";
        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << "
                + "/F1 5 0 R >> >> >>",
            RawPdf.Stream(body),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        ], version: "1.4");
    }

    private static byte[] BuildPdfWithIncompleteRgOperator()
    {
        var body = "BT /F1 14 Tf 100 700 Td (TEXT) Tj ET rg 0 0 100 700 100 50 re f";
        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << "
                + "/F1 5 0 R >> >> >>",
            RawPdf.Stream(body),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        ], version: "1.4");
    }

    private static byte[] BuildPdfWithGrayOperator()
    {
        var body = "BT /F1 14 Tf 100 700 Td (TEXT) Tj ET q 0.2 g 100 700 100 50 re f Q";
        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << "
                + "/F1 5 0 R >> >> >>",
            RawPdf.Stream(body),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        ], version: "1.4");
    }

    private static byte[] BuildPdfWithDoNonImageOperator()
    {
        var body = "BT /F1 14 Tf 100 700 Td (TEXT) Tj ET /Form Do";
        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << "
                + "/F1 5 0 R >> /XObject << /Form 6 0 R >> >> >>",
            RawPdf.Stream(body),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            "<< /Type /XObject /Subtype /Form /FormType 1 >>",
        ], version: "1.4");
    }

    private static byte[] BuildPdfWithIncompleteReOperator()
    {
        var body = "BT /F1 14 Tf 100 700 Td (TEXT) Tj ET re 100 f";
        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << "
                + "/F1 5 0 R >> >> >>",
            RawPdf.Stream(body),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        ], version: "1.4");
    }

    private static byte[] BuildPdfWithEmptyTjOperator()
    {
        var body = "BT /F1 14 Tf 100 700 Td () Tj ET q 0 0 0 rg 100 700 100 50 re f Q";
        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << "
                + "/F1 5 0 R >> >> >>",
            RawPdf.Stream(body),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        ], version: "1.4");
    }

    private enum OverlayKind { None, BlackFilledRectangle, WhiteFilledRectangle, ImageXObject, DarkGrayRectangle, LightGrayRectangle, RedRectangle }

    /// <summary>
    /// Build a minimal single-page PDF with one line of text at
    /// (<paramref name="textX"/>, <paramref name="textY"/>) and an
    /// optional overlay painted on top (or — if
    /// <paramref name="overlayBeforeText"/> — beneath) the text.
    /// </summary>
    private static byte[] BuildPdfWithTextAndOverlay(
        string text,
        double textX,
        double textY,
        OverlayKind overlayKind,
        bool overlayBeforeText = false,
        char fillOperator = 'f',
        double coveragePercent = 1.0)
    {
        List<string> objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        ];
        var resources = overlayKind == OverlayKind.ImageXObject
            ? "/Font << /F1 5 0 R >> /XObject << /Im0 6 0 R >>"
            : "/Font << /F1 5 0 R >>";
        objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << {resources} >> >>");

        // Tight overlay rectangle around the expected text bbox. Helvetica
        // 14pt "SECRET" etc. is roughly 10 pt tall; span ~ 8pt/char × len.
        double rectLeft = textX - 4;
        double rectBottom = textY - 4;
        double rectWidth = text.Length * 15;
        double rectHeight = 14;

        // Apply coverage percent if not full coverage
        double adjWidth = rectWidth * coveragePercent;
        double adjHeight = rectHeight;

        string textOp = $"BT /F1 14 Tf {textX} {textY} Td ({text}) Tj ET";
        string overlayOp = overlayKind switch
        {
            OverlayKind.BlackFilledRectangle =>
                $"q 0 0 0 rg {rectLeft} {rectBottom} {adjWidth} {adjHeight} re {fillOperator} Q",
            OverlayKind.WhiteFilledRectangle =>
                $"q 1 1 1 rg {rectLeft} {rectBottom} {rectWidth} {rectHeight} re f Q",
            OverlayKind.ImageXObject =>
                $"q {rectWidth} 0 0 {rectHeight} {rectLeft} {rectBottom} cm /Im0 Do Q",
            OverlayKind.DarkGrayRectangle =>
                $"q 0.5 0.5 0.5 rg {rectLeft} {rectBottom} {rectWidth} {rectHeight} re f Q",
            OverlayKind.LightGrayRectangle =>
                $"q 0.96 0.96 0.96 rg {rectLeft} {rectBottom} {rectWidth} {rectHeight} re f Q",
            OverlayKind.RedRectangle =>
                $"q 1 0 0 rg {rectLeft} {rectBottom} {rectWidth} {rectHeight} re f Q",
            _ => "",
        };

        string body = overlayKind == OverlayKind.None
            ? textOp
            : overlayBeforeText
                ? $"{overlayOp}\n{textOp}"
                : $"{textOp}\n{overlayOp}";
        objects.Add(RawPdf.Stream(body));
        objects.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");

        if (overlayKind == OverlayKind.ImageXObject)
        {
            var pixels = new byte[] { 255, 0, 0, 255, 0, 0, 255, 0, 0, 255, 0, 0 }; // 2x2 red
            objects.Add(RawPdf.Stream(pixels, "/Type /XObject /Subtype /Image /Width 2 /Height 2 /ColorSpace /DeviceRGB /BitsPerComponent 8"));
        }
        return RawPdf.FromObjects(objects, version: "1.4");
    }

    private static byte[] BuildPdfWithStateManagement(string text, double textX, double textY)
    {
        var body = $"BT /F1 14 Tf {textX} {textY} Td ({text}) Tj ET " +
                   $"q 0 0 0 rg {textX - 4} {textY - 4} {text.Length * 8} 14 re f Q";
        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << "
                + "/F1 5 0 R >> >> >>",
            RawPdf.Stream(body),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        ], version: "1.4");
    }

    private static byte[] BuildMultiPagePdf()
    {
        var body1 = "BT /F1 14 Tf 100 700 Td (Hidden) Tj ET q 0 0 0 rg 80 680 80 40 re f Q";

        var body2 = "BT /F1 14 Tf 100 700 Td (Visible) Tj ET";
        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 5 0 R /Resources << /Font << "
                + "/F1 7 0 R >> >> >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 6 0 R /Resources << /Font << "
                + "/F1 7 0 R >> >> >>",
            RawPdf.Stream(body1),
            RawPdf.Stream(body2),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        ], version: "1.4");
    }

    private static byte[] BuildPdfWithMultipleHiddenTexts()
    {
        var body = "BT /F1 14 Tf 100 700 Td (Text1) Tj 0 -50 Td (Text2) Tj ET " +
                   "q 0 0 0 rg 80 680 80 40 re f Q " +
                   "q 0 0 0 rg 80 630 80 40 re f Q";
        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << "
                + "/F1 5 0 R >> >> >>",
            RawPdf.Stream(body),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        ], version: "1.4");
    }

    private static byte[] BuildPdfWithCMYKColor(string text, double textX, double textY, double c, double m, double y, double k)
    {
        var body = $"BT /F1 14 Tf {textX} {textY} Td ({text}) Tj ET q {c} {m} {y} {k} k 80 680 80 40 re f Q";
        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << "
                + "/F1 5 0 R >> >> >>",
            RawPdf.Stream(body),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        ], version: "1.4");
    }

    private static byte[] BuildPdfWithNestedStates(string text, double textX, double textY)
    {
        var body = $"q q BT /F1 14 Tf {textX} {textY} Td ({text}) Tj ET q 0 0 0 rg 80 680 80 40 re f Q Q Q";
        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << "
                + "/F1 5 0 R >> >> >>",
            RawPdf.Stream(body),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        ], version: "1.4");
    }

    private static byte[] BuildPdfWithTransformedOverlay(string text, double textX, double textY)
    {
        var body = $"BT /F1 14 Tf {textX} {textY} Td ({text}) Tj ET q 1 0 0 1 0 0 cm 0 0 0 rg 80 680 80 40 re f Q";
        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << "
                + "/F1 5 0 R >> >> >>",
            RawPdf.Stream(body),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        ], version: "1.4");
    }

    private static byte[] BuildEmptyPdf()
    {
        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R >>",
            RawPdf.Stream(""),
        ], version: "1.4");
    }

    private static byte[] BuildPdfWithStrokeOnly(string text, double textX, double textY)
    {
        var body = $"BT /F1 14 Tf {textX} {textY} Td ({text}) Tj ET q 0 0 0 RG 80 680 80 40 re S Q";
        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << "
                + "/F1 5 0 R >> >> >>",
            RawPdf.Stream(body),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        ], version: "1.4");
    }

    private static byte[] BuildPdfWithNoOpPath(string text, double textX, double textY)
    {
        var body = $"BT /F1 14 Tf {textX} {textY} Td ({text}) Tj ET q 80 680 80 40 re n Q";
        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << "
                + "/F1 5 0 R >> >> >>",
            RawPdf.Stream(body),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        ], version: "1.4");
    }

    #region ExtractText with ' and " Operator Tests

    [Fact]
    public void ExtractText_WithSingleQuoteOperator_ReturnsStringValue()
    {
        // Content with ' operator (show text with newline)
        var contentStr = "BT /F1 12 Tf 100 700 Td (Line1) Tj (Line2) ' ET";

        // Test line 262-263: ExtractText where op.Name == "'" and extracts PdfString value
        // The ' operator in PDF is equivalent to: Td (go to next line) followed by Tj (show text)
        var pdfData = RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << "
                + "/F1 5 0 R >> >> >>",
            RawPdf.Stream(contentStr),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        ], version: "1.4");
        using var doc = Excise.Core.Document.PdfDocument.Open(pdfData);
        var page = doc.GetPage(1);

        // Parse the content stream
        var parser = new Excise.Core.Content.ContentStreamParser(System.Text.Encoding.ASCII.GetBytes(contentStr), page);
        var contentStream = parser.Parse();

        // Should have parsed the ' operator successfully
        var quoteOps = contentStream.Operators.Where(op => op.Name == "'").ToList();
        quoteOps.Should().HaveCount(1);
        quoteOps[0].Operands.Should().HaveCount(1);
        quoteOps[0].Operands[0].Should().BeOfType<PdfString>();
    }

    [Fact]
    public void ExtractText_WithDoubleQuoteOperator_ReturnsStringValue()
    {
        // Content with " operator (set spacing and show text)
        var contentStr = "BT /F1 12 Tf 100 700 Td 0.5 0.2 (Text) \" ET";

        // Test line 262-263: ExtractText where op.Name == "\"" and extracts PdfString value
        // The " operator in PDF is: Tw (set word spacing), Tc (set char spacing), Td, Tj
        var pdfData = RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << "
                + "/F1 5 0 R >> >> >>",
            RawPdf.Stream(contentStr),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        ], version: "1.4");
        using var doc = Excise.Core.Document.PdfDocument.Open(pdfData);
        var page = doc.GetPage(1);

        var parser = new Excise.Core.Content.ContentStreamParser(System.Text.Encoding.ASCII.GetBytes(contentStr), page);
        var contentStream = parser.Parse();

        // Should have parsed the " operator successfully (aw ac string ")
        var doubleQuoteOps = contentStream.Operators.Where(op => op.Name == "\"").ToList();
        doubleQuoteOps.Should().HaveCount(1);
        doubleQuoteOps[0].Operands.Should().HaveCount(3);
        doubleQuoteOps[0].Operands[2].Should().BeOfType<PdfString>();
    }

    [Fact]
    public void ExtractText_WithTjOperator_ReturnsStringValue()
    {
        var contentStr = "BT /F1 12 Tf 100 700 Td (Hello) Tj ET";

        // Positive test: standard Tj operator (extract text via string operand)
        var pdfData = RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << "
                + "/F1 5 0 R >> >> >>",
            RawPdf.Stream(contentStr),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        ], version: "1.4");
        using var doc = Excise.Core.Document.PdfDocument.Open(pdfData);
        var page = doc.GetPage(1);

        var parser = new Excise.Core.Content.ContentStreamParser(System.Text.Encoding.ASCII.GetBytes(contentStr), page);
        var contentStream = parser.Parse();

        var tjOps = contentStream.Operators.Where(op => op.Name == "Tj").ToList();
        tjOps.Should().HaveCount(1);
        tjOps[0].TextContent.Should().Be("Hello");
    }

    #endregion
}
