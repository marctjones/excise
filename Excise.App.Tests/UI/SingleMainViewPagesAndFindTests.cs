using System;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.SingleView;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.Avalonia.Controls;
using Excise.Objects.Primitives;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>The Pages panel and Find where there is one screen and no windows, as on Android (#2692).</summary>
[Collection("AvaloniaTests")]
public sealed class SingleMainViewPagesAndFindTests : IDisposable
{
    public void Dispose() => File.Delete(AppPaths.BookmarksPath);

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ThePagesPanel_GoesToAPage_AHeading_ABookmarkAndAComment()
    {
        var (window, view, vm) = await SingleMainViewTests.OpenAsync(path => QaFixturePdf.Write(path));
        vm.CurrentPageIndex = 4;
        await vm.BookmarksPane.ToggleCurrentPageCommand.Execute();
        vm.CurrentPageIndex = 1;
        await vm.AnnotationGestures.AddStickyNoteAnnotationAsync("Check this with the landlord");
        vm.CurrentPageIndex = 0;

        await GoAsync("Thumbnails", "Page 4", page: 4);
        await GoAsync("Outline", "Chapter 1  p.3", page: 3);
        await GoAsync("Bookmarks", vm.BookmarksPane.Rows.Single().AutomationName, page: 5);
        await GoAsync("Comments", vm.CommentsPane.Rows.Single().AutomationName, page: 2);
        (await UiWait.UntilAsync(() => MarksOnScreen(view) == 1, window)).Should().BeTrue("the comment is marked on its page");

        // The same one again, after the reader has gone elsewhere.
        vm.CurrentPageIndex = 5;
        await GoAsync("Comments", vm.CommentsPane.Rows.Single().AutomationName, page: 2);
        window.Close();

        async Task GoAsync(string tab, string entry, int page)
        {
            view.Bars.IsVisible = true;
            await TapAsync(window, () => ButtonWith(view.BottomBar, "Pages"));
            await TapAsync(window, () => view.Panels.GetVisualDescendants().OfType<TabStripItem>().SingleOrDefault(t => t.Content is string name && name == tab));
            await TapAsync(window, () => Named(view.Panels, entry));
            (await UiWait.UntilAsync(() => vm.CurrentPageIndex == page - 1, window)).Should().BeTrue($"{entry} is on page {page}");
            view.Panels.IsVisible.Should().BeFalse();
            view.Bars.IsVisible.Should().BeFalse("the bars would cover part of the page gone to");
        }
    }

    /// <summary>
    /// The last two pages are wholly in view together. The page gone to is the one counted and bookmarked, and
    /// not the one above it.
    /// </summary>
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task TheLastThumbnail_BringsTheLastPageOntoTheScreen()
    {
        var (window, view, vm) = await SingleMainViewTests.OpenAsync(path => QaFixturePdf.Write(path));
        await TapAsync(window, () => ButtonWith(view.BottomBar, "Pages"));
        await TapAsync(window, () => Named(view.Panels, "Page 6"));
        Rect? last = null;
        (await UiWait.UntilAsync(() =>
        {
            last = view.Viewer.GetViewerPositionForPageRect(6, new PdfRectangle(72, 72, 540, 720));
            return last is { } at && at.Top >= 0 && at.Bottom <= view.Viewer.Bounds.Height;
        }, window)).Should().BeTrue($"all of the last page is on the screen; it is at {last}, the screen is {view.Viewer.Bounds}");
        view.Viewer.GetViewerPositionForPageRect(5, vm.PdfCoreDocument!.GetPage(5).EffectiveCropBox)!.Value.Top
            .Should().BeGreaterThanOrEqualTo(-1, "all of the page above is on the screen too, or this tests nothing");
        await UiWait.UntilAsync(() => false, window, TimeSpan.FromMilliseconds(300));
        vm.DisplayPageNumber.Should().Be(6);
        view.Viewer.MostVisiblePage.Should().Be(6, "Bookmark This Page asks for this one");
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ThePagesPanel_ClosesWhenItIsDraggedDown_AndOnBack()
    {
        var (window, view, vm) = await SingleMainViewTests.OpenAsync(path => TestPdfGenerator.CreateMultiPagePdf(path, pageCount: 40));
        vm.CurrentPageIndex = 30;
        await TapAsync(window, () => ButtonWith(view.BottomBar, "Pages"));
        (await UiWait.UntilAsync(() => Named(view.Panels, "Page 31, current page") is { } current && OnScreen(current, window), window))
            .Should().BeTrue("it opens at the page being read");
        view.Panels.GetVisualDescendants().OfType<Image>().Count().Should().BeLessThan(40, "only what is on screen is made");

        Drag(window, view.Panels.GetVisualDescendants().OfType<SheetHandle>().Single(), 30);
        view.Panels.IsVisible.Should().BeTrue("a small slip is not a swipe");
        Drag(window, view.Panels.GetVisualDescendants().OfType<SheetHandle>().Single(), 200);
        view.Panels.IsVisible.Should().BeFalse();

        await TapAsync(window, () => ButtonWith(view.BottomBar, "Pages"));
        SingleMainViewTests.PressBack(window).Should().BeTrue();
        view.Panels.IsVisible.Should().BeFalse();
        vm.IsDocumentLoaded.Should().BeTrue();
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Find_ListsTheMatches_ShowsEachBetweenTheFieldAndTheList_AndBackClosesIt()
    {
        var (window, view, vm) = await SingleMainViewTests.OpenAsync(path => QaFixturePdf.Write(path));
        await TapAsync(window, () => ButtonWith(view.BottomBar, "Find"));
        (await UiWait.UntilAsync(() => view.Find.SearchBox.IsFocused, window)).Should().BeTrue();
        view.BottomBar.IsVisible.Should().BeFalse();

        window.KeyTextInput(QaFixturePdf.SearchWord);
        (await UiWait.UntilAsync(() => vm.Search.SearchMatches.Count == 4 && vm.CurrentPageIndex == 1, window)).Should().BeTrue();
        view.Find.ResultText.Text.Should().Be("1 of 4");
        vm.Search.SearchMatches.Should().OnlyContain(m => m.ContextMatch == m.MatchedText);
        await MatchIsInSightAsync();

        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        vm.Search.CurrentSearchMatchIndex.Should().Be(1);
        view.Find.SearchBox.IsFocused.Should().BeFalse("the keyboard goes away and leaves the page more room");
        await MatchIsInSightAsync();

        await TapAsync(window, () => Named(view.Find, "Next match"));
        vm.Search.CurrentSearchMatchIndex.Should().Be(2);
        await MatchIsInSightAsync();
        await TapAsync(window, () => view.Find.Matches.ContainerFromIndex(3));
        vm.Search.CurrentSearchMatchIndex.Should().Be(3);
        (await UiWait.UntilAsync(() => vm.CurrentPageIndex == 5, window)).Should().BeTrue();
        await MatchIsInSightAsync();

        var list = view.Find.List.Bounds.Height;
        Drag(window, view.Find.Handle, 100);
        await UiWait.UntilAsync(() => false, window, TimeSpan.FromMilliseconds(100));
        view.Find.List.Bounds.Height.Should().BeApproximately(list - 100, 1, "the list was dragged down");
        view.Viewer.Margin.Bottom.Should().BeApproximately(list - 100, 1, "and the page has the room");

        await TapAsync(window, () => ButtonWith(view.Find, "Options"));
        await TapAsync(window, () => Named(view.Panels, "Whole words"));
        vm.Search.SearchWholeWords.Should().BeTrue();
        SingleMainViewTests.PressBack(window).Should().BeTrue();
        view.Panels.IsVisible.Should().BeFalse();
        view.Find.IsVisible.Should().BeTrue("one press closes one thing");

        SingleMainViewTests.PressBack(window).Should().BeTrue();
        await UiWait.UntilAsync(() => MarksOnScreen(view) == 0, window);
        view.Find.IsVisible.Should().BeFalse();
        view.Viewer.Margin.Should().Be(default(Thickness));
        view.Bars.IsVisible.Should().BeFalse("the title would cover the match just read");
        MarksOnScreen(view).Should().Be(0);
        vm.IsDocumentLoaded.Should().BeTrue();
        window.Close();

        async Task MatchIsInSightAsync()
        {
            (await UiWait.UntilAsync(() =>
            {
                if (vm.Search.SelectedSearchMatch is not { } match)
                    return false;
                var area = new PdfRectangle(match.X, match.Y, match.X + match.Width, match.Y + match.Height);
                if (view.Viewer.GetViewerPositionForPageRect(match.PageNumber, area) is not { } at)
                    return false;
                var top = view.Viewer.TranslatePoint(at.TopLeft, view)!.Value.Y;
                return top >= view.Find.Bar.Bounds.Bottom - 1 && top + at.Height <= view.Find.List.Bounds.Top + 1;
            }, window)).Should().BeTrue($"match {vm.Search.CurrentSearchMatchIndex + 1} is between the field and the list");
        }
    }

    /// <summary>The single-page view lays its marks out once, so they are made again for the turned page.</summary>
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task TurningTheView_TurnsTheMarkOnTheMatch()
    {
        var (window, view, vm) = await SingleMainViewTests.OpenAsync(
            path => TestPdfGenerator.CreateTextOnlyPdf(path, "The tenant pays the consideration"));
        vm.PageLayout.ViewMode = PdfViewMode.SinglePage;
        vm.Search.SearchText = "consideration";
        vm.Search.FindNow();
        IReadOnlyList<PdfSearchHighlight> Found() => view.Viewer.PageSlot()?.SearchRects ?? [];
        (await UiWait.UntilAsync(() => Found().Count == 1, window)).Should().BeTrue();
        Found()[0].Width.Should().BeGreaterThan(Found()[0].Height);

        await vm.ViewTurn.RotateViewRightCommand.Execute();

        (await UiWait.UntilAsync(() => Found() is [var word] && word.Height > word.Width, window))
            .Should().BeTrue("the word runs down the page now");
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task FindInTheSelectionMenu_LooksForTheSelectedWord()
    {
        var (window, view, vm) = await SingleMainViewTests.OpenAsync(
            path => TestPdfGenerator.CreateTextOnlyPdf(path, "Tenant shall pay the rent and shall not sublet"));
        var letter = vm.PdfCoreDocument!.GetPage(1).Letters[8].GlyphRectangle; // the h of "shall"
        var at = view.Viewer.TranslatePoint(view.Viewer.GetViewerPositionForPageRect(1, letter)!.Value.Center, window)!.Value;
        var finger = window.TouchBegin(at);
        (await UiWait.UntilAsync(() => vm.TextSelection.Text == "shall", window)).Should().BeTrue();
        window.TouchEnd(finger, at);

        await TapAsync(window, () => ButtonWith(view.SelectionMenu, "Find"));
        (await UiWait.UntilAsync(() => vm.Search.SearchMatches.Count == 2, window)).Should().BeTrue();
        view.Find.SearchBox.Text.Should().Be("shall");
        view.SelectionMenu.IsVisible.Should().BeFalse();
        window.Close();
    }

    [Fact]
    public void TheOutline_IsAFlatList_WithTheFirstEntryOnThePageReachedMarked()
    {
        OutlineNode Node(string title, int? page, params OutlineNode[] children) => new(title, page, [.. children]);
        var rows = PagesSheet.OutlineRows(
            [Node("One", 1, Node("One A", 3), Node("One B", 3)), Node("Loose", null), Node("Two", 9)], currentPage: 5);

        rows.Select(r => (r.Node.Title, r.Depth)).Should().Equal(("One", 0), ("One A", 1), ("One B", 1), ("Loose", 0), ("Two", 0));
        rows.Single(r => r.IsCurrent).Node.Title.Should().Be("One A");
        PagesSheet.OutlineRows([Node("Later", 9)], currentPage: 5).Should().NotContain(r => r.IsCurrent);
        PagesSheet.OutlineRows([], currentPage: 1).Should().BeEmpty();
    }

    private static int MarksOnScreen(SingleMainView view) =>
        view.Viewer.GetVisualDescendants().OfType<SearchHighlightLayer>()
            .Where(layer => layer.IsEffectivelyVisible).Sum(layer => layer.Highlights?.Count ?? 0);

    internal static Button? ButtonWith(Visual parent, string content) =>
        parent.GetVisualDescendants().OfType<Button>().SingleOrDefault(b => b.Content is string text && text == content);

    internal static Control? Named(Visual parent, string name) =>
        parent.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c is Button && c.IsEffectivelyVisible && AutomationProperties.GetName(c) == name);

    private static bool OnScreen(Control control, Window window) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window) is { } at
        && new Rect(window.ClientSize).Contains(at);

    internal static async Task TapAsync(Window window, Func<Control?> find)
    {
        (await UiWait.UntilAsync(() => find() is { IsEffectivelyVisible: true, Bounds.Height: > 0 } shown && OnScreen(shown, window), window))
            .Should().BeTrue("there is something to tap");
        var control = find()!;
        var at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.TouchEnd(window.TouchBegin(at), at);
        await KeyboardTestHelpers.FlushDispatcherAsync();
    }

    private static void Drag(Window window, Control handle, double down)
    {
        var at = handle.TranslatePoint(new Point(handle.Bounds.Width / 2, handle.Bounds.Height / 2), window)!.Value;
        var finger = window.TouchBegin(at);
        window.TouchMove(finger, at + new Vector(0, down / 2));
        window.TouchMove(finger, at + new Vector(0, down));
        window.TouchEnd(finger, at + new Vector(0, down));
    }
}
