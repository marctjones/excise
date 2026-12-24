using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using AwesomeAssertions;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Avalonia.Tests;

/// <summary>#2680: one finger scrolls, two zoom around the point between them, and a tap follows a link.</summary>
public class TouchReadingTests
{
    private static Task<T> OnUiThread<T>(Func<T> body) =>
        HeadlessSessionGuard.Session().Dispatch(body, CancellationToken.None);

    [Fact]
    public async Task OneFinger_Scrolls_AndSelectsNothing()
    {
        await OnUiThread(() =>
        {
            var (window, viewer) = Show();
            var before = viewer.ContinuousPart.ContinuousScrollViewer.Offset.Y;
            var text = Centre(viewer, new PdfRectangle(72, 690, 146, 700));

            var finger = window.TouchBegin(text + new Vector(0, 200));
            for (var y = 180; y >= 0; y -= 20)
                window.TouchMove(finger, text + new Vector(0, y));
            Settle(window);

            (viewer.ContinuousPart.ContinuousScrollViewer.Offset.Y - before).Should().BeInRange(185, 200);
            viewer.ContinuousPart.SelectionEnds().Should().BeNull();
            window.TouchEnd(finger, text);
            window.Close();
            return true;
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the first finger has already scrolled when the second comes down
    public async Task TwoFingers_KeepTheirPointsOfThePageUnderThem(bool scrollFirst)
    {
        await OnUiThread(() =>
        {
            var (window, viewer) = Show();
            viewer.ContinuousPart.ContinuousScrollViewer.Offset = new Vector(0, 1200);
            Settle(window);

            var a = new Point(300, 300);
            var first = window.TouchBegin(a);
            if (scrollFirst)
            {
                for (var i = 0; i < 6; i++)
                    window.TouchMove(first, a -= new Vector(0, 10));
                Settle(window);
            }
            var b = new Point(400, 350);
            var second = window.TouchBegin(b);
            var underA = PageAt(viewer, a);
            var underB = PageAt(viewer, b);
            var zoom = viewer.ZoomLevel;

            // Apart to twice the distance, while both also go 40 down.
            var middle = (a + b) / 2;
            var down = new Vector(0, 40);
            var (toA, toB) = (middle + ((a - middle) * 2) + down, middle + ((b - middle) * 2) + down);
            for (var i = 1; i <= 10; i++)
            {
                window.TouchMove(first, a + ((toA - a) * i / 10));
                window.TouchMove(second, b + ((toB - b) * i / 10));
                if (i % 3 == 0) Settle(window);
            }
            Settle(window);

            (viewer.ZoomLevel / zoom).Should().BeApproximately(2, 0.15);
            foreach (var (was, at) in new[] { (underA, toA), (underB, toB) })
            {
                var now = PageAt(viewer, at);
                now.Page.Should().Be(was.Page);
                // 12 px: a scroll starts a few pixels after the finger does.
                ((now.X - was.X) * viewer.ZoomLevel * 96 / 72).Should().BeInRange(-12, 12);
                ((now.Y - was.Y) * viewer.ZoomLevel * 96 / 72).Should().BeInRange(-12, 12);
            }

            window.TouchEnd(first, toA);
            window.TouchEnd(second, toB);
            viewer.ContinuousPart.DeferTileRenders.Should().BeFalse("the pages are drawn sharp once the fingers are gone");
            window.Close();
            return true;
        });
    }

    [Fact]
    public async Task ATap_FollowsALink_ButAScrollFromOneDoesNot()
    {
        await OnUiThread(() =>
        {
            var (window, viewer) = Show();
            var followed = 0;
            viewer.LinkClicked += (_, _) => followed++;
            var link = Centre(viewer, new PdfRectangle(70, 685, 250, 705));

            var finger = window.TouchBegin(link);
            for (var y = 5; y <= 60; y += 5)
                window.TouchMove(finger, link - new Vector(0, y));
            window.TouchEnd(finger, link - new Vector(0, 60));
            Settle(window);
            followed.Should().Be(0);

            link = Centre(viewer, new PdfRectangle(70, 685, 250, 705));
            window.TouchEnd(window.TouchBegin(link), link);
            followed.Should().Be(1);
            window.Close();
            return true;
        });
    }

    /// <summary>Avalonia reports a double tap only when both presses hit the same control.</summary>
    [Fact]
    public async Task APress_HitsTheSameControl_BeforeAndAfterThePageIsDrawn()
    {
        await OnUiThread(() =>
        {
            var (window, viewer) = Show();
            var slot = viewer.ContinuousPart.ContinuousSlots![0];
            var at = Centre(viewer, new PdfRectangle(200, 500, 220, 520));

            slot.ClearComposite();
            window.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var blank = window.InputHitTest(at);

            slot.SetComposite(
                new WriteableBitmap(new PixelSize(8, 8), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul),
                default, 0, 0, slot.DisplayWidth, slot.DisplayHeight);
            window.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();

            blank.Should().NotBeNull();
            window.InputHitTest(at).Should().BeSameAs(blank);
            window.Close();
            return true;
        });
    }

    private static (Window Window, PdfViewerControl Viewer) Show()
    {
        var viewer = new PdfViewerControl { ViewMode = PdfViewMode.Continuous, ZoomLevel = 1 };
        var window = new Window { Width = 800, Height = 600, Content = viewer };
        window.Show();
        viewer.Document = PdfDocument.Open(PdfViewerLinkCommentA11yTests.LinksAndCommentsPdf());
        Settle(window);
        return (window, viewer);
    }

    private static Point Centre(PdfViewerControl viewer, PdfRectangle onFirstPage) =>
        viewer.GetViewerPositionForPageRect(1, onFirstPage)!.Value.Center;

    private static (int Page, double X, double Y) PageAt(PdfViewerControl viewer, Point point)
    {
        viewer.TryGetPagePoint(point, out var page, out var x, out var y).Should().BeTrue();
        return (page, x, y);
    }

    private static void Settle(Window window)
    {
        for (int i = 0; i < 4; i++)
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
    }
}
