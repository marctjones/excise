using System.Collections.ObjectModel;
using System.Reactive.Linq;
using AwesomeAssertions;
using Avalonia.Controls;
using Avalonia.Threading;
using Excise.App.Models;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// The search results panel is a virtualizing ListBox (#2470, #2472). Before, a 400-page document
/// searched for "the" (36,000 matches) built 36,000 rows and took 71-82 s to show the list; with
/// the ListBox it builds a screenful and takes about 3 s, nearly all of it the search itself.
/// </summary>
[Collection("AvaloniaTests")]
public class SearchResultsListTests
{
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task TwentyThousandMatches_RealizeOnlyTheVisibleRows()
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-search-list-{Guid.NewGuid():N}.pdf");
        TestPdfGenerator.CreateMultiPagePdf(path, pageCount: 4);
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        try
        {
            await vm.LoadDocumentAsync(path);
            vm.Search.IsSearchVisible = true;
            // All on the last page, so the viewer (on page 1) draws no highlights: this measures the list.
            vm.Search.SearchMatches = Matches(20_000, pageCount: 1, firstPage: 3);
            vm.Search.CurrentSearchMatchIndex = 0;
            await SettleAsync(window);

            var list = window.FindControl<ListBox>("SearchResultsList")!;
            list.IsEffectivelyVisible.Should().BeTrue();
            list.GetRealizedContainers().Should().NotBeEmpty()
                .And.HaveCountLessThan(40, "a 900 DIP panel shows a screenful of results, not 20,000 rows (#2470)");
        }
        finally
        {
            window.Close();
            await vm.CloseDocumentCommand.Execute();
            TestPdfGenerator.CleanupTestFile(path);
        }
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Selection_FollowsFindNext_AndChoosingARow_JumpsToItsPage()
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-search-list-{Guid.NewGuid():N}.pdf");
        TestPdfGenerator.CreateMultiPagePdf(path, pageCount: 4);
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        try
        {
            await vm.LoadDocumentAsync(path);
            vm.Search.IsSearchVisible = true;
            vm.Search.SearchMatches = Matches(8, pageCount: 4);
            vm.Search.CurrentSearchMatchIndex = 0;
            await SettleAsync(window);
            var list = window.FindControl<ListBox>("SearchResultsList")!;
            list.SelectedIndex.Should().Be(0);

            await vm.Search.FindNextCommand!.Execute();
            await SettleAsync(window);
            list.SelectedIndex.Should().Be(1, "Find Next moves the list's selection with the viewer");

            list.SelectedIndex = 6;
            await SettleAsync(window);
            vm.Search.CurrentSearchMatchIndex.Should().Be(6, "choosing a row makes it the current match");
            vm.CurrentPageIndex.Should().Be(vm.Search.SearchMatches[6].PageIndex, "choosing a row jumps to its page");

            vm.Search.ClearSearch();
            await SettleAsync(window);
            list.SelectedItem.Should().BeNull();
        }
        finally
        {
            window.Close();
            await vm.CloseDocumentCommand.Execute();
            TestPdfGenerator.CleanupTestFile(path);
        }
    }

    [Fact]
    public void ARow_IsAnnouncedWithItsTextPageAndContext() =>
        new SearchMatch { PageIndex = 2, MatchedText = "the", Context = "over the hill" }
            .AccessibleName.Should().Be("the, page 3: over the hill");

    private static ObservableCollection<SearchMatch> Matches(int count, int pageCount, int firstPage = 0) =>
        new(Enumerable.Range(0, count).Select(i => new SearchMatch
        {
            PageIndex = firstPage + i * pageCount / count,
            MatchedText = "the",
            Context = $"match {i} of the text",
            X = 10,
            Y = 10,
            Width = 20,
            Height = 10,
        }));

    private static async Task SettleAsync(Window window)
    {
        for (var pass = 0; pass < 3; pass++)
        {
            window.UpdateLayout();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }
    }
}
