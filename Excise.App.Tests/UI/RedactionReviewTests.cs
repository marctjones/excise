using System.Reactive.Linq;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using AwesomeAssertions;
using Excise.Annotations;
using Excise.App.Models;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.App.Tests.Utilities;
using Excise.Core.Document;
using Excise.Drawing;
using Excise.Fonts;
using Excise.Objects.Primitives;
using Excise.Redaction.Carriers;
using Excise.Redaction;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>Reviewing the matches of a search before they are marked for redaction (#2568).</summary>
[Collection("AvaloniaTests")]
public sealed class RedactionReviewTests : IDisposable
{
    private readonly ShownWindowTracker _windows = new();
    private readonly string _tempDir = Directory.CreateTempSubdirectory("excise-review-").FullName;

    public void Dispose()
    {
        _windows.Dispose();
        try { Directory.Delete(_tempDir, recursive: true); } catch { /* best effort */ }
    }

    /// <summary>Three pages, "Smith" twice on the first and once on each other.</summary>
    private string SmithPdf(Action<PdfDocument>? add = null)
    {
        var path = Path.Combine(_tempDir, "smith.pdf");
        using var document = PdfDocument.CreateNew();
        string[][] pages = [["Dana Smith called.", "Nobody saw Smith leave."], ["Pay Smith now."], ["Signed, Smith"]];
        foreach (var lines in pages)
        {
            var page = document.Pages.AddBlank();
            using var graphics = page.GetGraphics();
            for (var i = 0; i < lines.Length; i++)
                graphics.DrawString(lines[i], PdfFont.Helvetica(12), PdfBrush.Black, 72, 700 - (24 * i));
        }
        add?.Invoke(document);
        document.Save(path);
        return path;
    }

    private static async Task SearchAsync(MainWindowViewModel vm, string text, int results, Window? window = null)
    {
        vm.Search.IsSearchVisible = true;
        vm.Search.SearchText = text;
        (await UiWait.UntilAsync(() => vm.Search.SearchMatches.Count == results, window)).Should().BeTrue("the search finds them");
    }

    private async Task<MainWindowViewModel> OpenAndReviewAsync(string text = "Smith", Action<PdfDocument>? add = null)
    {
        var vm = MainWindowViewModelTestFactory.Create();
        await vm.LoadDocumentAsync(SmithPdf(add));
        vm.Search.IsSearchVisible = true;
        vm.Search.SearchText = text;
        await vm.RedactionReview.StartAsync();
        return vm;
    }

    [FixedAvaloniaFact]
    public async Task Review_ListsEveryMatchTicked_InPlaceOfTheResults()
    {
        var vm = await OpenAndReviewAsync();
        var review = vm.RedactionReview;

        review.IsListed.Should().BeTrue();
        review.Matches.Select(m => m.Match.PageNumber).Should().Equal(1, 1, 2, 3);
        review.Matches.Should().OnlyContain(m => m.IsTicked && m.Text == "Smith");
        review.MarkText.Should().Be("Mark 4");
        review.SearchedText.Should().Be("Only “Smith” was searched.");
        vm.ShowRedactionReview.Should().BeTrue();
        vm.ShowSearchResultsList.Should().BeFalse();
        vm.RedactionWorkflow.PendingCount.Should().Be(0, "a review marks nothing");
    }

    [FixedAvaloniaFact]
    public async Task UntickingOne_MarksTheRestAsOneGroup_AndSaysNothingIsRemovedYet()
    {
        var vm = await OpenAndReviewAsync();
        vm.RedactionReview.Matches[1].IsTicked = false;

        await vm.RedactionReview.MarkCommand.Execute();

        var group = vm.RedactionWorkflow.Entries.Should().ContainSingle().Which.Should().BeOfType<PendingRedactionGroup>().Subject;
        group.Title.Should().Be("Smith (3)");
        group.Marks.Select(m => m.PageNumber).Should().Equal(1, 2, 3);
        group.Marks[0].ContextText.Should().Contain("Dana Smith called");
        vm.OperationStatus.Should().Be("3 areas marked. Nothing is removed until you apply.");
        vm.Search.IsSearchVisible.Should().BeFalse();
        vm.IsRedactionMode.Should().BeFalse();
        vm.ShowPendingRedactionsPanel.Should().BeTrue("the marks can be reviewed and applied without redaction mode");
        vm.FileState.HasUnsavedChanges.Should().BeTrue();
    }

    [FixedAvaloniaFact]
    public async Task AGroup_IsRemovedOneMarkAtATime_OrWhole()
    {
        var vm = await OpenAndReviewAsync();
        await vm.RedactionReview.MarkCommand.Execute();
        var group = (PendingRedactionGroup)vm.RedactionWorkflow.Entries[0];

        await vm.RemovePendingRedactionCommand.Execute(group.Marks[0].Id);
        vm.RedactionWorkflow.Entries.Should().ContainSingle().Which.Should().BeSameAs(group);
        group.Marks.Should().HaveCount(3);

        await vm.RemovePendingRedactionGroupCommand.Execute(group);
        vm.RedactionWorkflow.PendingCount.Should().Be(0);
        vm.RedactionWorkflow.Entries.Should().BeEmpty();
        vm.ShowPendingRedactionsPanel.Should().BeFalse();
    }

    [FixedAvaloniaFact]
    public async Task ASecondSearch_AddsItsOwnGroup_AndTheSameSearchMarksNothingTwice()
    {
        var vm = await OpenAndReviewAsync();
        await vm.RedactionReview.MarkCommand.Execute();

        vm.Search.IsSearchVisible = true;
        vm.Search.SearchText = "Smith";
        await vm.RedactionReview.StartAsync();
        await vm.RedactionReview.MarkCommand.Execute();
        vm.RedactionWorkflow.PendingCount.Should().Be(4);

        vm.Search.IsSearchVisible = true;
        vm.Search.SearchText = "Dana";
        await vm.RedactionReview.StartAsync();
        await vm.RedactionReview.MarkCommand.Execute();
        vm.RedactionWorkflow.Entries.Cast<PendingRedactionGroup>().Select(g => g.Title).Should().Equal("Smith (4)", "Dana (1)");
    }

    [FixedAvaloniaFact]
    public async Task ARegularExpression_CannotBeReviewed_AndTheReasonIsGiven()
    {
        var vm = MainWindowViewModelTestFactory.Create();
        await vm.LoadDocumentAsync(SmithPdf());
        vm.Search.IsSearchVisible = true;
        vm.RedactionReview.StartDisabledReason.Should().Be("Search for the text first.");

        vm.Search.SearchText = "Sm.th";
        vm.Search.SearchUseRegex = true;

        vm.RedactionReview.CanStart.Should().BeFalse();
        vm.RedactionReview.StartDisabledReason.Should().Contain("regular expression");
    }

    [FixedAvaloniaFact]
    public async Task ChangingTheSearch_ClosesTheReview()
    {
        var vm = await OpenAndReviewAsync();

        vm.Search.SearchCaseSensitive = true;

        vm.RedactionReview.IsOpen.Should().BeFalse("the list was made by other rules");
        vm.ShowSearchResultsList.Should().BeTrue();
    }

    [FixedAvaloniaFact]
    public async Task TheReview_CountsBookmarksAndComments()
    {
        var vm = await OpenAndReviewAsync(add: document =>
        {
            document.AddOutlineItem("About Smith", 1);
            document.AddOutlineItem("Smith again", 2);
            document.AddTextAnnotation(2, new PdfRectangle(400, 600, 420, 620), "Ask Smith", author: "Ann");
        });

        vm.RedactionReview.MentionsText.Should().StartWith("Also in 2 bookmarks and 1 comment. These are cut when you apply");
    }

    [Fact]
    public void Mentions_AShortTermIsNotPromisedToBeCut()
    {
        RedactionReviewViewModel.Mentions(new CarrierMentions(1, 0, 0), new SearchTerm("Al"), RedactionOptions.Default, canMark: true)
            .Should().Be("Also in 1 bookmark. The text is too short to be cut there, so it may stay.");
        RedactionReviewViewModel.Mentions(new CarrierMentions(0, 1, 0), new SearchTerm("Smith"), RedactionOptions.Default, canMark: false)
            .Should().Be("Found only in 1 comment, which cannot be marked here.");
    }

    [Theory]
    [InlineData(new[] { 4 }, "4")]
    [InlineData(new[] { 1, 2 }, "1, 2")]
    [InlineData(new[] { 1, 3, 4, 5, 9 }, "1, 3–5, 9")]
    public void PageList_JoinsRuns(int[] pages, string expected) =>
        Excise.App.Services.RedactionReviewFinder.PageList(pages).Should().Be(expected);

    [Fact]
    public void ANote_ShowsItsPagesInTurn()
    {
        var note = new ReviewNote("pictures", [2, 5]);
        note.NextPage(1).Should().Be(2);
        note.NextPage(2).Should().Be(5);
        note.NextPage(5).Should().Be(2);
    }

    [FixedAvaloniaFact]
    public async Task MarkForRedaction_MarksTheOneResult()
    {
        var vm = MainWindowViewModelTestFactory.Create();
        await vm.LoadDocumentAsync(SmithPdf());
        await SearchAsync(vm, "Smith", results: 4);

        await vm.RedactionReview.MarkOneCommand.Execute(vm.Search.SearchMatches[1]);

        var mark = vm.RedactionWorkflow.PendingRedactions.Should().ContainSingle().Subject;
        mark.PageNumber.Should().Be(1);
        mark.ContextText.Should().Contain("Nobody saw Smith");
        vm.OperationStatus.Should().Be("1 area marked. Nothing is removed until you apply.");
    }

    [FixedAvaloniaFact]
    public async Task Keyboard_ArrowsMoveThePage_AndSpaceUnticks()
    {
        var vm = MainWindowViewModelTestFactory.Create();
        var window = _windows.Show(new MainWindow { DataContext = vm, Width = 1280, Height = 900 });
        await vm.LoadDocumentAsync(SmithPdf());
        await SearchAsync(vm, "Smith", results: 4, window);
        await vm.RedactionReview.StartCommand.Execute();
        (await UiWait.UntilAsync(() => window.FocusManager?.GetFocusedElement() is ListBoxItem, window))
            .Should().BeTrue("the keyboard is in the list when it is ready");

        window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);

        vm.RedactionReview.Selected.Should().BeSameAs(vm.RedactionReview.Matches[2]);
        vm.RedactionReview.Matches.Select(m => m.IsTicked).Should().Equal(true, true, false, true);
        (await UiWait.UntilAsync(() => vm.CurrentPageIndex == 1, window)).Should().BeTrue("the page follows");
    }

    [FixedAvaloniaFact]
    public async Task Marks_FollowTheirPage()
    {
        var vm = await OpenAndReviewAsync();
        await vm.RedactionReview.MarkCommand.Execute();

        vm.CurrentPageIndex = 0;
        await vm.PageOrganization.RemovePagesCommand.Execute();

        var group = (PendingRedactionGroup)vm.RedactionWorkflow.Entries[0];
        (await UiWait.UntilAsync(() => group.Marks.Count(m => m.IsOnRemovedPage) == 2)).Should().BeTrue();
        group.Marks.Where(m => !m.IsOnRemovedPage).Select(m => m.PageNumber).Should().Equal(1, 2);
    }
}
