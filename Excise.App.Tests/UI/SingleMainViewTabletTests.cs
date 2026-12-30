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
using Excise.App.Services.Host;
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

/// <summary>On a tablet (#2681): one bar at the top that stays, and panels beside the page.</summary>
[Collection("AvaloniaTests")]
public sealed class SingleMainViewTabletTests : IDisposable
{
    private const double Bar = 57;

    public void Dispose()
    {
        System.IO.File.Delete(Services.AppPaths.BookmarksPath);
        new FileSettingsStore().Update(settings =>
        {
            settings.TabletPaneOpen = settings.TwoPageView = false;
            settings.TabletPaneWidth = null;
        });
    }

    private static async Task ResizeAsync(Window window, double width, double height)
    {
        (window.Width, window.Height) = (width, height);
        await SettleAsync(window);
    }

    private static Task SettleAsync(Window window) =>
        UiWait.UntilAsync(() => false, window, TimeSpan.FromMilliseconds(300));

    [FixedAvaloniaTheory(Timeout = 60000)]
    [InlineData(800, 1200)]
    [InlineData(1280, 700)]
    public async Task TheBarStays_AndThePageHasTheRest(double width, double height)
    {
        var (window, view, vm) = await SingleMainViewTests.OpenAsync(path => QaFixturePdf.Write(path));
        await ResizeAsync(window, width, height);
        view.Viewer.Bounds.Should().Be(new Rect(0, Bar, width, height - Bar));
        view.TabletBar.IsEffectivelyVisible.Should().BeTrue();
        view.TopBar.IsEffectivelyVisible.Should().BeFalse();
        view.BottomBar.IsEffectivelyVisible.Should().BeFalse();
        view.SideBar.IsVisible.Should().BeFalse();
        view.PageNumber.IsVisible.Should().BeFalse("the bar has it");

        var margin = new Point(width - 20, height - 20);
        window.TouchEnd(window.TouchBegin(margin), margin);
        await UiWait.UntilAsync(() => false, window, TimeSpan.FromSeconds(1));
        view.TabletBar.IsEffectivelyVisible.Should().BeTrue();

        await TapAsync(window, () => view.TabletPagesButton);
        view.PagesPane.Bounds.Top.Should().Be(Bar);
        view.Viewer.Bounds.Should().Be(new Rect(view.PagesPane.Width, Bar, width - view.PagesPane.Width, height - Bar));
        await TapAsync(window, () => Named(view.PagesPane, "Page 4"));
        (await UiWait.UntilAsync(() => vm.CurrentPageIndex == 3, window)).Should().BeTrue();

        await TapAsync(window, () => view.TabletFindButton);
        view.PagesPane.IsVisible.Should().BeFalse();
        view.Find.Bounds.Top.Should().Be(Bar);
        view.TabletBar.IsEffectivelyVisible.Should().BeTrue();
        view.Viewer.Bounds.Left.Should().Be(view.Find.Bounds.Right);
        await TapAsync(window, () => view.TabletFindButton);
        view.Find.IsVisible.Should().BeFalse();
        view.PagesPane.IsVisible.Should().BeTrue("Find only took its place");
        await TapAsync(window, () => view.TabletPagesButton);
        view.Viewer.Bounds.Left.Should().Be(0);
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ANarrowHalfOfTheScreen_IsLikeAPhone_AndAnOpenPanelMovesAlong()
    {
        var (window, view, _) = await SingleMainViewTests.OpenAsync(path => QaFixturePdf.Write(path));
        await ResizeAsync(window, 1280, 700);
        await TapAsync(window, () => view.TabletBar.GetVisualDescendants().OfType<Button>()
            .Single(b => global::Avalonia.Automation.AutomationProperties.GetName(b) == "More"));
        await SettleAsync(window);
        Border Card() => view.Panels.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("panel"));
        Rect OnScreen() => new(Card().TranslatePoint(default, view)!.Value, Card().Bounds.Size);
        OnScreen().Top.Should().Be(Bar + 8);
        OnScreen().Right.Should().Be(1280 - 8);
        OnScreen().Bottom.Should().BeLessThanOrEqualTo(700 - 8);

        await ResizeAsync(window, 412, 700);
        view.TabletBar.IsVisible.Should().BeFalse();
        view.TopBar.IsEffectivelyVisible.Should().BeTrue();
        view.BottomBar.IsEffectivelyVisible.Should().BeTrue();
        OnScreen().Bottom.Should().Be(700);
        OnScreen().Width.Should().Be(412);
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task AFormIsFilledIn_WithPagesStillOpen()
    {
        var (window, view, vm) = await SingleMainViewTests.OpenAsync(path =>
        {
            using var document = PdfDocument.CreateNew();
            using (var g = document.Pages.AddBlank().GetGraphics())
                g.DrawLine(72, 700, 540, 700, new PdfPen(PdfColor.Black, 1));
            document.AddTextField(1, new PdfRectangle(72, 600, 300, 620), "name");
            document.Save(path);
        });
        await ResizeAsync(window, 1280, 700);
        await TapAsync(window, () => view.TabletPagesButton);
        await SettleAsync(window);
        var zoom = vm.ZoomLevel;
        view.Viewer.GetVisualDescendants().OfType<TextBox>().First(b => b.IsEffectivelyVisible).Focus();
        (await UiWait.UntilAsync(() => view.FormBar.IsVisible, window)).Should().BeTrue();
        await SettleAsync(window);
        view.PagesPane.IsVisible.Should().BeTrue();
        view.TabletBar.IsEffectivelyVisible.Should().BeTrue();
        view.PagesPane.Bounds.Bottom.Should().Be(view.FormBar.Bounds.Top);
        view.Viewer.Bounds.Bottom.Should().Be(view.FormBar.Bounds.Top);
        view.Viewer.Bounds.Left.Should().Be(view.PagesPane.Width);

        await TapAsync(window, () => ButtonWith(view.FormBar, "Done"));
        await SettleAsync(window);
        view.FormBar.IsVisible.Should().BeFalse();
        view.Viewer.Bounds.Bottom.Should().Be(700);
        vm.ZoomLevel.Should().BeApproximately(zoom, 0.001);
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ThePanel_KeepsItsWidth_AndIsOpenForTheNextDocument()
    {
        var (window, view, _) = await SingleMainViewTests.OpenAsync(path => QaFixturePdf.Write(path));
        await ResizeAsync(window, 1280, 700);
        view.SidePaneEdge.IsVisible.Should().BeFalse();
        await TapAsync(window, () => view.TabletPagesButton);
        await SettleAsync(window);
        var edge = view.SidePaneEdge.TranslatePoint(new Point(8, 300), window)!.Value;
        window.MouseDown(edge, MouseButton.Left);
        window.MouseMove(edge + new Point(60, 0));
        window.MouseMove(edge + new Point(120, 0));
        window.MouseUp(edge + new Point(120, 0), MouseButton.Left);
        await SettleAsync(window);
        view.PagesPane.Width.Should().BeApproximately(480, 1);
        view.Viewer.Bounds.Left.Should().Be(view.PagesPane.Width);
        window.Close();

        var (next, nextView, nextVm) = await SingleMainViewTests.OpenAsync(path => QaFixturePdf.Write(path));
        nextView.PagesPane.IsVisible.Should().BeFalse("a narrow window is a phone's");
        await ResizeAsync(next, 1280, 700);
        nextView.PagesPane.IsVisible.Should().BeTrue();
        nextView.PagesPane.Width.Should().BeApproximately(480, 1);
        SingleMainViewTests.PressBack(next).Should().BeTrue();
        nextVm.IsDocumentLoaded.Should().BeFalse("the panel stays, so Back goes on to the document");
        next.Close();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task TwoPages_AreForAWideScreen()
    {
        var (window, view, vm) = await SingleMainViewTests.OpenAsync(path => QaFixturePdf.Write(path));
        await ResizeAsync(window, 1280, 700);
        await TapAsync(window, () => view.TabletBar.GetVisualDescendants().OfType<Button>()
            .Single(b => global::Avalonia.Automation.AutomationProperties.GetName(b) == "More"));
        await SettleAsync(window);
        await TapAsync(window, () => Named(view.Panels, "Two Pages, off"));
        await SettleAsync(window);
        vm.PageLayout.IsTwoPageView.Should().BeTrue();
        var (first, second) = (view.Viewer.GetViewerPositionForPageRect(1, new PdfRectangle(0, 0, 100, 100))!.Value,
            view.Viewer.GetViewerPositionForPageRect(2, new PdfRectangle(0, 0, 100, 100))!.Value);
        second.Left.Should().BeGreaterThan(first.Right);

        await ResizeAsync(window, 412, 700);
        vm.PageLayout.IsTwoPageView.Should().BeFalse();
        await ResizeAsync(window, 1280, 700);
        vm.PageLayout.IsTwoPageView.Should().BeTrue();

        // Upright, beside the panel, there is room for one.
        await ResizeAsync(window, 800, 1200);
        vm.PageLayout.IsTwoPageView.Should().BeTrue();
        await TapAsync(window, () => view.TabletPagesButton);
        await SettleAsync(window);
        view.PagesPane.IsVisible.Should().BeTrue();
        vm.PageLayout.IsTwoPageView.Should().BeFalse();
        await TapAsync(window, () => view.TabletPagesButton);
        await SettleAsync(window);
        vm.PageLayout.IsTwoPageView.Should().BeTrue();
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task AKeyboard_HasTheDesktopsShortcuts_AndEscapeNeverClosesTheDocument()
    {
        var (window, view, vm) = await SingleMainViewTests.OpenAsync(path => QaFixturePdf.Write(path));
        await ResizeAsync(window, 1280, 700);
        async Task PressAsync(PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.Control)
        {
            window.KeyPressQwerty(key, modifiers);
            window.KeyReleaseQwerty(key, modifiers);
            await SettleAsync(window);
        }

        await PressAsync(PhysicalKey.T, RawInputModifiers.Control | RawInputModifiers.Shift);
        view.PagesPane.IsVisible.Should().BeTrue();
        await PressAsync(PhysicalKey.O, RawInputModifiers.Control | RawInputModifiers.Shift);
        ((PagesSheet)view.PagesPane.Child!).SelectedTab.Should().Be(PagesSheet.OutlineTab);
        await PressAsync(PhysicalKey.F);
        view.Find.SearchBox.IsFocused.Should().BeTrue();
        await PressAsync(PhysicalKey.Escape, RawInputModifiers.None);
        view.Find.IsVisible.Should().BeFalse();
        await PressAsync(PhysicalKey.Escape, RawInputModifiers.None);
        vm.IsDocumentLoaded.Should().BeTrue();

        await PressAsync(PhysicalKey.End, RawInputModifiers.None);
        vm.CurrentPageIndex.Should().Be(vm.TotalPages - 1);
        await PressAsync(PhysicalKey.G);
        view.Panels.IsVisible.Should().BeTrue();
        await PressAsync(PhysicalKey.W);
        vm.IsDocumentLoaded.Should().BeTrue("a panel is open");
        await PressAsync(PhysicalKey.Escape, RawInputModifiers.None);
        view.Panels.IsVisible.Should().BeFalse();
        var rotation = vm.ViewTurn.ShownViewRotation;
        await PressAsync(PhysicalKey.R);
        vm.HasUnsavedDocumentChanges.Should().BeFalse("turning pages in the file is not in this app");
        vm.ViewTurn.ShownViewRotation.Should().Be(rotation);
        await PressAsync(PhysicalKey.W);
        vm.IsDocumentLoaded.Should().BeFalse();
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task TheRightButton_BringsTheMenu_AndAnotherPressTakesItAway()
    {
        var (window, view, vm) = await SingleMainViewTests.OpenAsync(path => QaFixturePdf.Write(path));
        await ResizeAsync(window, 1280, 700);
        Button Item(string name) => view.SelectionMenu.GetVisualDescendants().OfType<Button>().Single(b => b.Content is string text && text == name);
        var at = new Point(900, 400);
        window.MouseDown(at, MouseButton.Right);
        window.MouseUp(at, MouseButton.Right);
        await SettleAsync(window);
        view.SelectionMenu.IsVisible.Should().BeTrue();
        Item("Copy").IsVisible.Should().BeFalse("nothing is selected");
        window.MouseDown(new Point(600, 600), MouseButton.Left);
        window.MouseUp(new Point(600, 600), MouseButton.Left);
        await SettleAsync(window);
        view.SelectionMenu.IsVisible.Should().BeFalse();

        window.MouseDown(at, MouseButton.Right);
        window.MouseUp(at, MouseButton.Right);
        await SettleAsync(window);
        await TapAsync(window, () => Item("Select All"));
        await SettleAsync(window);
        vm.TextSelection.HasText.Should().BeTrue();
        window.Close();
    }
}
