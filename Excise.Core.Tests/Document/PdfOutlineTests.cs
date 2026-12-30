using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Document;

/// <summary>
/// Comprehensive tests for <see cref="PdfOutlineItem"/> model and <see cref="PdfOutlineParser"/>
/// covering outline tree parsing, destination resolution, page ref mapping, and edge cases.
/// </summary>
public class PdfOutlineTests
{
    // ─── PdfOutlineItem model tests ─────────────────────────────────────────

    [Fact]
    public void PdfOutlineItem_Constructor_CapturesAllFields()
    {
        var title = "Test Outline";
        var pageNumber = 5;
        var children = new List<PdfOutlineItem>();

        var item = new PdfOutlineItem(title, pageNumber, children);

        item.Title.Should().Be(title);
        item.PageNumber.Should().Be(pageNumber);
        item.Children.Should().BeEmpty();
    }

    [Fact]
    public void PdfOutlineItem_NullPageNumber_Captured()
    {
        var item = new PdfOutlineItem("NoLink", null, new List<PdfOutlineItem>());

        item.PageNumber.Should().BeNull();
    }

    [Fact]
    public void PdfOutlineItem_WithChildren_ChildrenAccessible()
    {
        var children = new List<PdfOutlineItem>
        {
            new PdfOutlineItem("Child1", 2, new List<PdfOutlineItem>()),
            new PdfOutlineItem("Child2", 3, new List<PdfOutlineItem>())
        };
        var item = new PdfOutlineItem("Parent", 1, children);

        item.Children.Should().HaveCount(2);
        item.Children[0].Title.Should().Be("Child1");
        item.Children[1].Title.Should().Be("Child2");
    }

    // ─── PDF builders ───────────────────────────────────────────────────────

    /// <summary>Build a basic multi-page PDF with an outline.</summary>
    private static byte[] MakePdfWithOutline(string outlineDef)
    {
        return RawPdf.FromObjects([
            $"<< /Type /Catalog /Pages 2 0 R {outlineDef} >>",
            "<< /Type /Pages /Kids [3 0 R 4 0 R 5 0 R] /Count 3 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>",
        ]);
    }

    // ─── Test: basic parsing ────────────────────────────────────────────────

    [Fact]
    public void Parse_NoOutlines_ReturnsEmpty()
    {
        var pdf = MakePdfWithOutline("");
        using var doc = PdfDocument.Open(new MemoryStream(pdf));

        var result = PdfOutlineParser.Parse(doc);

        result.Should().BeEmpty();
    }

    [Fact]
    public void Parse_EmptyOutlines_ReturnsEmpty()
    {
        var outlineDef = "/Outlines << /Type /Outlines >>";
        var pdf = MakePdfWithOutline(outlineDef);
        using var doc = PdfDocument.Open(new MemoryStream(pdf));

        var result = PdfOutlineParser.Parse(doc);

        result.Should().BeEmpty();
    }

    [Fact]
    public void Parse_SingleOutlineItem_Parsed()
    {
        var outlineDef = @"/Outlines <<
            /Type /Outlines
            /First 6 0 R
        >>";

        var pdf = RawPdf.FromObjects([
            (1, $"<< /Type /Catalog /Pages 2 0 R {outlineDef} >>"),
            (2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            (3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>"),
            (6, "<< /Title (Chapter 1) /Dest [3 0 R /XYZ 0 0 0] >>"),
        ]);
        using var doc = PdfDocument.Open(new MemoryStream(pdf));

        var result = PdfOutlineParser.Parse(doc);

        result.Should().HaveCount(1);
        result[0].Title.Should().Be("Chapter 1");
        result[0].PageNumber.Should().Be(1);
    }

    // ─── Test: outline hierarchy ────────────────────────────────────────────

    [Fact]
    public void Parse_HierarchicalOutline_ChildrenExtracted()
    {
        var pdf = RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R /Outlines << /Type /Outlines /First 6 0 R >> >>",
            "<< /Type /Pages /Kids [3 0 R 4 0 R 5 0 R] /Count 3 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>",
            "<< /Title (Chapter 1) /Dest [3 0 R /XYZ 0 0 0] /First 7 0 R >>",
            "<< /Title (Section 1.1) /Dest [4 0 R /XYZ 0 0 0] /Next 8 0 R /Parent 6 0 R >>",
            "<< /Title (Section 1.2) /Dest [5 0 R /XYZ 0 0 0] /Parent 6 0 R >>",
        ]);
        using var doc = PdfDocument.Open(new MemoryStream(pdf));

        var result = PdfOutlineParser.Parse(doc);

        result.Should().HaveCount(1);
        var parent = result[0];
        parent.Title.Should().Be("Chapter 1");
        parent.Children.Should().HaveCount(2);
        parent.Children[0].Title.Should().Be("Section 1.1");
        parent.Children[1].Title.Should().Be("Section 1.2");
    }

    [Fact]
    public void Parse_MultipleRootOutlines_AllExtracted()
    {
        var pdf = RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R /Outlines << /Type /Outlines /First 6 0 R >> >>",
            "<< /Type /Pages /Kids [3 0 R 4 0 R 5 0 R] /Count 3 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>",
            "<< /Title (Chapter 1) /Dest [3 0 R /XYZ 0 0 0] /Next 7 0 R >>",
            "<< /Title (Chapter 2) /Dest [4 0 R /XYZ 0 0 0] /Next 8 0 R >>",
            "<< /Title (Chapter 3) /Dest [5 0 R /XYZ 0 0 0] >>",
        ]);
        using var doc = PdfDocument.Open(new MemoryStream(pdf));

        var result = PdfOutlineParser.Parse(doc);

        result.Should().HaveCount(3);
        result[0].Title.Should().Be("Chapter 1");
        result[1].Title.Should().Be("Chapter 2");
        result[2].Title.Should().Be("Chapter 3");
    }

    // ─── Test: destination resolution ───────────────────────────────────────

    [Fact]
    public void Parse_OutlineItemWithGoToAction_ResolvesPage()
    {
        var pdf = RawPdf.FromObjects([
            (1, "<< /Type /Catalog /Pages 2 0 R /Outlines << /Type /Outlines /First 6 0 R >> >>"),
            (2, "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>"),
            (3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>"),
            (4, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>"),
            (6, "<< /Title (Go to Page 2) /A << /S /GoTo /D [4 0 R /XYZ 0 0 0] >> >>"),
        ]);
        using var doc = PdfDocument.Open(new MemoryStream(pdf));

        var result = PdfOutlineParser.Parse(doc);

        result[0].PageNumber.Should().Be(2);
    }

    [Fact]
    public void Parse_OutlineItemWithoutDestination_NoPageNumber()
    {
        var pdf = RawPdf.FromObjects([
            (1, "<< /Type /Catalog /Pages 2 0 R /Outlines << /Type /Outlines /First 6 0 R >> >>"),
            (2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            (3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>"),
            (6, "<< /Title (No Destination) >>"),
        ]);
        using var doc = PdfDocument.Open(new MemoryStream(pdf));

        var result = PdfOutlineParser.Parse(doc);

        result[0].PageNumber.Should().BeNull();
    }

    [Fact]
    public void Parse_OutlineItemWithNonGoToAction_NoPageNumber()
    {
        var pdf = RawPdf.FromObjects([
            (1, "<< /Type /Catalog /Pages 2 0 R /Outlines << /Type /Outlines /First 6 0 R >> >>"),
            (2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            (3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>"),
            (6, "<< /Title (External Link) /A << /S /URI /URI (https://example.com) >> >>"),
        ]);
        using var doc = PdfDocument.Open(new MemoryStream(pdf));

        var result = PdfOutlineParser.Parse(doc);

        result[0].PageNumber.Should().BeNull();
    }

    // ─── Test: named destinations ───────────────────────────────────────────

    [Fact]
    public void BuildNamedDestinations_CatalogDests_Extracted()
    {
        var pdf = RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R /Dests << /MyDest [3 0 R /XYZ 0 0 0] /OtherDest [3 0 R "
                + "/Fit] >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>",
        ]);
        using var doc = PdfDocument.Open(new MemoryStream(pdf));

        var result = PdfOutlineParser.BuildNamedDestinations(doc);

        result.Should().NotBeNull();
        result!.Keys.Should().Contain("MyDest");
        result!.Keys.Should().Contain("OtherDest");
    }

    [Fact]
    public void BuildNamedDestinations_NoDests_ReturnsNull()
    {
        var pdf = RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>",
        ]);
        using var doc = PdfDocument.Open(new MemoryStream(pdf));

        var result = PdfOutlineParser.BuildNamedDestinations(doc);

        result.Should().BeNull();
    }

    // ─── Test: page ref mapping ─────────────────────────────────────────────

    [Fact]
    public void TryGetPageNumber_MultiplePages_AllNumbered()
    {
        var pdf = RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R 4 0 R 5 0 R] /Count 3 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>",
        ]);
        using var doc = PdfDocument.Open(new MemoryStream(pdf));

        for (var obj = 3; obj <= 5; obj++)
        {
            doc.TryGetPageNumber(new PdfReference(obj, 0), out var page).Should().BeTrue();
            page.Should().Be(obj - 2);
        }
    }

    [Fact]
    public void TryGetPageNumber_NoPages_NamesNoPage()
    {
        var pdf = RawPdf.FromObjects([
            "<< /Type /Catalog >>",
        ]);
        using var doc = PdfDocument.Open(new MemoryStream(pdf));

        doc.TryGetPageNumber(new PdfReference(1, 0), out _).Should().BeFalse();
    }

    // ─── Test: empty title handling ─────────────────────────────────────────

    [Fact]
    public void Parse_OutlineItemWithoutTitle_EmptyTitle()
    {
        var pdf = RawPdf.FromObjects([
            (1, "<< /Type /Catalog /Pages 2 0 R /Outlines << /Type /Outlines /First 6 0 R >> >>"),
            (2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            (3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>"),
            (6, "<< /Dest [3 0 R /XYZ 0 0 0] >>"),
        ]);
        using var doc = PdfDocument.Open(new MemoryStream(pdf));

        var result = PdfOutlineParser.Parse(doc);

        result[0].Title.Should().Be(string.Empty);
    }

    // ─── Test: cycle detection ──────────────────────────────────────────────

    [Fact]
    public void Parse_OutlineCycle_DoesNotHang()
    {
        // Create a cycle: Item 6 -> Next -> Item 7 -> Next -> Item 6
        var pdf = RawPdf.FromObjects([
            (1, "<< /Type /Catalog /Pages 2 0 R /Outlines << /Type /Outlines /First 6 0 R >> >>"),
            (2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            (3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>"),
            (6, "<< /Title (Item 1) /Dest [3 0 R /XYZ 0 0 0] /Next 7 0 R >>"),
            (7, "<< /Title (Item 2) /Dest [3 0 R /XYZ 0 0 0] /Next 6 0 R >>"),
        ]);
        using var doc = PdfDocument.Open(new MemoryStream(pdf));

        // Should not hang, should detect cycle and break
        var result = PdfOutlineParser.Parse(doc);

        // Only items before cycle detected
        result.Should().HaveCount(2);
    }
}
