using AwesomeAssertions;
using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Xunit;

namespace Excise.Core.Tests.Document;

/// <summary>
/// Tests for the form-field auto-detector. Builds tiny PDFs whose content
/// streams contain the shapes the detector is looking for, then asserts
/// the suggestions match.
/// </summary>
public class PdfFormAutoDetectorTests
{
    private static byte[] BuildPdf(string contentStream)
    {
        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R >>",
            RawPdf.Stream(contentStream),
        ]);
    }

    [Fact]
    public void DetectsHorizontalUnderline_AsTextField()
    {
        // 200pt-long horizontal line at y=700. Classic Word-form underline.
        using var doc = PdfDocument.Open(BuildPdf("100 700 m 300 700 l S"));

        var suggestions = PdfFormAutoDetector.ScanPage(doc.GetPage(1));

        suggestions.Should().HaveCount(1);
        suggestions[0].FieldType.Should().Be(PdfFieldType.Text);
        suggestions[0].Rect.Left.Should().Be(100);
        suggestions[0].Rect.Right.Should().Be(300);
        suggestions[0].Rect.Bottom.Should().BeGreaterThan(700,
            "the suggested input rect must sit ABOVE the line so users type into the blank space");
        suggestions[0].SuggestedName.Should().StartWith("Text");
    }

    [Fact]
    public void IgnoresShortLines_LessThanMinLength()
    {
        // 20pt line — too short to be a fillable underline.
        using var doc = PdfDocument.Open(BuildPdf("100 700 m 120 700 l S"));
        PdfFormAutoDetector.ScanPage(doc.GetPage(1)).Should().BeEmpty();
    }

    [Fact]
    public void IgnoresVerticalLines()
    {
        // Long vertical line — table border, not a field.
        using var doc = PdfDocument.Open(BuildPdf("100 600 m 100 760 l S"));
        PdfFormAutoDetector.ScanPage(doc.GetPage(1)).Should().BeEmpty();
    }

    [Fact]
    public void IgnoresFilledRectangles()
    {
        // Filled rectangle = opaque content, not a checkbox outline.
        using var doc = PdfDocument.Open(BuildPdf("100 700 12 12 re f"));
        PdfFormAutoDetector.ScanPage(doc.GetPage(1)).Should().BeEmpty();
    }

    [Fact]
    public void DetectsSmallSquareOutline_AsCheckbox()
    {
        // 12x12pt outline = checkbox.
        using var doc = PdfDocument.Open(BuildPdf("100 700 12 12 re S"));
        var sugg = PdfFormAutoDetector.ScanPage(doc.GetPage(1));

        sugg.Should().HaveCount(1);
        sugg[0].FieldType.Should().Be(PdfFieldType.Button);
        sugg[0].Rect.Width.Should().BeApproximately(12, 0.01);
        sugg[0].Rect.Height.Should().BeApproximately(12, 0.01);
        sugg[0].SuggestedName.Should().StartWith("Checkbox");
    }

    [Fact]
    public void DetectsRotatedSquareOutline_UsingItsTrueBoundingBox()
    {
        // 30 degrees. The detector measured only two opposite corners of the
        // rectangle, which is the box only for 90-degree turns: this square read
        // 5pt wide and was dropped. All four corners give 14 * (cos + sin) = 19.1pt.
        using var doc = PdfDocument.Open(BuildPdf(
            "q 0.866025 0.5 -0.5 0.866025 200 200 cm 0 0 14 14 re S Q"));

        var sugg = PdfFormAutoDetector.ScanPage(doc.GetPage(1));

        sugg.Should().ContainSingle();
        sugg[0].FieldType.Should().Be(PdfFieldType.Button);
        sugg[0].Rect.Width.Should().BeApproximately(14 * (0.866025 + 0.5), 0.01);
        sugg[0].Rect.Height.Should().BeApproximately(14 * (0.866025 + 0.5), 0.01);
    }

    [Fact]
    public void IgnoresLargeOutlines_NotCheckboxes()
    {
        // 400x400pt outline — page border, not a checkbox.
        using var doc = PdfDocument.Open(BuildPdf("50 50 400 400 re S"));
        PdfFormAutoDetector.ScanPage(doc.GetPage(1)).Should().BeEmpty();
    }

    [Fact]
    public void IgnoresWideRectangles_TooFarFromSquare()
    {
        // 12pt tall but 200pt wide — text-area placeholder, not a checkbox.
        using var doc = PdfDocument.Open(BuildPdf("100 700 200 12 re S"));
        PdfFormAutoDetector.ScanPage(doc.GetPage(1)).Should().BeEmpty();
    }

    [Fact]
    public void DetectsMultipleFieldsInOneStream_NumbersThemSequentially()
    {
        var content = string.Join("\n",
            "100 700 m 300 700 l S",   // Text1
            "100 650 m 300 650 l S",   // Text2
            "320 700 12 12 re S");     // Checkbox1
        using var doc = PdfDocument.Open(BuildPdf(content));

        var sugg = PdfFormAutoDetector.ScanPage(doc.GetPage(1));
        sugg.Select(s => s.SuggestedName).Should().BeEquivalentTo(new[] {
            "Text1", "Text2", "Checkbox1"
        });
    }

    [Fact]
    public void Apply_MaterializesSuggestionsAsRealFields()
    {
        var content = string.Join("\n",
            "100 700 m 300 700 l S",
            "320 700 12 12 re S");
        using var doc = PdfDocument.Open(BuildPdf(content));

        var sugg = PdfFormAutoDetector.ScanPage(doc.GetPage(1));
        var created = PdfFormAutoDetector.Apply(doc, sugg);

        created.Should().Be(2);
        var form = doc.GetAcroForm()!;
        form.Fields.Should().HaveCount(2);
        form.GetTextFields().Should().HaveCount(1);
        form.GetButtonFields().Should().HaveCount(1);
    }

    [Fact]
    public void GraphicsStateTracking_SavesAndRestoresTransformationMatrix()
    {
        // Test q/Q graphics state stack: save/restore CTM
        var content = string.Join("\n",
            "q",              // Save state
            "2 0 0 2 10 10 cm", // Scale 2x, translate to (10,10)
            "100 700 m 300 700 l S",  // Line at scaled position
            "Q",              // Restore state (back to identity)
            "100 700 m 300 700 l S"); // Line at original position
        using var doc = PdfDocument.Open(BuildPdf(content));

        var suggestions = PdfFormAutoDetector.ScanPage(doc.GetPage(1));

        // Should find both lines as text fields; scaled position differs from unscaled
        suggestions.Should().HaveCount(2);
        suggestions[0].FieldType.Should().Be(PdfFieldType.Text);
        suggestions[1].FieldType.Should().Be(PdfFieldType.Text);
    }

    [Fact]
    public void GraphicsStateTracking_IncompleteMatrixOperator_IgnoresTransform()
    {
        // Test cm operator with insufficient operands (< 6) - should not crash, should skip transform
        var content = "2 0 0 cm\n100 700 m 300 700 l S";  // Only 4 operands, not 6
        using var doc = PdfDocument.Open(BuildPdf(content));

        // Should parse without error; the incomplete cm is skipped, line detected normally
        var suggestions = PdfFormAutoDetector.ScanPage(doc.GetPage(1));

        suggestions.Should().HaveCount(1);
        suggestions[0].FieldType.Should().Be(PdfFieldType.Text);
        // Line should be at untransformed position since cm was invalid
        suggestions[0].Rect.Left.Should().BeApproximately(100, 0.1);
    }

    [Fact]
    public void MatrixMultiply_ComposesTransformationsCorrectly()
    {
        // Test matrix composition: scale then translate
        // Create two consecutive cm operators that compose
        var content = string.Join("\n",
            "2 0 0 2 0 0 cm",  // Scale 2x
            "3 0 0 3 0 0 cm",  // Scale 3x (total 6x)
            "50 350 m 150 350 l S");  // Line at (50,350), should scale to (300,2100) and (900,2100)
        using var doc = PdfDocument.Open(BuildPdf(content));

        var suggestions = PdfFormAutoDetector.ScanPage(doc.GetPage(1));

        suggestions.Should().HaveCount(1);
        suggestions[0].FieldType.Should().Be(PdfFieldType.Text);
        // With 6x scale, the 100pt line becomes 600pt
        suggestions[0].Rect.Width.Should().BeGreaterThan(500);
    }

    [Fact]
    public void Scan_MultiplePages_AggregatesSuggestionsWithPageNumbers()
    {
        var contentStream1 = "100 700 m 300 700 l S";
        var contentStream2 = "100 700 12 12 re S";
        // Build a multi-page PDF
        var pdfBytes = RawPdf.FromObjects([
            (1, "<< /Type /Catalog /Pages 2 0 R >>"),
            (2, "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>"),
            (3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 5 0 R >>"),
            (5, RawPdf.Stream(contentStream1)),
            (4, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 6 0 R >>"),
            (6, RawPdf.Stream(contentStream2)),
        ]);

        using var doc = PdfDocument.Open(pdfBytes);

        var allSuggestions = PdfFormAutoDetector.Scan(doc);

        // Should find 1 text field on page 1, 1 checkbox on page 2
        allSuggestions.Should().HaveCount(2);
        allSuggestions[0].PageNumber.Should().Be(1);
        allSuggestions[0].FieldType.Should().Be(PdfFieldType.Text);
        allSuggestions[1].PageNumber.Should().Be(2);
        allSuggestions[1].FieldType.Should().Be(PdfFieldType.Button);
    }

    [Fact]
    public void GraphicsStateTracking_UnmatchedRestore_StaysAtCurrentState()
    {
        // Test unmatched Q (restore without save) - should not crash
        var content = string.Join("\n",
            "Q",              // Restore when stack is empty - should be safe
            "100 700 m 300 700 l S");
        using var doc = PdfDocument.Open(BuildPdf(content));

        // Should handle gracefully
        var suggestions = PdfFormAutoDetector.ScanPage(doc.GetPage(1));

        suggestions.Should().HaveCount(1);
        suggestions[0].FieldType.Should().Be(PdfFieldType.Text);
    }
}
