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
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Xunit;
using static Excise.App.Tests.UI.SingleMainViewPagesAndFindTests;

namespace Excise.App.Tests.UI;

/// <summary>On a tablet (#2681): one bar at the top that stays, and panels beside the page.</summary>
[Collection("AvaloniaTests")]
public sealed class SingleMainViewTabletTests : IDisposable
{
    private const double Bar = 57;

    public void Dispose() => System.IO.File.Delete(Services.AppPaths.BookmarksPath);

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
}
