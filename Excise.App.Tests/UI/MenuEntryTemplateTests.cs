using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using AwesomeAssertions;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// #2150: view-models hand menus plain <see cref="MenuEntry"/> records and the views template
/// them (<c>Views/MenuEntryStyles.axaml</c>). These open the real menus in a real window and
/// read the MenuItems a user sees, which is what the view-model-built MenuItems used to be.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class MenuEntryTemplateTests
{
    private static MenuItem TopMenu(Window window, string header) =>
        window.GetLogicalDescendants().OfType<MenuItem>()
            .Single(m => m.Parent is Menu && (m.Header as string) == header);

    /// <summary>
    /// Open <paramref name="sub"/> under <paramref name="top"/> and return the MenuItems it shows.
    /// The in-window menu bar is hidden where the native menu replaces it (macOS); showing it
    /// here lets its popups open, which they need to realize their items.
    /// </summary>
    private static async Task<MenuItem[]> OpenAsync(Window window, MenuItem top, MenuItem? sub = null)
    {
        window.FindControl<Menu>("MainMenuBar")!.IsVisible = true;
        await KeyboardTestHelpers.FlushDispatcherAsync();
        top.IsSubMenuOpen = true;
        await KeyboardTestHelpers.FlushDispatcherAsync();
        var shown = top;
        if (sub != null)
        {
            sub.IsSubMenuOpen = true;
            await KeyboardTestHelpers.FlushDispatcherAsync();
            shown = sub;
        }
        return shown.GetRealizedContainers().OfType<MenuItem>().ToArray();
    }

    [FixedAvaloniaFact]
    public async Task RecentFiles_ShowTheFileName_WithThePathAsTheTooltip_AndOpenOnClick()
    {
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        var first = Path.Combine(Path.GetTempPath(), "recent-one.pdf");
        var second = Path.Combine(Path.GetTempPath(), "recent-two.pdf");
        vm.RecentFiles.Files.Clear();
        vm.RecentFiles.Files.Add(first);
        vm.RecentFiles.Files.Add(second);
        var window = new MainWindow { DataContext = vm, Width = 1000, Height = 700 };
        window.Show();
        try
        {
            var items = await OpenAsync(window, TopMenu(window, "_File"), window.FindControl<MenuItem>("RecentFilesMenu")!);

            items.Select(i => i.Header).Should().Equal("recent-one.pdf", "recent-two.pdf");
            items.Select(ToolTip.GetTip).Should().Equal(first, second);
            items.Should().OnlyContain(i => i.IsEnabled && i.ToggleType == MenuItemToggleType.None);
            items[1].Command.Should().BeSameAs(vm.LoadRecentFileCommand);
            items[1].CommandParameter.Should().Be(second);
        }
        finally
        {
            window.Close();
        }
    }

    [FixedAvaloniaFact]
    public async Task RecentFiles_WhenEmpty_ShowOneDisabledPlaceholder()
    {
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        vm.RecentFiles.Files.Clear();
        var window = new MainWindow { DataContext = vm, Width = 1000, Height = 700 };
        window.Show();
        try
        {
            var items = await OpenAsync(window, TopMenu(window, "_File"), window.FindControl<MenuItem>("RecentFilesMenu")!);

            var placeholder = items.Should().ContainSingle().Subject;
            placeholder.Header.Should().Be("No recent files");
            placeholder.IsEnabled.Should().BeFalse();
            placeholder.Command.Should().BeNull();
            AutomationProperties.GetName(placeholder).Should().BeNull("the header is the name");
        }
        finally
        {
            window.Close();
        }
    }
}
