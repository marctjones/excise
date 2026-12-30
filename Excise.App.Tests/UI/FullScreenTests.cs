using System.Reactive.Linq;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using AwesomeAssertions;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Avalonia.Controls;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>View ▸ Full Screen (#2316): the page alone, and the way back.</summary>
[Collection("AvaloniaTests")]
public sealed class FullScreenTests : IDisposable
{
    private readonly ShownWindowTracker _windows = new();
    private readonly string _tempDir = Directory.CreateTempSubdirectory("excise-fullscreen-").FullName;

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
        (await UiWait.UntilAsync(() => Shown(window, "ToolbarBorder"), window)).Should().BeTrue();
        return (window, vm);
    }

    private static bool Shown(Window window, string name) => window.FindControl<Control>(name)!.IsEffectivelyVisible;

    private static void Press(Window window, Key key, PhysicalKey physical) =>
        window.KeyPress(key, RawInputModifiers.None, physical, null);

    [FixedAvaloniaFact]
    public async Task F11_LeavesOnlyThePage_TheArrowsTurnIt_AndEscapePutsTheWindowBack()
    {
        var (window, vm) = await ShowAsync();
        window.WindowState = WindowState.Maximized;
        vm.Sidebar.IsSidebarVisible.Should().BeTrue();
        var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;
        var before = viewer.Bounds.Size;
        var toasts = new List<string>();
        vm.ToastService.ToastRequested += (_, e) => toasts.Add(e.Message);

        Press(window, Key.F11, PhysicalKey.F11);

        window.WindowState.Should().Be(WindowState.FullScreen);
        (await UiWait.UntilAsync(() => viewer.Bounds.Width > before.Width && viewer.Bounds.Height > before.Height, window))
            .Should().BeTrue("the page gets the room");
        Shown(window, "ToolbarBorder").Should().BeFalse();
        Shown(window, "MainMenuBar").Should().BeFalse();
        vm.Sidebar.IsSidebarVisible.Should().BeFalse();
        vm.Sidebar.IsSidebarOpen.Should().BeTrue("the sidebar preference is not changed");
        toasts.Should().ContainSingle().Which.Should().StartWith("Press Esc or ");

        Press(window, Key.Right, PhysicalKey.ArrowRight);
        vm.CurrentPageIndex.Should().Be(1);
        Press(window, Key.Left, PhysicalKey.ArrowLeft);
        vm.CurrentPageIndex.Should().Be(0);

        Press(window, Key.Escape, PhysicalKey.Escape);
        window.WindowState.Should().Be(WindowState.Maximized);
        vm.FullScreen.IsOn.Should().BeFalse();
        vm.Sidebar.IsSidebarVisible.Should().BeTrue();
        (await UiWait.UntilAsync(() => Shown(window, "ToolbarBorder"), window)).Should().BeTrue();
    }

    [FixedAvaloniaFact]
    public async Task TheMenuRow_ShowsInTheWindow_ExceptOnMacOS()
    {
        var (window, vm) = await ShowAsync();
        Shown(window, "MainMenuBar").Should().Be(!OperatingSystem.IsMacOS());

        vm.FullScreen.IsOn = true;
        vm.FullScreen.IsOn = false;

        Shown(window, "MainMenuBar").Should().Be(!OperatingSystem.IsMacOS());
    }

    [FixedAvaloniaFact]
    public async Task LeavingFullScreenThroughTheSystem_BringsTheToolbarBack()
    {
        var (window, vm) = await ShowAsync();
        vm.FullScreen.IsOn = true;
        window.WindowState.Should().Be(WindowState.FullScreen);

        window.WindowState = WindowState.Normal;

        vm.FullScreen.IsOn.Should().BeFalse();
    }

    [FixedAvaloniaFact]
    public async Task AWindowThatWasFullScreenAlready_StaysSo_WhenTheToolbarComesBack()
    {
        // macOS's green button: full screen with the toolbar.
        var (window, vm) = await ShowAsync();
        window.WindowState = WindowState.FullScreen;
        vm.FullScreen.IsOn.Should().BeFalse();

        vm.FullScreen.IsOn = true;
        vm.FullScreen.IsOn = false;

        window.WindowState.Should().Be(WindowState.FullScreen);
    }

    [FixedAvaloniaFact]
    public async Task AnotherTab_TakesFullScreenOver_AndClosingTheDocumentLeavesIt()
    {
        var (window, first) = await ShowAsync();
        first.FullScreen.IsOn = true;
        var second = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        await second.LoadDocumentAsync(Path.Combine(_tempDir, "book.pdf"));

        window.DataContext = second;
        second.FullScreen.IsOn.Should().BeTrue();
        await second.CloseDocumentCommand.Execute();

        second.FullScreen.IsOn.Should().BeFalse();
        window.WindowState.Should().NotBe(WindowState.FullScreen);
    }

    [FixedAvaloniaFact]
    public async Task ClosingInFullScreen_KeepsTheSavedWindowSize()
    {
        var (window, vm) = await ShowAsync();
        vm.FullScreen.IsOn = true;
        var settings = new WindowSettings { X = 10, Y = 20, Width = 900, Height = 700, IsMaximized = true };

        settings.CaptureFrom(window);

        (settings.X, settings.Y, settings.Width, settings.Height, settings.IsMaximized)
            .Should().Be((10, 20, 900, 700, true));
    }
}
