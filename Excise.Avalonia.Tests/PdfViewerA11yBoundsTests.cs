using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Threading;
using AwesomeAssertions;
using Excise.Avalonia.Automation;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Xunit;

namespace Excise.Avalonia.Tests;

/// <summary>
/// #2477: each link, comment and text line the viewer's automation tree
/// exposes reports its own place on screen, not the viewport, so VoiceOver can
/// draw its cursor on it and find it under the pointer. The expected rectangles
/// are computed here from the PDF numbers and the visual tree's own transforms,
/// not from the code under test's mapping.
/// </summary>
public class PdfViewerA11yBoundsTests
{
    // The continuous view lays a page out at 96 DPI at zoom 1: 4/3 DIP a point.
    private const double DipsPerPoint = 96.0 / 72.0;
    // The single-page overlay canvas is laid out at the render DPI; the zoom
    // wrapper scales it to the screen.
    private const double CanvasUnitsPerPoint = PdfViewerControl.DefaultRenderDpi / 72.0;
    private const double PageHeightPt = 792;
    private const double Tolerance = 0.5;

    private static Task<T> OnUiThread<T>(Func<T> body) =>
        HeadlessSessionGuard.Session().Dispatch(body, CancellationToken.None);

    private static void Settle(Window window)
    {
        for (int i = 0; i < 4; i++)
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static (Window Window, PdfViewerControl Viewer, PdfViewerAutomationPeer Peer) ShowSinglePage()
    {
        var viewer = new PdfViewerControl();
        var window = new Window { Width = 700, Height = 500, Content = viewer };
        window.Show();
        viewer.Document = PdfDocument.Open(PdfViewerLinkCommentA11yTests.LinksAndCommentsPdf());
        // Stand-in for the rendered page (612 x 792 pt at the render DPI), as the zoom tests do.
        viewer.SinglePagePart.ContentGrid.Width = 612 * CanvasUnitsPerPoint;
        viewer.SinglePagePart.ContentGrid.Height = PageHeightPt * CanvasUnitsPerPoint;
        Settle(window);
        var peer = (PdfViewerAutomationPeer)ControlAutomationPeer.CreatePeerForElement(viewer);
        return (window, viewer, peer);
    }

    /// <summary>
    /// Where a PDF rectangle (bottom-left origin, points) is in window
    /// coordinates, through the overlay canvas's own transform to the window.
    /// </summary>
    private static Rect Expected(PdfViewerControl viewer, Window window,
        double left, double bottom, double right, double top)
    {
        var canvas = viewer.SinglePagePart.OverlayCanvas;
        var topLeft = canvas.TranslatePoint(
            new Point(left * CanvasUnitsPerPoint, (PageHeightPt - top) * CanvasUnitsPerPoint), window)!.Value;
        var bottomRight = canvas.TranslatePoint(
            new Point(right * CanvasUnitsPerPoint, (PageHeightPt - bottom) * CanvasUnitsPerPoint), window)!.Value;
        return new Rect(topLeft, bottomRight);
    }

    private static void ShouldMatch(Rect actual, Rect expected, string because)
    {
        actual.X.Should().BeApproximately(expected.X, Tolerance, because);
        actual.Y.Should().BeApproximately(expected.Y, Tolerance, because);
        actual.Width.Should().BeApproximately(expected.Width, Tolerance, because);
        actual.Height.Should().BeApproximately(expected.Height, Tolerance, because);
    }

    private static List<AutomationPeer> OfClass(AutomationPeer peer, string className) =>
        peer.GetChildren().Where(c => c.GetClassName() == className).ToList();

    private static List<AutomationPeer> Lines(PdfViewerAutomationPeer peer) =>
        OfClass(peer, "PdfPageText").Single().GetChildren()
            .Where(c => c.GetClassName() == "PdfTextLine").ToList();

    private static Rect ViewerRect(PdfViewerControl viewer, Window window) =>
        new(viewer.TranslatePoint(default, window)!.Value, viewer.Bounds.Size);

    [Fact]
    public async Task Link_ReportsItsOwnRectangle_NotTheViewport()
    {
        await OnUiThread(() =>
        {
            var (window, viewer, peer) = ShowSinglePage();

            var link = OfClass(peer, "PdfLink").First(l => l.GetName() == "Visit example site");
            var bounds = link.GetBoundingRectangle();

            bounds.Should().NotBe(ViewerRect(viewer, window), "#2477: the viewport is not where the link is");
            bounds.Should().NotBe(peer.GetBoundingRectangle());
            ShouldMatch(bounds, Expected(viewer, window, 70, 715, 250, 735), "the link's /Rect on screen");
            link.IsOffscreen().Should().BeFalse("the link is in view");

            window.Close();
            return true;
        });
    }

    [Fact]
    public async Task Bounds_FollowZoomAndScroll()
    {
        await OnUiThread(() =>
        {
            var (window, viewer, peer) = ShowSinglePage();
            var link = OfClass(peer, "PdfLink").First(l => l.GetName() == "Visit example site");
            var line = Lines(peer).First(l => l.GetName() == "Visit example site");
            var atOne = link.GetBoundingRectangle();
            var lineAtOne = line.GetBoundingRectangle();

            viewer.ZoomAt(2.0, new Point(0, 0));
            Settle(window);
            viewer.SinglePagePart.PdfScrollViewer.Offset = new Vector(40, 60);
            Settle(window);

            var zoomed = link.GetBoundingRectangle();
            ShouldMatch(zoomed, Expected(viewer, window, 70, 715, 250, 735), "the same /Rect after zoom and scroll");
            zoomed.Width.Should().BeApproximately(atOne.Width * 2, 1, "zoom 2 doubles the link on screen");
            zoomed.Should().NotBe(atOne);
            line.GetBoundingRectangle().Width.Should().BeApproximately(lineAtOne.Width * 2, 1,
                "the line is re-mapped on each read too");

            window.Close();
            return true;
        });
    }

    [Fact]
    public async Task TextLines_EachReportTheirOwnLine()
    {
        await OnUiThread(() =>
        {
            var (window, viewer, peer) = ShowSinglePage();
            var lines = Lines(peer);
            lines.Select(l => l.GetName()).Should().Equal("Visit example site", "See page two", "Tagged label");

            var rects = lines.Select(l => l.GetBoundingRectangle()).ToList();
            rects.Should().OnlyHaveUniqueItems("#2477: every line had the viewport's frame");
            var viewerRect = ViewerRect(viewer, window);
            // Helvetica 12 pt set at baselines 720, 690 and 300, from x = 72.
            double[] baselines = { 720, 690, 300 };
            for (int i = 0; i < rects.Count; i++)
            {
                var r = rects[i];
                r.Should().NotBe(viewerRect);
                var around = Expected(viewer, window, 70, baselines[i] - 5, 300, baselines[i] + 14);
                around.Contains(r).Should().BeTrue($"line {i + 1} ({r}) sits on its baseline, inside {around}");
                r.Height.Should().BeGreaterThan(around.Height / 3, "one 12 pt line high, not a sliver");
                r.X.Should().BeApproximately(Expected(viewer, window, 72, 0, 73, 1).X, 2, "starts at x = 72");
            }

            var group = OfClass(peer, "PdfPageText").Single();
            ShouldMatch(group.GetBoundingRectangle(), Expected(viewer, window, 0, 0, 612, PageHeightPt),
                "the page-text group is the page");

            window.Close();
            return true;
        });
    }

    [Fact]
    public async Task Comment_ReportsItsOwnRectangle()
    {
        await OnUiThread(() =>
        {
            var (window, viewer, peer) = ShowSinglePage();
            var comment = OfClass(peer, "PdfComment").Single();
            ShouldMatch(comment.GetBoundingRectangle(), Expected(viewer, window, 500, 700, 520, 720),
                "the note's /Rect on screen");
            window.Close();
            return true;
        });
    }

    [Fact]
    public async Task ScrolledOutOfView_IsOffscreen()
    {
        await OnUiThread(() =>
        {
            var (window, viewer, peer) = ShowSinglePage();
            viewer.ZoomAt(2.0, new Point(0, 0));
            Settle(window);
            // The top lines are at y ~ 140 DIPs at zoom 2; scroll the page well past them.
            viewer.SinglePagePart.PdfScrollViewer.Offset = new Vector(0, 1200);
            Settle(window);

            var link = OfClass(peer, "PdfLink").First(l => l.GetName() == "Visit example site");
            link.GetBoundingRectangle().Bottom.Should().BeLessThan(ViewerRect(viewer, window).Top);
            link.IsOffscreen().Should().BeTrue("the link is scrolled above the viewport");
            Lines(peer).First().IsOffscreen().Should().BeTrue();
            Lines(peer).Last().IsOffscreen().Should().BeFalse("\"Tagged label\" (y = 300 pt) is in view");

            window.Close();
            return true;
        });
    }

    [Fact]
    public async Task ContinuousView_BoundsAreOnThePagesSlot()
    {
        await OnUiThread(() =>
        {
            var viewer = new PdfViewerControl { ViewMode = PdfViewMode.Continuous, ZoomLevel = 1.0 };
            var window = new Window { Width = 800, Height = 600, Content = viewer };
            window.Show();
            viewer.Document = PdfDocument.Open(PdfViewerLinkCommentA11yTests.LinksAndCommentsPdf());
            Settle(window);
            var peer = (PdfViewerAutomationPeer)ControlAutomationPeer.CreatePeerForElement(viewer);

            var surface = viewer.ContinuousPart.PageSurface(1);
            surface.Should().NotBeNull("fixture: page 1 is realized");
            var topLeft = surface!.TranslatePoint(
                new Point(70 * DipsPerPoint, (PageHeightPt - 735) * DipsPerPoint), window)!.Value;

            var link = OfClass(peer, "PdfLink").First(l => l.GetName() == "Visit example site");
            var bounds = link.GetBoundingRectangle();
            bounds.X.Should().BeApproximately(topLeft.X, Tolerance);
            bounds.Y.Should().BeApproximately(topLeft.Y, Tolerance);
            bounds.Width.Should().BeApproximately(180 * DipsPerPoint, Tolerance);
            bounds.Height.Should().BeApproximately(20 * DipsPerPoint, Tolerance);

            window.Close();
            return true;
        });
    }

    [Fact]
    public async Task Unplaced_FallsBackToTheParent()
    {
        await OnUiThread(() =>
        {
            // Not in a window: nothing is laid out, so a peer reports its parent's
            // bounds as before rather than a made-up rectangle.
            var viewer = new PdfViewerControl
            {
                Document = PdfDocument.Open(PdfViewerLinkCommentA11yTests.LinksAndCommentsPdf()),
            };
            var peer = (PdfViewerAutomationPeer)ControlAutomationPeer.CreatePeerForElement(viewer);
            var link = OfClass(peer, "PdfLink").First();
            link.GetBoundingRectangle().Should().Be(peer.GetBoundingRectangle());
            return true;
        });
    }
}
