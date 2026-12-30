using System;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.VisualTree;
using Excise.App.Models;
using Excise.App.SingleView;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.Content;
using Excise.Core.Document;
using Excise.Drawing;
using Excise.Forms;
using Excise.Objects.Primitives;
using Xunit;
using static Excise.App.Tests.UI.SingleMainViewPagesAndFindTests;

namespace Excise.App.Tests.UI;

/// <summary>The phone held sideways (#2696): the buttons down the right edge, a panel beside the page.</summary>
[Collection("AvaloniaTests")]
public sealed class SingleMainViewSidewaysTests : IDisposable
{
    public void Dispose() => System.IO.File.Delete(Services.AppPaths.BookmarksPath);

    private static async Task TurnAsync(Window window, SingleMainView view, bool sideways)
    {
        (window.Width, window.Height) = sideways ? (924, 412) : (412, 860);
        (await UiWait.UntilAsync(() => view.SideBar.IsVisible == sideways, window)).Should().BeTrue();
        await SettleAsync(window);
    }

    private static Task SettleAsync(Window window) =>
        UiWait.UntilAsync(() => false, window, TimeSpan.FromMilliseconds(300));

    /// <summary>Where the page's part of the screen begins and ends, from left to right.</summary>
    private static (double Left, double Right) PageArea(SingleMainView view) => (view.Viewer.Bounds.Left, view.Viewer.Bounds.Right);

    /// <summary>How far from the top of page <paramref name="page"/> the top of the screen is, in points.</summary>
    private static double Reached(SingleMainView view, int page)
    {
        var whole = view.Viewer.GetViewerPositionForPageRect(page, new PdfRectangle(0, 0, 612, 792))!.Value;
        return -whole.Top / whole.Height * 792;
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task TheButtonsAreAtTheRight_NothingCoversThePage_AndTurningKeepsThePlace()
    {
        var (window, view, vm) = await SingleMainViewTests.OpenAsync(path =>
        {
            using var document = PdfDocument.CreateNew();
            for (var i = 0; i < 12; i++)
            {
                using var g = document.Pages.AddBlank().GetGraphics();
                for (var y = 720; y > 72; y -= 14)
                    g.DrawLine(72, y, 540, y, new PdfPen(PdfColor.Black, 1));
            }
            document.Save(path);
        });
        await vm.Navigation.GoToPageCommand.Execute(7);
        await SettleAsync(window);
        view.Viewer.ContinuousPart.ContinuousScrollViewer.Offset += new Vector(0, 150);
        await SettleAsync(window);
        var place = Reached(view, 8);
        place.Should().BeGreaterThan(50);

        for (var turn = 0; turn < 4; turn++)
        {
            await TurnAsync(window, view, sideways: true);
            view.TopBar.IsEffectivelyVisible.Should().BeFalse();
            view.BottomBar.IsEffectivelyVisible.Should().BeFalse();
            PageArea(view).Should().Be((0, 924 - 84));
            view.PageNumber.IsVisible.Should().BeTrue();
            var text = view.Viewer.GetViewerPositionForPageRect(8, new PdfRectangle(72, 300, 540, 310))!.Value;
            text.Left.Should().BeInRange(6, 16, "the page still fills its room without the margins");
            text.Right.Should().BeInRange(840 - 16, 840 - 6);
            Reached(view, 8).Should().BeApproximately(place, 8, $"turn {turn}");

            await TurnAsync(window, view, sideways: false);
            view.TopBar.IsEffectivelyVisible.Should().BeTrue();
            PageArea(view).Should().Be((0, 412));
            Reached(view, 8).Should().BeApproximately(place, 8, $"turn {turn}");
        }

        await TurnAsync(window, view, sideways: true);
        window.TouchEnd(window.TouchBegin(new Point(400, 200)), new Point(400, 200));
        await UiWait.UntilAsync(() => false, window, TimeSpan.FromSeconds(1));
        view.SideBar.IsVisible.Should().BeTrue("a tap has nothing to hide");
        await TurnAsync(window, view, sideways: false);
        view.Bars.IsVisible.Should().BeTrue();
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Pages_StaysOpenBesideThePage_AndKeepsUpWithIt()
    {
        var (window, view, vm) = await SingleMainViewTests.OpenAsync(path => QaFixturePdf.Write(path));
        await TurnAsync(window, view, sideways: true);
        await TapAsync(window, () => view.SidePagesButton);
        view.PagesPane.IsVisible.Should().BeTrue();
        PageArea(view).Left.Should().Be(view.PagesPane.Bounds.Right);
        view.Panels.IsVisible.Should().BeFalse();

        await TapAsync(window, () => Named(view.PagesPane, "Page 4"));
        (await UiWait.UntilAsync(() => vm.CurrentPageIndex == 3, window)).Should().BeTrue();
        view.PagesPane.IsVisible.Should().BeTrue();

        var pages = (PagesSheet)view.PagesPane.Child!;
        string? Marked() => pages.Outline.Items.OfType<OutlineRow>().SingleOrDefault(row => row.IsCurrent)?.Node.Title;
        var before = Marked();
        vm.CurrentPageIndex = 0;
        (await UiWait.UntilAsync(() => Marked() != before, window)).Should().BeTrue("the outline follows the reader");

        pages.Tabs.SelectedIndex = 2;
        pages.NoBookmarks.IsVisible.Should().BeTrue();
        await vm.BookmarksPane.ToggleCurrentPageCommand.Execute();
        (await UiWait.UntilAsync(() => pages.Bookmarks.ItemCount == 1 && !pages.NoBookmarks.IsVisible, window)).Should().BeTrue();

        // Upright there is no room for it. Sideways again it is back, on the same tab.
        await TurnAsync(window, view, sideways: false);
        view.PagesPane.IsVisible.Should().BeFalse();
        await TurnAsync(window, view, sideways: true);
        ((PagesSheet)view.PagesPane.Child!).SelectedTab.Should().Be(2);

        SingleMainViewTests.PressBack(window).Should().BeTrue();
        view.PagesPane.IsVisible.Should().BeFalse();
        vm.IsDocumentLoaded.Should().BeTrue("one press closes one thing");

        // The panel over the page upright becomes the one beside it.
        await TurnAsync(window, view, sideways: false);
        await TapAsync(window, () => ButtonWith(view.BottomBar, "Pages"));
        await TurnAsync(window, view, sideways: true);
        view.Panels.IsVisible.Should().BeFalse();
        view.PagesPane.IsVisible.Should().BeTrue();
        await TapAsync(window, () => view.SidePagesButton);
        view.PagesPane.IsVisible.Should().BeFalse();
        PageArea(view).Left.Should().Be(0);
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Find_IsBesideThePage_InPlaceOfPages()
    {
        var (window, view, vm) = await SingleMainViewTests.OpenAsync(path => QaFixturePdf.Write(path));
        await TurnAsync(window, view, sideways: true);
        await TapAsync(window, () => view.SidePagesButton);
        await TapAsync(window, () => view.SideFindButton);
        (await UiWait.UntilAsync(() => view.Find.SearchBox.IsFocused, window)).Should().BeTrue();
        view.PagesPane.IsVisible.Should().BeFalse();
        view.SideBar.IsVisible.Should().BeTrue();

        window.KeyTextInput(QaFixturePdf.SearchWord);
        (await UiWait.UntilAsync(() => vm.Search.SearchMatches.Count == 4, window)).Should().BeTrue();
        await TapAsync(window, () => view.Find.Matches.ContainerFromIndex(1));
        await InSightAsync();
        PageArea(view).Should().Be((view.Find.Bounds.Right, 924 - 84));
        view.Find.List.Bounds.Bottom.Should().BeApproximately(412, 1);

        await TurnAsync(window, view, sideways: false);
        view.Find.Bounds.Width.Should().Be(412);
        view.Find.Handle.IsVisible.Should().BeTrue();
        view.Viewer.Margin.Should().Be(view.Find.Covered);
        view.Viewer.Margin.Bottom.Should().BeGreaterThan(100);
        await TurnAsync(window, view, sideways: true);

        await TapAsync(window, () => view.SideFindButton);
        view.Find.IsVisible.Should().BeFalse();
        PageArea(view).Left.Should().Be(0);
        window.Close();

        async Task InSightAsync() => (await UiWait.UntilAsync(() =>
        {
            var match = vm.Search.SelectedSearchMatch!;
            var area = new PdfRectangle(match.X, match.Y, match.X + match.Width, match.Y + match.Height);
            return view.Viewer.GetViewerPositionForPageRect(match.PageNumber, area) is { } at
                && new Rect(view.Viewer.Bounds.Size).Contains(at);
        }, window)).Should().BeTrue("the match is on the page's part of the screen");
    }

    [FixedAvaloniaTheory(Timeout = 60000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FillingIn_LeavesThePageAndItsBar_AndDoneBringsTheRestBack(bool pagesOpen)
    {
        var (window, view, vm) = await SingleMainViewTests.OpenAsync(path =>
        {
            using var document = PdfDocument.CreateNew();
            for (var page = 1; page <= 3; page++)
            {
                using (var g = document.Pages.AddBlank().GetGraphics())
                    g.DrawLine(72, 700, 540, 700, new PdfPen(PdfColor.Black, 1));
                document.AddTextField(page, new PdfRectangle(72, 600, 300, 620), "a" + page);
                document.AddTextField(page, new PdfRectangle(320, 600, 540, 620), "b" + page);
            }
            document.Save(path);
        });
        TextBox? Focused() => window.FocusManager?.GetFocusedElement() as TextBox;
        string? Field() => (Focused()?.Tag as PdfField)?.FullName;
        await TurnAsync(window, view, sideways: true);
        if (pagesOpen)
            await TapAsync(window, () => view.SidePagesButton);
        await vm.Navigation.GoToPageCommand.Execute(1);
        await SettleAsync(window);
        var (area, zoom) = (PageArea(view), vm.ZoomLevel);

        // Android puts the keyboard away when nothing to type in has the focus, if only for a moment.
        var (typing, lost) = (false, 0);
        window.AddHandler(InputElement.GotFocusEvent, (_, e) =>
        {
            if (typing && e.OldFocusedElement is not TextBox)
                lost++;
            typing = e.NewFocusedElement is TextBox;
        }, global::Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        var at = view.Viewer.TranslatePoint(
            view.Viewer.GetViewerPositionForPageRect(2, new PdfRectangle(320, 600, 540, 620))!.Value.Center, window)!.Value;
        window.TouchEnd(window.TouchBegin(at), at);
        (await UiWait.UntilAsync(() => view.FormBar.IsVisible && Field() == "b2", window)).Should().BeTrue();
        await UiWait.UntilAsync(() => false, window, TimeSpan.FromSeconds(1));
        Field().Should().Be("b2");
        lost.Should().Be(0);
        view.SideBar.IsVisible.Should().BeFalse();
        view.PagesPane.IsVisible.Should().BeFalse();
        view.TopBar.IsEffectivelyVisible.Should().BeFalse();
        PageArea(view).Should().Be((0, 924));
        InSight();

        window.KeyTextInput("Ellis");
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        (await UiWait.UntilAsync(() => Field() == "a3", window)).Should().BeTrue();
        await SettleAsync(window);
        InSight();
        lost.Should().Be(0);

        await TapAsync(window, () => ButtonWith(view.FormBar, "Done"));
        await SettleAsync(window);
        view.FormBar.IsVisible.Should().BeFalse();
        view.PagesPane.IsVisible.Should().Be(pagesOpen);
        PageArea(view).Should().Be(area);
        vm.ZoomLevel.Should().BeApproximately(zoom, 0.001);
        vm.PdfCoreDocument!.GetAcroForm()!.FindField("b2")!.Value.Should().Be("Ellis");
        view.SideBar.GetVisualDescendants().OfType<Button>().Single(b => b.Content is "Save").IsVisible.Should().BeTrue();
        window.Close();

        void InSight()
        {
            var box = Focused()!;
            var corner = box.TranslatePoint(default, view)!.Value;
            new Rect(0, 0, 925, view.FormBar.Bounds.Top + 1).Contains(new Rect(corner, box.Bounds.Size)).Should().BeTrue($"the field is at {corner}");
        }
    }

    /// <summary>What a phone held sideways leaves over its keyboard.</summary>
    [FixedAvaloniaTheory(Timeout = 60000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADialogOverTheKeyboard_ShowsItsFieldAndItsButtons(bool addsText)
    {
        var (window, view, vm) = await SingleMainViewTests.OpenAsync(path =>
        {
            using var document = PdfDocument.CreateNew();
            document.Pages.AddBlank();
            document.Save(path);
        });
        window.Styles.Add(new StyleInclude(new Uri("avares://Excise.App.Shared/"))
        { Source = new Uri("avares://Excise.App.Shared/Styles/Controls.axaml") });
        Control panel = addsText ? new AddTextPanel() : new GoToPagePanel(vm.Navigation, 4);
        _ = view.Panels.CreateDialog("A title", panel).ShowAsync<object?>();
        await SettleAsync(window);
        TextBlock Title() => view.Panels.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "A title");
        Title().IsVisible.Should().BeTrue();

        (window.Width, window.Height) = (924, 160);
        await SettleAsync(window);
        Title().IsVisible.Should().BeFalse();
        var box = InView(panel.GetVisualDescendants().OfType<TextBox>().Single());
        var button = InView(panel.GetVisualDescendants().OfType<Button>().Single(b => b.IsVisible && b.Content is "Cancel"));
        box.Height.Should().BeGreaterThanOrEqualTo(48);
        box.Bottom.Should().BeLessThanOrEqualTo(button.Top);
        button.Bottom.Should().BeLessThanOrEqualTo(160);
        window.Close();

        Rect InView(Control control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
    }
}
