using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Objects.Parsing;
using Excise.Objects.Primitives;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Document;

/// <summary>
/// #2185: a Catalog /Pages or /Kids entry that names the cross-reference stream
/// showed that stream as a blank page, and the real page was never reached.
/// A stream is never a page-tree node; when the tree then yields no page, the
/// live /Type /Page objects are taken by scanning. The page's text against an
/// independent extractor is pinned in Excise.Rendering.Tests
/// (DamagedPageTreeRecoveryOracleTests).
/// </summary>
public class DamagedPageTreeRecoveryTests
{
    public static TheoryData<string, string> Damaged => new()
    {
        { "6 0 R", "3 0 R" }, // the Catalog's /Pages is the xref stream
        { "2 0 R", "6 0 R" }, // the /Pages node's only kid is the xref stream
    };

    [Theory]
    [MemberData(nameof(Damaged))]
    public void XRefStreamInThePageTree_RecoversTheRealPageNotTheStream(string pages, string kids)
    {
        using var doc = PdfDocument.Open(DamagedPageTreeFixtures.Build(pages, kids));

        doc.PageCount.Should().Be(1, "object 7 is a /Page too, but its xref entry is free");
        var page = doc.GetPage(1);
        page.Dictionary.Should().NotBeOfType<PdfStream>();
        page.Dictionary.GetDirectNameOrNull("Type").Should().Be("Page");
        page.Height.Should().Be(200, "the recovered page still inherits /MediaBox through /Parent");
        page.Reference.Should().Be(new PdfReference(3, 0));
    }

    [Theory]
    [MemberData(nameof(Damaged))]
    public void RecoveredPages_SaveIsRefused(string pages, string kids)
    {
        // Nothing in the file links the recovered page to the Catalog, so the
        // writer would drop it (#2141's guard, extended).
        using var doc = PdfDocument.Open(DamagedPageTreeFixtures.Build(pages, kids));
        _ = doc.GetPage(1);

        var save = () => doc.SaveToBytes();

        save.Should().Throw<PdfParseException>().WithMessage("*page*");
    }

    [Theory]
    [MemberData(nameof(Damaged))]
    public void RecoveredPages_StructuralEditsAreRefused(string pages, string kids)
    {
        using var doc = PdfDocument.Open(DamagedPageTreeFixtures.Build(pages, kids));

        var addBlank = () => doc.Pages.AddBlank();

        addBlank.Should().Throw<PdfParseException>().WithMessage("*recovered by scanning*");
        doc.PageCount.Should().Be(1);
    }

    [Fact]
    public void IntactTwin_IsUnchanged()
    {
        using var doc = PdfDocument.Open(DamagedPageTreeFixtures.Build());

        doc.PageCount.Should().Be(1);
        doc.GetPage(1).Reference.Should().Be(new PdfReference(3, 0));
        using var reopened = PdfDocument.Open(doc.SaveToBytes());
        reopened.PageCount.Should().Be(1);
    }
}
