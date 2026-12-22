using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Excise.App.ViewModels;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>
/// The Insert Pages (#2488), Combine Documents (#2489) and Document Properties (#2498)
/// dialog view-models, without a window.
/// </summary>
public class PageDialogViewModelTests
{
    // ── Insert Pages ─────────────────────────────────────────────────────────

    [Fact]
    public void InsertPages_DefaultsToAllPagesAfterTheCurrentPage()
    {
        var dialog = new InsertPagesDialogViewModel(["source.pdf"], sourcePageCount: 5, currentPageNumber: 2);

        dialog.AllPages.Should().BeTrue();
        dialog.SelectedPageIndices.Should().BeNull("null means every page");
        dialog.CanInsert.Should().BeTrue();
        dialog.InsertIndex(targetPageIndex: 1, totalPages: 4).Should().Be(2, "after page 2 is index 2");
        dialog.SourceSummary.Should().Be("source.pdf has 5 pages.");
        dialog.AllPagesLabel.Should().Be("All 5 pages");
    }

    [Theory]
    [InlineData(0, 1)] // before page 2
    [InlineData(1, 2)] // after page 2
    [InlineData(2, 4)] // at the end of a 4-page document
    public void InsertPages_PositionGivesTheInsertIndex(int position, int expected)
    {
        var dialog = new InsertPagesDialogViewModel(["source.pdf"], 5, 2) { Position = (InsertPagesPosition)position };

        dialog.InsertIndex(targetPageIndex: 1, totalPages: 4).Should().Be(expected);
    }

    [Fact]
    public void InsertPages_RadioBoolsFollowThePosition_AndUncheckingIsIgnored()
    {
        var dialog = new InsertPagesDialogViewModel(["source.pdf"], 5, 2);

        dialog.InsertAtEnd = true;
        dialog.InsertAfterCurrent = false; // the radio group unchecking the old choice
        dialog.Position.Should().Be(InsertPagesPosition.AtEnd);
        dialog.InsertBeforeCurrent.Should().BeFalse();
    }

    [Fact]
    public void InsertPages_TypedPagesComeInTypedOrderOnce_AndTypingChoosesThem()
    {
        var dialog = new InsertPagesDialogViewModel(["source.pdf"], 10, 1);

        dialog.PageRangeText = "7, 2-4, 3";

        dialog.SomePages.Should().BeTrue("typing a page list chooses it");
        dialog.SelectedPageIndices.Should().Equal(6, 1, 2, 3);
        dialog.CanInsert.Should().BeTrue();
        dialog.HasPageRangeError.Should().BeFalse();
    }

    [Theory]
    [InlineData("11")]
    [InlineData("0")]
    [InlineData("two")]
    public void InsertPages_PagesOutsideTheSource_CannotBeInserted(string text)
    {
        var dialog = new InsertPagesDialogViewModel(["source.pdf"], 10, 1) { PageRangeText = text };

        dialog.CanInsert.Should().BeFalse();
        dialog.PageRangeError.Should().Contain("10-page document");
        dialog.ConfirmCommand.CanExecute.FirstAsync().Wait().Should().BeFalse("Insert is disabled");
    }

    [Fact]
    public void InsertPages_SomePagesWithNothingTyped_CannotBeInserted_UntilAllIsChosenAgain()
    {
        var dialog = new InsertPagesDialogViewModel(["source.pdf"], 10, 1) { SomePages = true };
        dialog.CanInsert.Should().BeFalse();
        dialog.HasPageRangeError.Should().BeFalse("an empty box is not an error, just not done");

        dialog.AllPages = true;
        dialog.CanInsert.Should().BeTrue();
        dialog.ConfirmCommand.CanExecute.FirstAsync().Wait().Should().BeTrue();
    }

    [Fact]
    public async Task InsertPages_ConfirmAndCancel_CloseTheDialog()
    {
        var confirm = new InsertPagesDialogViewModel(["source.pdf"], 2, 1);
        var closed = 0;
        confirm.CloseRequested += (_, _) => closed++;
        await confirm.ConfirmCommand.Execute();
        confirm.Confirmed.Should().BeTrue();

        var cancel = new InsertPagesDialogViewModel(["source.pdf"], 2, 1);
        cancel.CloseRequested += (_, _) => closed++;
        await cancel.CancelCommand.Execute();
        cancel.Confirmed.Should().BeFalse();
        closed.Should().Be(2);
    }

    // ── Move Pages To (#2597) ────────────────────────────────────────────────

    [Theory]
    [InlineData(0, "", 0)]     // the start
    [InlineData(1, "7", 6)]    // before page 7
    [InlineData(2, "7", 7)]    // after page 7
    [InlineData(2, " 10 ", 10)]
    [InlineData(3, "", 10)]    // the end
    public void MovePages_PositionAndPageGiveTheGap(int position, string page, int expected)
    {
        var dialog = new MovePagesDialogViewModel([2, 3], totalPages: 10)
        {
            PageNumberText = page,
            Position = (MovePagesPosition)position,
        };

        dialog.InsertAt.Should().Be(expected);
        dialog.CanMove.Should().BeTrue();
        dialog.HasProblem.Should().BeFalse();
    }

    [Theory]
    [InlineData("0")]
    [InlineData("11")]
    [InlineData("-3")]
    [InlineData("two")]
    public void MovePages_AnythingButAPageOfTheDocument_CannotBeConfirmed(string text)
    {
        var dialog = new MovePagesDialogViewModel([2], totalPages: 10) { PageNumberText = text };

        dialog.Problem.Should().Be("Enter a page from 1 to 10.");
        dialog.ConfirmCommand.CanExecute.FirstAsync().Wait().Should().BeFalse();
    }

    [Fact]
    public void MovePages_NothingTyped_IsNotAnErrorYet()
    {
        var dialog = new MovePagesDialogViewModel([2], totalPages: 10);

        dialog.CanMove.Should().BeFalse();
        dialog.HasProblem.Should().BeFalse();
    }

    [Theory]
    [InlineData("3", "The pages are already there.")] // after a page that moves
    [InlineData("2", "The pages are already there.")] // after the page before them
    [InlineData("5", null)]
    public void MovePages_WhereTheyAlreadyAre_CannotBeConfirmed(string page, string? problem)
    {
        var dialog = new MovePagesDialogViewModel([2, 3], totalPages: 10) { PageNumberText = page };

        dialog.Problem.Should().Be(problem);
        dialog.CanMove.Should().Be(problem == null);
    }

    [Fact]
    public void MovePages_ScatteredPages_CanBeGatheredBesideOneOfThem()
    {
        var dialog = new MovePagesDialogViewModel([2, 5], totalPages: 10) { PageNumberText = "3" };

        dialog.CanMove.Should().BeTrue("page 6 joins page 3");
    }

    [Fact]
    public void MovePages_TypingANumberWhileTheEndIsChosen_ChoosesAfterPage()
    {
        var dialog = new MovePagesDialogViewModel([2], totalPages: 10) { MoveToEnd = true };

        dialog.PageNumberText = "7";
        dialog.MoveAfterPage.Should().BeTrue();

        dialog.MoveBeforePage = true;
        dialog.PageNumberText = "8";
        dialog.MoveBeforePage.Should().BeTrue("Before was chosen on purpose");
        dialog.InsertAt.Should().Be(7);
    }

    // ── Combine Documents ────────────────────────────────────────────────────

    private static readonly string Folder = Path.Combine(Path.GetTempPath(), "combine");
    private static string P(string name) => Path.Combine(Folder, name);

    private static CombineDocumentsDialogViewModel Combine(
        IEnumerable<string> paths, string? open = null, bool unsaved = false, params string[] added) =>
        new(paths, () => Task.FromResult<IReadOnlyList<string>>(added), open, unsaved);

    [Fact]
    public async Task Combine_MoveUpAndDown_ReorderTheFiles_AndStopAtTheEnds()
    {
        var dialog = Combine([P("a.pdf"), P("b.pdf"), P("c.pdf")]);
        dialog.SelectedFile.Should().Be(dialog.Files[0], "the first file starts selected");
        (await dialog.MoveUpCommand.CanExecute.FirstAsync()).Should().BeFalse("the top file cannot go up");

        await dialog.MoveDownCommand.Execute();
        await dialog.MoveDownCommand.Execute();

        dialog.Paths.Should().Equal(P("b.pdf"), P("c.pdf"), P("a.pdf"));
        dialog.SelectedFile!.Name.Should().Be("a.pdf", "the moved file stays selected");
        (await dialog.MoveDownCommand.CanExecute.FirstAsync()).Should().BeFalse("the bottom file cannot go down");

        await dialog.MoveUpCommand.Execute();
        dialog.Paths.Should().Equal(P("b.pdf"), P("a.pdf"), P("c.pdf"));
    }

    [Fact]
    public async Task Combine_RemoveAndAdd_ChangeTheList_AndCombineNeedsTwoFiles()
    {
        var dialog = Combine([P("a.pdf"), P("b.pdf")], added: P("c.pdf"));
        (await dialog.ConfirmCommand.CanExecute.FirstAsync()).Should().BeTrue();

        await dialog.RemoveCommand.Execute();
        dialog.Paths.Should().Equal(P("b.pdf"));
        dialog.CanCombine.Should().BeFalse("one file is a copy, not a combination");
        (await dialog.ConfirmCommand.CanExecute.FirstAsync()).Should().BeFalse();
        dialog.Summary.Should().Be("Add at least one more file.");

        await dialog.AddFilesCommand.Execute();
        dialog.Paths.Should().Equal(P("b.pdf"), P("c.pdf"));
        dialog.SelectedFile!.Name.Should().Be("c.pdf", "an added file is selected");
        dialog.CanCombine.Should().BeTrue();
        dialog.Summary.Should().Be("2 files, combined from top to bottom.");
    }

    [Fact]
    public async Task Combine_OffersTheOpenDocumentOnce_AndSaysWhenItsChangesAreLeftOut()
    {
        var dialog = Combine([P("a.pdf")], open: P("open.pdf"), unsaved: true);
        dialog.ShowAddOpenDocument.Should().BeTrue();
        dialog.AddOpenDocumentLabel.Should().Be("Add open.pdf");

        await dialog.AddOpenDocumentCommand.Execute();

        dialog.Paths.Should().Equal(P("a.pdf"), P("open.pdf"));
        dialog.Files[1].Detail.Should().Contain("unsaved changes are not included");
        dialog.Files[0].Detail.Should().Be(Folder);
        dialog.CanAddOpenDocument.Should().BeFalse("it is already in the list");
        (await dialog.AddOpenDocumentCommand.CanExecute.FirstAsync()).Should().BeFalse();
    }

    [Fact]
    public void Combine_WithNoOpenDocument_OffersNone()
    {
        var dialog = Combine([P("a.pdf"), P("b.pdf")]);

        dialog.ShowAddOpenDocument.Should().BeFalse();
        dialog.CanAddOpenDocument.Should().BeFalse();
    }

    // ── Document Properties ──────────────────────────────────────────────────

    [Theory]
    [InlineData(612, 792, "8.5 × 11 in (Letter)")]
    [InlineData(792, 612, "11 × 8.5 in (Letter)")]
    [InlineData(612, 1008, "8.5 × 14 in (Legal)")]
    [InlineData(595.28, 841.89, "210 × 297 mm (A4)")]
    public void DocumentProperties_NamesCommonPageSizes(double width, double height, string expected)
    {
        using var _ = new CultureScope("en-US");
        DocumentPropertiesDialogViewModel.FormatPageSize(width, height).Should().Be(expected);
    }

    [Fact]
    public void DocumentProperties_HasChanges_OnlyWhenConfirmedEditableAndDifferent()
    {
        var original = new DocumentDescription("T", "A", "S", "K");
        var dialog = new DocumentPropertiesDialogViewModel(original, [], canEdit: true) { Title = " T " };
        dialog.ConfirmCommand.Execute().Subscribe();
        dialog.HasChanges.Should().BeFalse("trimmed, the title is unchanged");

        var edited = new DocumentPropertiesDialogViewModel(original, [], canEdit: true) { Author = "B" };
        edited.HasChanges.Should().BeFalse("not confirmed yet");
        edited.ConfirmCommand.Execute().Subscribe();
        edited.HasChanges.Should().BeTrue();
        edited.Edited.Should().Be(original with { Author = "B" });

        var readOnly = new DocumentPropertiesDialogViewModel(original, [], canEdit: false) { Author = "B" };
        readOnly.ConfirmCommand.Execute().Subscribe();
        readOnly.HasChanges.Should().BeFalse("a restricted document's description is not changed");
    }

    [Fact]
    public void DocumentProperties_DatesReadAsLocalTime_AndJunkIsShownAsIs()
    {
        DocumentPropertiesDialogViewModel.FormatDate("D:20240102030405Z").Should().NotBeNullOrEmpty()
            .And.NotContain("D:");
        DocumentPropertiesDialogViewModel.FormatDate("yesterday").Should().Be("yesterday");
        DocumentPropertiesDialogViewModel.FormatDate(null).Should().BeNull();
    }

    private sealed class CultureScope : IDisposable
    {
        private readonly System.Globalization.CultureInfo _previous = System.Globalization.CultureInfo.CurrentCulture;

        public CultureScope(string name) =>
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo(name);

        public void Dispose() => System.Globalization.CultureInfo.CurrentCulture = _previous;
    }
}
