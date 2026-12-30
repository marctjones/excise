using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using AwesomeAssertions;
using Excise.App.Controls;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Avalonia.Controls;
using Xunit;
using Excise.App.Tests.Utilities;

namespace Excise.App.Tests.UI;

/// <summary>#2465: the toolbar is one Tab stop, F6 moves between the window's areas, and closing Find goes back to the page.</summary>
[Collection("AvaloniaTests")]
public sealed class KeyboardAreasTests : IDisposable
{
    private readonly ShownWindowTracker _windows = new();
    private readonly string _tempDir = Directory.CreateTempSubdirectory("excise-areas-").FullName;

    public void Dispose()
    {
        _windows.Dispose();
        try { Directory.Delete(_tempDir, recursive: true); } catch { /* best effort */ }
    }

    private async Task<(MainWindow, MainWindowViewModel)> ShowAsync()
    {
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        var window = _windows.Show(new MainWindow { DataContext = vm, Width = 1280, Height = 900 });
        var path = Path.Combine(_tempDir, "book.pdf");
        TestPdfGenerator.CreateMultiPagePdf(path, 5);
        await vm.LoadDocumentAsync(path);
        (await UiWait.UntilAsync(() => Thumbnails(window).ContainerFromIndex(0) != null, window)).Should().BeTrue();
        return (window, vm);
    }

    private static ListBox Thumbnails(MainWindow window) => window.ThumbnailsPanel.ThumbnailsItemsControl;

    private static bool HasFocus(Window window, string area) =>
        window.FindControl<Control>(area)!.IsKeyboardFocusWithin;

    private static Control Focused(Window window) => (Control)window.FocusManager!.GetFocusedElement()!;

    [FixedAvaloniaFact]
    public async Task Tab_LeavesTheToolbarAtOnce_AndTheArrowsMoveInsideIt()
    {
        var (window, _) = await ShowAsync();
        var toolbar = window.FindControl<Control>("ToolbarBorder")!;
        var items = ToolStrip.Reachable(toolbar).ToList();
        items.Count.Should().BeGreaterThan(8);

        items[0].Focus();
        for (var i = 1; i < items.Count; i++)
        {
            await window.PressKeyAsync(Key.Right);
            Focused(window).Should().BeSameAs(items[i]);
        }
        await window.PressKeyAsync(Key.Right);
        Focused(window).Should().BeSameAs(items[^1], "the row does not wrap");
        await window.PressKeyAsync(Key.Left);
        Focused(window).Should().BeSameAs(items[^2]);

        await window.PressKeyAsync(Key.Tab);
        HasFocus(window, "ToolbarBorder").Should().BeFalse("the toolbar is one Tab stop");
        await window.PressKeyAsync(Key.Tab, RawInputModifiers.Shift);
        HasFocus(window, "ToolbarBorder").Should().BeTrue();
    }

    [FixedAvaloniaFact]
    public async Task F6_GoesRoundTheAreas_AndShiftF6GoesBack()
    {
        var (window, vm) = await ShowAsync();
        window.FindControl<PdfViewerControl>("PdfViewerControl")!.Focus();
        vm.CurrentPageIndex = 2;
        await UiWait.UntilAsync(() => Thumbnails(window).ContainerFromIndex(2) != null, window);

        string[] round = ["ToolbarRows", "LeftSidebarHost", "DocumentArea"];
        foreach (var area in round)
        {
            await window.PressKeyAsync(Key.F6);
            HasFocus(window, area).Should().BeTrue(area);
            if (area == "LeftSidebarHost")
                Focused(window).Should().BeSameAs(Thumbnails(window).ContainerFromIndex(2), "it starts at the page being read");
        }
        foreach (var area in new[] { "LeftSidebarHost", "ToolbarRows", "DocumentArea" })
        {
            await window.PressKeyAsync(Key.F6, RawInputModifiers.Shift);
            HasFocus(window, area).Should().BeTrue(area);
        }
    }

    [FixedAvaloniaFact]
    public async Task F6_ReachesTheFindBar_AndClosingItReturnsToThePage()
    {
        var (window, vm) = await ShowAsync();
        vm.Search.IsSearchVisible = true;
        window.UpdateLayout();
        window.FindControl<PdfViewerControl>("PdfViewerControl")!.Focus();

        await window.PressKeyAsync(Key.F6);
        HasFocus(window, "SearchBar").Should().BeTrue("the empty result list is passed over");

        await window.PressEscapeAsync();
        vm.Search.IsSearchVisible.Should().BeFalse();
        (await UiWait.UntilAsync(() => HasFocus(window, "DocumentArea"), window)).Should().BeTrue();
    }
}
