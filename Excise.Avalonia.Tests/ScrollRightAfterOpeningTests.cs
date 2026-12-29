using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using AwesomeAssertions;
using Excise.Avalonia.Controls;
using Excise.Core.Document;

namespace Excise.Avalonia.Tests;

/// <summary>
/// #2937: a new document goes to its current page a moment after its pages are laid out. A reader who had
/// scrolled by then, as on a busy machine, was thrown back to the top of the page they had come to.
/// </summary>
public class ScrollRightAfterOpeningTests
{
    [Theory]
    [InlineData(150, 1)]
    [InlineData(1300, 2)] // into the second page
    public async Task StaysWhereTheReaderPutIt(double offset, int page) =>
        await Open((window, viewer, scroller) =>
        {
            scroller.Offset = new Vector(0, offset);
            Settle(window);

            scroller.Offset.Y.Should().Be(offset);
            viewer.CurrentPage.Should().Be(page);
        });

    [Fact]
    public async Task APageAskedForStillWins() =>
        await Open((window, viewer, scroller) =>
        {
            viewer.CurrentPage = 2;
            Settle(window);

            scroller.Offset.Y.Should().BeApproximately(viewer.ContinuousPart.ContinuousSlots![1].TopDip, 1);
            viewer.CurrentPage.Should().Be(2);
        });

    /// <summary>Opens a document of several pages and lays it out, with what it posted for later still waiting.</summary>
    private static async Task Open(Action<Window, PdfViewerControl, ScrollViewer> then) =>
        await HeadlessSessionGuard.Session().Dispatch(() =>
        {
            var viewer = new PdfViewerControl { ViewMode = PdfViewMode.Continuous, ZoomLevel = 1 };
            var window = new Window { Width = 800, Height = 600, Content = viewer };
            window.Show();
            Settle(window);
            viewer.Document = PdfDocument.Open(PdfViewerLinkCommentA11yTests.LinksAndCommentsPdf());
            window.UpdateLayout();
            var scroller = viewer.ContinuousPart.ContinuousScrollViewer;
            scroller.Extent.Height.Should().BeGreaterThan(2000);
            then(window, viewer, scroller);
            window.Close();
            return true;
        }, CancellationToken.None);

    private static void Settle(Window window)
    {
        for (int i = 0; i < 4; i++)
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
    }
}
