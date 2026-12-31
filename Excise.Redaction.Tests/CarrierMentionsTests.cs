using AwesomeAssertions;
using Excise.Annotations;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Redaction.Carriers;
using Xunit;

namespace Excise.Redaction.Tests;

/// <summary>Where a term is besides the pages, counted by the redaction's own rules (#2568).</summary>
public class CarrierMentionsTests
{
    [Fact]
    public void Find_CountsBookmarksCommentsAndProperties()
    {
        using var document = Mentions();

        CarrierMentions.Find(document, "Smith", RedactionOptions.Default).Should().Be(new CarrierMentions(2, 1, 1));
    }

    [Fact]
    public void Find_KeepsTheRulesOfTheSearch()
    {
        using var document = Mentions();

        CarrierMentions.Find(document, "Smith", RedactionOptions.Default with { WholeWord = true })
            .Bookmarks.Should().Be(1, "Smithson is another word");
        CarrierMentions.Find(document, "smith", RedactionOptions.Default with { CaseSensitive = true })
            .Should().Be(new CarrierMentions(0, 0, 0));
    }

    private static PdfDocument Mentions()
    {
        using var source = PdfDocument.CreateNew();
        source.Pages.AddBlank();
        source.AddOutlineItem("About Smith", 1);
        source.AddOutlineItem("Smithson Plumbing", 1);
        source.AddOutlineItem("Terms", 1);
        source.AddTextAnnotation(1, new PdfRectangle(100, 100, 120, 120), "Ask Smith", author: "Ann");
        source.AddTextAnnotation(1, new PdfRectangle(100, 200, 120, 220), "Check the date", author: "Ann");
        source.SetTitle("Smith lease");
        return PdfDocument.Open(source.SaveToBytes());
    }
}
