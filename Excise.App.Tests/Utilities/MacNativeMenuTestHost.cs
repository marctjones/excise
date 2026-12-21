using Avalonia.Controls;
using Excise.App.ViewModels;
using Excise.App.Views;

namespace Excise.App.Tests.Utilities;

/// <summary>
/// #2473: the macOS menu bar is generated from a window's in-window menu, so a test that
/// has only a view model gets a window for it (never shown) and the menu generated from it.
/// </summary>
internal static class MacNativeMenuTestHost
{
    internal static NativeMenu Create(MainWindowViewModel viewModel) =>
        MacNativeMenuBuilder.Create(new MainWindow { DataContext = viewModel }.MainMenuBar);

    internal static NativeMenu Create(Window window) =>
        MacNativeMenuBuilder.Create(window.FindControl<Menu>("MainMenuBar")!);
}
