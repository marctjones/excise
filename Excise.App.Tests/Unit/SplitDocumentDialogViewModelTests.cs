using AwesomeAssertions;
using Excise.App.ViewModels;
using Excise.Core.Operations;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>#2487: the Split sheet says how many files it makes, and checks pages as they are typed.</summary>
public class SplitDocumentDialogViewModelTests
{
    [Fact]
    public void EachChoice_SaysHowManyFilesItMakes()
    {
        var vm = new SplitDocumentDialogViewModel("report.pdf", pageCount: 10, hasOutline: true);

        vm.Summary.Should().Be("report.pdf has 10 pages.");
        vm.Outcome.Should().Be("Makes 10 files.");

        vm.PagesPerFile = 3;
        vm.EveryFewPages.Should().BeTrue("changing the number chooses that option");
        vm.Outcome.Should().Be("Makes 4 files.");
        vm.Specification.Should().Be(new SplitDocumentSpecification(SplitDocumentMode.Every, 3));

        vm.BoundaryText = "5, 1, 8, 5";
        vm.AtChosenPages.Should().BeTrue("typing pages chooses that option");
        vm.Outcome.Should().Be("Makes 3 files.", "page 1 already starts the first file");
        vm.Specification!.Boundaries.Should().Equal(0, 4, 7);
    }

    [Theory]
    [InlineData("12", "There is no page 12; the document has 10.")]
    [InlineData("3, x", "“x” isn't a page number.")]
    public void PagesThatCannotStartAFile_AreNamedAndBlockSplit(string typed, string error)
    {
        var vm = new SplitDocumentDialogViewModel("report.pdf", pageCount: 10, hasOutline: true) { BoundaryText = typed };

        vm.HasError.Should().BeTrue();
        vm.Outcome.Should().Be(error);
        vm.CanSplit.Should().BeFalse();
        vm.Specification.Should().BeNull();
    }

    [Fact]
    public void WithoutAnOutline_SplittingAtItsEntriesIsNotOffered()
    {
        var vm = new SplitDocumentDialogViewModel("report.pdf", pageCount: 10, hasOutline: false) { AtOutlineEntries = true };

        vm.CanSplit.Should().BeFalse();
    }
}
