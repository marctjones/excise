using System.Reactive.Linq;
using AwesomeAssertions;
using Avalonia.Automation.Peers;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Excise.App.Models;
using Excise.App.Views;
using Xunit;
using Excise.App.Controls;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;

namespace Excise.App.Tests.UI;

/// <summary>
/// #2478: a screen reader reads each page thumbnail as its page ("Page 2"), with
/// the page on screen and the selection announced, and a thumbnail has no
/// tooltip naming the Go To Page command.
/// </summary>
[Collection("AvaloniaTests")]
public class ThumbnailAccessibilityTests
{
    [Fact]
    public void AccessibleName_IsThePage_WithCurrentAndSelectedState()
    {
        var thumbnail = new PageThumbnail { PageNumber = 2, PageIndex = 1 };
        thumbnail.AccessibleName.Should().Be("Page 2");

        var announced = new List<string?>();
        thumbnail.PropertyChanged += (_, e) => announced.Add(e.PropertyName);
        thumbnail.IsSelected = true;
        thumbnail.AccessibleName.Should().Be("Page 2, current page");
        announced.Should().Contain(nameof(PageThumbnail.AccessibleName), "the name follows the page on screen");

        thumbnail.IsInSelection = true;
        thumbnail.AccessibleName.Should().Be("Page 2, current page",
            "the selection is the list item's selected state (#2472), not part of the name");
        thumbnail.IsSelected = false;
        thumbnail.AccessibleName.Should().Be("Page 2");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Thumbnails_ReadAsTheirPage_AsSelectableListItems_AndHaveNoCommandTooltip()
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-thumbnail-a11y-{Guid.NewGuid():N}.pdf");
        TestPdfGenerator.CreateMultiPagePdf(path, pageCount: 3);
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        try
        {
            await vm.LoadDocumentAsync(path);
            vm.Sidebar.IsThumbnailsSidebarVisible = true;
            vm.CurrentPageIndex = 1;
            await SettleAsync(window);
            var items = window.ThumbnailsPanel.ThumbnailsItemsControl;
            var thumbs = items.GetRealizedContainers()
                .OrderBy(c => ((PageThumbnail)c.DataContext!).PageIndex)
                .Cast<ListBoxItem>()
                .ToList();
            thumbs.Should().HaveCount(3);

            var peers = thumbs.Select(ControlAutomationPeer.CreatePeerForElement).ToList();
            peers.Select(p => p.GetName()).Should().Equal(
                new[] { "Page 1", "Page 2, current page", "Page 3" },
                "#2478: every thumbnail was named \"Go To Page\"");
            peers.Select(p => p.GetProvider<global::Avalonia.Automation.Provider.ISelectionItemProvider>()!.IsSelected)
                .Should().Equal([false, true, false], "#2472: the list item reports the selection to screen readers");
            peers.Should().OnlyContain(p => p.GetAutomationControlType() == AutomationControlType.ListItem);
            thumbs.Should().OnlyContain(t => ToolTip.GetTip(t) == null,
                "clicking a thumbnail is not the Go To Page command, so it does not show that tooltip");
        }
        finally
        {
            window.Close();
            await vm.CloseDocumentCommand.Execute();
            TestPdfGenerator.CleanupTestFile(path);
        }
    }

    /// <summary>#2472: the strip is one list, driven from the keyboard as Preview's sidebar is.</summary>
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Keys_MoveThroughThePages_ExtendAndToggleTheSelection()
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-thumbnail-keys-{Guid.NewGuid():N}.pdf");
        TestPdfGenerator.CreateMultiPagePdf(path, pageCount: 5);
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        try
        {
            await vm.LoadDocumentAsync(path);
            vm.Sidebar.IsThumbnailsSidebarVisible = true;
            await SettleAsync(window);
            var list = window.ThumbnailsPanel.ThumbnailsItemsControl;
            list.ContainerFromIndex(0)!.Focus(global::Avalonia.Input.NavigationMethod.Tab);
            await SettleAsync(window);

            await window.PressKeyAsync(global::Avalonia.Input.Key.Down);
            vm.CurrentPageIndex.Should().Be(1, "Down goes to the next page");
            list.ContainerFromIndex(1)!.IsFocused.Should().BeTrue("the focus follows");
            vm.PageThumbnails.Select(t => t.IsInSelection).Should().Equal([false, true, false, false, false]);

            await window.PressKeyAsync(global::Avalonia.Input.Key.Down, global::Avalonia.Input.RawInputModifiers.Shift);
            vm.PageCommands.PageSelectionSummary.Should().Be("2 selected", "Shift+Down extends the selection");
            vm.CurrentPageIndex.Should().Be(1, "extending does not move the view");
            ((ListBoxItem)list.ContainerFromIndex(2)!).IsSelected.Should().BeTrue();

            await window.PressKeyAsync(global::Avalonia.Input.Key.Space);
            vm.PageCommands.PageSelectionSummary.Should().Be("1 selected", "Space takes the focused page out");

            await window.PressKeyAsync(global::Avalonia.Input.Key.End);
            vm.CurrentPageIndex.Should().Be(4);
            vm.PageCommands.PageSelectionSummary.Should().Be("No pages selected", "a plain move clears the marks, as a plain click does");

            await window.PressKeyAsync(global::Avalonia.Input.Key.Home);
            vm.CurrentPageIndex.Should().Be(0);
        }
        finally
        {
            window.Close();
            await vm.CloseDocumentCommand.Execute();
            TestPdfGenerator.CleanupTestFile(path);
        }
    }

    private static async Task SettleAsync(Window window)
    {
        for (var pass = 0; pass < 3; pass++)
        {
            window.UpdateLayout();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }
    }
}
