using System.Reactive.Linq;
using AwesomeAssertions;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Excise.App.Models;
using Excise.App.Views;
using Xunit;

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
        thumbnail.AccessibleName.Should().Be("Page 2, current page, selected");
        thumbnail.IsSelected = false;
        thumbnail.AccessibleName.Should().Be("Page 2, selected");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ThumbnailButtons_ReadAsTheirPage_AndHaveNoCommandTooltip()
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-thumbnail-a11y-{Guid.NewGuid():N}.pdf");
        TestPdfGenerator.CreateMultiPagePdf(path, pageCount: 3);
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        try
        {
            await vm.LoadDocumentAsync(path);
            vm.IsThumbnailsSidebarVisible = true;
            vm.CurrentPageIndex = 1;
            await SettleAsync(window);
            var items = window.FindControl<ItemsControl>("ThumbnailsItemsControl")!;
            var buttons = items.GetRealizedContainers()
                .OrderBy(c => ((PageThumbnail)c.DataContext!).PageIndex)
                .Select(c => c as Button ?? c.GetVisualDescendants().OfType<Button>().First())
                .ToList();
            buttons.Should().HaveCount(3);

            buttons.Select(b => ControlAutomationPeer.CreatePeerForElement(b).GetName()).Should().Equal(
                new[] { "Page 1", "Page 2, current page, selected", "Page 3" },
                "#2478: every thumbnail was named \"Go To Page\"");
            buttons.Should().OnlyContain(b => ToolTip.GetTip(b) == null,
                "clicking a thumbnail is not the Go To Page command, so it does not show that tooltip");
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
