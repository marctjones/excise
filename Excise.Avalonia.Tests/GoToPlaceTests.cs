using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using AwesomeAssertions;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.TestSupport;
using Xunit;

namespace Excise.Avalonia.Tests;

/// <summary>A link or a bookmark that names a place on its page brings that place to the top of the view (#2781).</summary>
public class GoToPlaceTests
{
    // The visible page is 600 wide and 1200 high, from (100, 200) to (700, 1400).
    private const string Box = "/MediaBox [0 0 800 1600] /CropBox [100 200 700 1400]";

    [Theory]
    [InlineData(PdfViewMode.SinglePage)]
    [InlineData(PdfViewMode.Continuous)]
    public Task APlace_ComesToTheTopOfTheView(PdfViewMode mode) => OnPages(0, mode, (window, viewer) =>
    {
        GoTo(window, viewer, 2, left: null, top: 1100);
        FractionAtTop(viewer, 2).Should().BeApproximately(0.25, 0.005);

        // On the same page, and back up.
        GoTo(window, viewer, 2, left: 100, top: 1280);
        FractionAtTop(viewer, 2).Should().BeApproximately(0.1, 0.005);
    });

    [Theory]
    [InlineData(PdfViewMode.SinglePage)]
    [InlineData(PdfViewMode.Continuous)]
    public Task NoPlace_OrTheFootOfThePage_IsTheTopOfThePage(PdfViewMode mode) => OnPages(0, mode, (window, viewer) =>
    {
        foreach (var (left, top) in new (double?, double?)[] { (null, null), (300, null), (0, 0), (100, 200), (null, 5000) })
        {
            GoTo(window, viewer, 2, null, 1100);
            GoTo(window, viewer, 2, left, top);
            FractionAtTop(viewer, 2).Should().BeApproximately(0, 0.005, $"the place is {left}, {top}");
        }
    });

    // The numbers are in the page's own units, so on a turned page the left one says how far down it is.
    [Theory]
    [InlineData(90, 250.0, null, 0.25)]
    [InlineData(270, 550.0, null, 0.25)]
    [InlineData(180, null, 500.0, 0.25)]
    [InlineData(90, null, 700.0, 0.0)]
    public Task OnATurnedPage_ThePlaceIsWhereThePageShowsIt(int rotation, double? left, double? top, double fraction) =>
        OnPages(rotation, PdfViewMode.Continuous, (window, viewer) =>
        {
            GoTo(window, viewer, 2, left, top);
            FractionAtTop(viewer, 2).Should().BeApproximately(fraction, 0.005);
        });

    [Fact]
    public Task WithTheViewTurned_ThePlaceIsWhereThePageShowsIt() => OnPages(0, PdfViewMode.Continuous, (window, viewer) =>
    {
        viewer.ViewRotation = 180;
        Pump(window);
        GoTo(window, viewer, 2, left: null, top: 500);
        FractionAtTop(viewer, 2).Should().BeApproximately(0.25, 0.005);
    });

    [Fact]
    public void ALinkOverTwoLines_IsOnlyWhereItsLinesAre()
    {
        using var document = PdfDocument.Open(Pages(0));
        var links = document.GetPage(1).GetLinks();

        var link = ViewerLinkPointer.FindLinkAt(links, 580, 1290);
        link.Should().NotBeNull("the first line ends there");
        link!.DestinationTop.Should().Be(1100);
        ViewerLinkPointer.FindLinkAt(links, 120, 1270).Should().BeSameAs(link, "the second line starts there");
        ViewerLinkPointer.FindLinkAt(links, 120, 1290).Should().BeNull("other words stand before the first line");
        ViewerLinkPointer.FindLinkAt(links, 580, 1270).Should().BeNull("other words stand after the second line");
    }

    private static void GoTo(Window window, PdfViewerControl viewer, int page, double? left, double? top)
    {
        viewer.CurrentPage = page;
        viewer.GoToPlace(page, left, top);
        Pump(window);
    }

    private static double FractionAtTop(PdfViewerControl viewer, int page)
    {
        var view = viewer.ContinuousPart;
        if (view.ShownAlone is { } alone)
            alone.PageNumber.Should().Be(page);
        var slot = view.ContinuousSlots![page - 1];
        return (view.ContinuousScrollViewer.Offset.Y - slot.TopDip) / slot.DisplayHeight;
    }

    private static Task OnPages(int rotation, PdfViewMode mode, Action<Window, PdfViewerControl> test) =>
        HeadlessSessionGuard.Session().Dispatch(() =>
        {
            using var document = PdfDocument.Open(Pages(rotation));
            var viewer = new PdfViewerControl { ViewMode = mode };
            var window = new Window { Width = 800, Height = 300, Content = viewer };
            window.Show();
            try
            {
                viewer.Document = document;
                Pump(window);
                test(window, viewer);
            }
            finally
            {
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
            return true;
        }, TestContext.Current.CancellationToken);

    private static void Pump(Window window)
    {
        for (var i = 0; i < 20; i++)
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
    }

    private static byte[] Pages(int rotation)
    {
        var page = $"<< /Type /Page /Parent 2 0 R {Box} /Rotate {rotation} >>";
        return RawPdf.FromObjects(
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R 4 0 R 5 0 R] /Count 3 >>",
            page.Replace(" >>", " /Annots [6 0 R] >>"),
            page,
            page,
            "<< /Type /Annot /Subtype /Link /Rect [100 1260 700 1300] /Dest [4 0 R /XYZ null 1100 null] " +
            "/QuadPoints [500 1300 700 1300 500 1280 700 1280 100 1280 300 1280 100 1260 300 1260] >>",
        ]);
    }
}
