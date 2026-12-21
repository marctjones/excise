using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using AwesomeAssertions;
using Excise.App.Automation;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// #2473: the macOS menu bar is generated from the in-window menu, the one menu definition.
/// These pin the generator: every XAML command reaches the native menu, its state follows the
/// XAML item live, and the <see cref="MacMenu"/> hints are the only differences.
/// #2476: the Dock menu follows the shared recent-files list.
/// </summary>
[Collection("AvaloniaTests")]
public class MacNativeMenuMirrorTests
{
    [FixedAvaloniaFact]
    public void EveryCommandInTheWindowMenu_IsInTheNativeMenu_WithTheSameCommandAndParameter()
    {
        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm };
        var source = window.FindControl<Menu>("MainMenuBar")!;
        var native = ToolbarOverflowMenuEntriesTests.NativeLeaves(MacNativeMenuBuilder.Create(source)).ToList();

        var missing = source.GetLogicalDescendants().OfType<MenuItem>()
            .Where(m => m.Command != null && !OmittedOnMac(m))
            .Where(m => !native.Any(n => ReferenceEquals(n.Command, m.Command) && Equals(n.CommandParameter, m.CommandParameter)))
            .Select(m => CommandAccessibility.GetCommandId(m) ?? m.Header?.ToString())
            .ToList();

        missing.Should().BeEmpty("the macOS menu is generated from MainMenuBar, so nothing can be left out by accident");
    }

    [FixedAvaloniaFact]
    public void NativeItems_FollowTheirXamlItems_Live()
    {
        var command = new FlagCommand();
        var open = new MenuItem { Header = "_Open...", Command = command, IsEnabled = false };
        var toggle = new MenuItem { Header = "_Mode", Command = command, ToggleType = MenuItemToggleType.CheckBox };
        var (_, native) = Generate(new MenuItem { Header = "_File", Items = { open, toggle } });
        var file = native.Items.OfType<NativeMenuItem>().Single();
        var nativeOpen = file.Menu!.Items.OfType<NativeMenuItem>().First();
        var nativeToggle = file.Menu.Items.OfType<NativeMenuItem>().Last();

        file.Header.Should().Be("File", "access keys are not shown on macOS");
        nativeOpen.Header.Should().Be("Open...");
        nativeOpen.IsEnabled.Should().BeFalse();

        command.RaiseCanExecuteChanged();
        nativeOpen.IsEnabled.Should().BeFalse(
            "a CanExecuteChanged must not re-enable an item whose XAML IsEnabled is false");

        open.IsEnabled = true;
        nativeOpen.IsEnabled.Should().BeTrue();
        command.CanRun = false;
        command.RaiseCanExecuteChanged();
        nativeOpen.IsEnabled.Should().BeFalse("CanExecute still counts");

        open.Header = "Open _Here";
        nativeOpen.Header.Should().Be("Open Here");
        nativeToggle.ToggleType.Should().Be(MenuItemToggleType.CheckBox);
        nativeToggle.IsChecked.Should().BeFalse();
        toggle.IsChecked = true;
        nativeToggle.IsChecked.Should().BeTrue();
    }

    [FixedAvaloniaFact]
    public void MacMenuHints_OmitRenameGroupAndMove_AndLeaveNoStraySeparator()
    {
        var quit = new MenuItem { Header = "_Quit", Command = new FlagCommand() };
        MacMenu.SetOmit(quit, true);
        var recent = new MenuItem { Header = "_Recent Files", Command = new FlagCommand() };
        MacMenu.SetHeader(recent, "Open Recent");
        MacMenu.SetPlaceAfter(recent, "app.open");
        var open = new MenuItem { Header = "_Open...", Command = new FlagCommand() };
        CommandAccessibility.SetCommandId(open, "app.open");
        var find = new MenuItem { Header = "_Find...", Command = new FlagCommand() };
        var findNext = new MenuItem { Header = "Find _Next", Command = new FlagCommand() };
        MacMenu.SetSubmenu(find, "Find");
        MacMenu.SetSubmenu(findNext, "Find");

        var (_, native) = Generate(new MenuItem
        {
            Header = "_File",
            Items = { open, find, findNext, new Separator(), recent, new Separator(), quit },
        });

        var titles = native.Items.OfType<NativeMenuItem>().Single().Menu!.Items
            .Select(i => i is NativeMenuItemSeparator ? "-" : ((NativeMenuItem)i).Header)
            .ToList();
        titles.Should().Equal("Open...", "Open Recent", "Find");
        var findMenu = native.Items.OfType<NativeMenuItem>().Single().Menu!.Items.OfType<NativeMenuItem>().Last().Menu!;
        findMenu.Items.OfType<NativeMenuItem>().Select(i => i.Header).Should().Equal("Find...", "Find Next");
    }

    [FixedAvaloniaFact]
    public void ADataContextSwitch_MovesTheSameNativeItems_ToTheNewViewModel()
    {
        var a = MainWindowViewModelTestFactory.Create();
        var b = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = a };
        var menu = MacNativeMenuBuilder.Create(window.FindControl<Menu>("MainMenuBar")!);
        var save = ToolbarOverflowMenuEntriesTests.NativeLeaves(menu).Single(n => ReferenceEquals(n.Command, a.SaveFileCommand));

        window.DataContext = b;

        ReferenceEquals(save.Command, b.SaveFileCommand).Should().BeTrue(
            "#1584: the window keeps one native menu; its items follow the session it shows");
    }

    [FixedAvaloniaFact]
    public void TheDockMenu_ListsTheRecentFiles_AndOpensTheChosenOne()
    {
        var files = new ObservableCollection<string>();
        var opened = new List<string>();
        var menu = MacDockMenu.Create(files, opened.Add);
        menu.Items.Should().BeEmpty("no recent files, nothing beyond the system items");

        files.Add("/docs/a/report.pdf");
        files.Insert(0, "/docs/b/report.pdf");
        var items = menu.Items.OfType<NativeMenuItem>().ToList();
        items.Select(i => i.ToolTip).Should().Equal("/docs/b/report.pdf", "/docs/a/report.pdf");
        items.Select(i => i.Header).Should().OnlyHaveUniqueItems("two files of one name are told apart");

        items[1].Command!.Execute(items[1].CommandParameter);
        opened.Should().Equal("/docs/a/report.pdf");

        files.Clear();
        menu.Items.Should().BeEmpty();
    }

    [FixedAvaloniaFact]
    public void WindowMenu_MinimizeAndZoom_ActOnTheWindowThatOwnsTheMenu()
    {
        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1000, Height = 800 };
        window.Show();
        try
        {
            var menu = MacNativeMenuTestHost.Create(window);
            var items = menu.Items.OfType<NativeMenuItem>().Single(i => i.Header == "Window").Menu!.Items.OfType<NativeMenuItem>().ToList();
            var zoom = items.Single(i => i.Header == "Zoom");
            var minimize = items.Single(i => i.Header == "Minimize");

            zoom.Command!.Execute(null);
            window.WindowState.Should().Be(WindowState.Maximized);
            zoom.Command.Execute(null);
            window.WindowState.Should().Be(WindowState.Normal, "Zoom toggles back");
            minimize.Command!.Execute(null);
            window.WindowState.Should().Be(WindowState.Minimized);
            items.Single(i => i.Header == "Bring All to Front").Command!.CanExecute(null).Should().BeTrue();
        }
        finally
        {
            window.Close();
        }
    }

    private static bool OmittedOnMac(MenuItem item)
    {
        for (var node = item; node is not null; node = node.Parent as MenuItem)
        {
            if (MacMenu.GetOmit(node) || MacMenu.GetIsWindowMenu(node))
                return true;
        }
        return false;
    }

    private static (Window Window, NativeMenu Native) Generate(params MenuItem[] items)
    {
        var menu = new Menu();
        foreach (var item in items)
            menu.Items.Add(item);
        var window = new Window { Content = menu };
        return (window, MacNativeMenuBuilder.Create(menu));
    }

    private sealed class FlagCommand : ICommand
    {
        public bool CanRun { get; set; } = true;

        public event EventHandler? CanExecuteChanged;

        public bool CanExecute(object? parameter) => CanRun;

        public void Execute(object? parameter)
        {
        }

        public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }
}
