using System.Reactive.Linq;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using AwesomeAssertions;
using Excise.App.Models;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>Help ▸ Excise Help (#2467): the guide is in the app, names real menu items, and has a searchable window.</summary>
[Collection("AvaloniaTests")]
public sealed class UserGuideTests : IDisposable
{
    private readonly ShownWindowTracker _windows = new();

    public void Dispose() => _windows.Dispose();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Guide_CoversTheTasks_AndHasNoLinksOrLeftoverMarks(bool mac)
    {
        // Loading it also fails on a {key:…} whose command has no shortcut.
        var guide = HelpActions.Guide(mac);

        guide.Topics.Select(t => t.Title).Should().Equal(
            "Read a document", "Find and copy text", "Fill in a form", "Sign", "Comment and mark up",
            "Organize pages", "Redact", "Protect and send", "Save and print");
        guide.Topics.Should().OnlyContain(t => t.Blocks.Count > 2);
        foreach (var text in guide.Topics.SelectMany(t => t.Blocks).Select(b => b.Text))
        {
            text.Should().NotContainAny("http", "www.", "{", "}", "<!--");
            Regex.Count(text, @"\*\*").Should().Match(n => n % 2 == 0, "every bold mark is closed in: " + text);
        }
        guide.Topics.SelectMany(t => t.Blocks).Any(b => b.Text.Contains('⌘')).Should().Be(mac);
    }

    [FixedAvaloniaFact]
    public void EveryMenuItemTheGuideNames_IsInTheMenus()
    {
        var window = _windows.Show(new MainWindow { DataContext = MainWindowViewModelTestFactory.Create() });
        var menu = window.FindControl<Menu>("MainMenuBar")!;
        var paths = menu.Items.OfType<MenuItem>().SelectMany(item => Paths(item, "")).ToHashSet();

        var named = HelpActions.Guide(mac: false).Topics.SelectMany(t => t.Blocks).SelectMany(b => b.Runs())
            .Where(run => run.Bold && run.Text.Contains(" > ", StringComparison.Ordinal))
            .Select(run => run.Text).Distinct().ToList();

        named.Should().HaveCountGreaterThan(30);
        named.Where(path => !paths.Contains(path)).Should().BeEmpty("the guide must name menu items as the menus do");
    }

    private static IEnumerable<string> Paths(MenuItem item, string parent)
    {
        var path = parent + (item.Header as string ?? "").Replace("_", "", StringComparison.Ordinal).TrimEnd('.', '…');
        return item.Items.OfType<MenuItem>().SelectMany(child => Paths(child, path + " > ")).Prepend(path);
    }

    [FixedAvaloniaFact]
    public async Task Command_OpensOneWindow_BesideTheMainOne()
    {
        var vm = MainWindowViewModelTestFactory.Create();
        var window = _windows.Show(new MainWindow { DataContext = vm });
        vm.WindowHost.MainWindowResolver = () => window;

        await vm.Help.ShowDocumentationCommand.Execute();
        await vm.Help.ShowDocumentationCommand.Execute();

        var guide = window.OwnedWindows.OfType<UserGuideWindow>().Should().ContainSingle().Subject;
        guide.IsDialog.Should().BeFalse("the reader follows it while working in the main window");
        guide.Close();
        await vm.Help.ShowDocumentationCommand.Execute();
        window.OwnedWindows.OfType<UserGuideWindow>().Should().ContainSingle().Subject.Close();
    }

    [FixedAvaloniaFact]
    public void Search_NarrowsTheTopics_AndEscapeClearsItThenCloses()
    {
        var window = _windows.Show(new UserGuideWindow { DataContext = HelpActions.Guide(mac: false) });
        var list = window.FindControl<ListBox>("TopicList")!;
        var search = window.FindControl<TextBox>("SearchBox")!;
        var page = window.FindControl<StackPanel>("Page")!;
        list.ItemCount.Should().Be(9);

        search.Text = "bates";
        Dispatcher.UIThread.RunJobs();
        list.Items.OfType<UserGuideTopic>().Select(t => t.Title).Should().Equal("Organize pages");
        page.Children.OfType<TextBlock>().First().Text.Should().Be("Organize pages");

        search.Text = "zzzz";
        Dispatcher.UIThread.RunJobs();
        window.FindControl<TextBlock>("NothingFound")!.IsVisible.Should().BeTrue();

        var closed = false;
        window.Closed += (_, _) => closed = true;
        search.Focus();
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        search.Text.Should().BeEmpty();
        closed.Should().BeFalse();
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        closed.Should().BeTrue();
    }
}
