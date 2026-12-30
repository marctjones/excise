using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Xunit;

namespace Excise.Core.Tests.Document;

/// <summary>What <see cref="StructureTreeContent"/> says about a tree, without a file or a save. Page 1 stays, page 2 goes.</summary>
public sealed class StructureTreeContentTests
{
    private const int KeptPage = 1;
    private const int RemovedPage = 2;
    private const int RemovedAnnotation = 3;

    [Fact]
    public void AnElementOnTheRemovedPage_IsDropped_AndOneOnTheKeptPageIsNotTouched()
    {
        var gone = Element(RemovedPage, new PdfInteger(0));
        var stays = Element(KeptPage, new PdfInteger(0));

        var content = Read([gone, stays]);

        Of(content, gone).IsDropped.Should().BeTrue();
        Of(content, stays).IsTied.Should().BeFalse();
        content.RootItems.Select(i => i.IsCut).Should().Equal(true, false);
    }

    [Fact]
    public void AnElementOnBothPages_IsTiedButStays()
    {
        var spanning = Element(RemovedPage, new PdfInteger(0), Item("MCR", KeptPage));

        var element = Of(Read([spanning]), spanning);

        (element.IsTied, element.IsDropped).Should().Be((true, false));
        element.Items.Select(i => i.IsCut).Should().Equal(true, false);
    }

    [Fact]
    public void AParentGoesOnlyWhenNoChildStays()
    {
        var goes = Element(null, Element(RemovedPage, new PdfInteger(0)));
        var stays = Element(null, Element(RemovedPage, new PdfInteger(0)), Element(KeptPage, new PdfInteger(0)));

        var content = Read([goes, stays]);

        Of(content, goes).IsDropped.Should().BeTrue();
        Of(content, stays).IsDropped.Should().BeFalse();
    }

    [Fact]
    public void AReferenceToARemovedAnnotation_IsCutWhateverPageItNames()
    {
        var item = Item("OBJR", KeptPage);
        item["Obj"] = new PdfReference(RemovedAnnotation, 0);

        Of(Read([Element(KeptPage, item)]), null).Items.Single().OnRemovedPage.Should().BeTrue();
    }

    [Fact]
    public void AnElementWithNoPage_IsPlacedByTheParentTree()
    {
        var element = Element(null, new PdfInteger(0));

        Of(Read([element]), element).IsDropped.Should().BeFalse();
        Of(Read([element], onRemovedPage: element), element).IsDropped.Should().BeTrue();
    }

    private static StructureTreeContent Read(PdfObject[] kids, params PdfDictionary[] onRemovedPage) => new(
        PdfDocument.CreateNew(), new PdfDictionary { ["K"] = new PdfArray(kids) }, rootOwner: null,
        new HashSet<int> { RemovedPage }, new HashSet<int> { RemovedAnnotation },
        new HashSet<PdfDictionary>(onRemovedPage, ReferenceEqualityComparer.Instance));

    private static StructureTreeContent.Element Of(StructureTreeContent content, PdfDictionary? element) =>
        content.Elements.Single(e => element == null || ReferenceEquals(e.Dictionary, element));

    private static PdfDictionary Element(int? page, params PdfObject[] kids)
    {
        var element = new PdfDictionary { ["S"] = new PdfName("P"), ["K"] = new PdfArray(kids) };
        if (page is { } number) element["Pg"] = new PdfReference(number, 0);
        return element;
    }

    private static PdfDictionary Item(string type, int page) =>
        new() { ["Type"] = new PdfName(type), ["Pg"] = new PdfReference(page, 0) };
}
