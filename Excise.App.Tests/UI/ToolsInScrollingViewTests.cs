using System;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AwesomeAssertions;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Xunit;
using Path = System.IO.Path;

namespace Excise.App.Tests.UI;

/// <summary>
/// The tools work in the scrolling view (#2873): picking one neither changes the view nor moves it, and it
/// works on the page it is pressed on, wherever that page is scrolled to.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class ToolsInScrollingViewTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("excise-2873-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { /* best effort */ }
    }

    [FixedAvaloniaTheory(Timeout = 90000)]
    [InlineData(1.0)]
    [InlineData(1.6)]
    public async Task ARedactionDrag_MarksTheAreaOnThePagePressed_AndTheViewStays(double zoom)
    {
        var (window, vm, viewer) = await OpenBetweenPagesAsync(zoom);
        var offset = Offset(viewer);

        vm.IsRedactionMode = true;
        await SettleAsync(window);
        viewer.ViewMode.Should().Be(PdfViewMode.Continuous);
        Offset(viewer).Should().Be(offset, "picking a tool doesn't move the pages");

        var area = new PdfRectangle(100, 690, 220, 740);
        await DragAsync(window, viewer, 2, area);

        Offset(viewer).Should().Be(offset);
        vm.CurrentPageIndex.Should().Be(1, "the page a tool is used on is the current one");
        var pending = vm.RedactionWorkflow.PendingRedactions.Should().ContainSingle().Subject;
        pending.PageNumber.Should().Be(2);
        var drawn = PdfCoordinateMapper.ToContentPoints(vm.PdfCoreDocument!.GetPage(2), pending.DrawnAreas.Single()).ToPdfRectangle().Normalize();
        ShouldBeNear(drawn, area);
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task ASquare_IsPlacedOnThePagePressed_AndItsOutlineFollowsTheDrag()
    {
        var (window, vm, viewer) = await OpenBetweenPagesAsync(1.25);
        await vm.ToggleSquareModeCommand.Execute();
        await SettleAsync(window);

        var area = new PdfRectangle(100, 690, 220, 740);
        var (start, end) = WindowPoints(window, viewer, 2, area);
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(end);
        window.UpdateLayout();
        var outline = viewer.ContinuousPart.LayerOn(2, PageLayer.Tool)!.Children.OfType<Rectangle>().Single(r => r.IsVisible);
        var shown = new Rect(outline.TranslatePoint(default, window)!.Value,
            outline.TranslatePoint(new Point(outline.Bounds.Width, outline.Bounds.Height), window)!.Value);
        Math.Abs(shown.X - start.X).Should().BeLessThan(1);
        Math.Abs(shown.Bottom - end.Y).Should().BeLessThan(1);
        window.MouseUp(end, MouseButton.Left);
        await SettleAsync(window);

        viewer.ViewMode.Should().Be(PdfViewMode.Continuous);
        vm.PdfCoreDocument!.GetPage(1).GetAnnotations().Should().BeEmpty();
        var square = vm.PdfCoreDocument.GetPage(2).GetAnnotations().Should().ContainSingle().Subject;
        square.Subtype.Should().Be(PdfAnnotationSubtype.Square);
        ShouldBeNear(square.Rect, area, 3);
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task APolyline_GoesOnAfterTheViewIsScrolledPastItsPage()
    {
        var (window, vm, viewer) = await OpenBetweenPagesAsync(1);
        await vm.TogglePolyLineModeCommand.Execute();
        await SettleAsync(window);

        Click(window, viewer, 2, 100, 740);
        Click(window, viewer, 2, 200, 700);
        // Scrolled so far that another page is the current one: the line is on page 2 still.
        viewer.TryScrollViewportBy(-250).Should().BeTrue();
        await SettleAsync(window);
        vm.CurrentPageIndex.Should().Be(0, "fixture: page 1 is the reader's page now");
        viewer.TryScrollViewportBy(250);
        await SettleAsync(window);
        Click(window, viewer, 2, 300, 740);
        viewer.FinishPathInProgress();
        await SettleAsync(window);

        var line = vm.PdfCoreDocument!.GetPage(2).GetAnnotations().Should().ContainSingle().Subject;
        line.Subtype.Should().Be(PdfAnnotationSubtype.PolyLine);
        line.Rect.Left.Should().BeApproximately(100, 6);
        line.Rect.Right.Should().BeApproximately(300, 6);
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task TypewriterBoxes_AreTypedOnBothPagesInView_AndStayWhenThePagesAreDrawnAgain()
    {
        var (window, vm, viewer) = await OpenBetweenPagesAsync(1);
        vm.IsTypewriterMode = true;
        await SettleAsync(window);
        viewer.ViewMode.Should().Be(PdfViewMode.Continuous);

        var onFirst = new PdfRectangle(80, 60, 260, 100);
        var onSecond = new PdfRectangle(100, 690, 280, 740);
        await DragAsync(window, viewer, 1, onFirst);
        window.KeyTextInput("first");
        await DragAsync(window, viewer, 2, onSecond);
        window.KeyTextInput("second");
        await SettleAsync(window);

        vm.TypewriterTextOperations.Select(o => (o.PageNumber, o.Text)).Should().Equal((1, "first"), (2, "second"));
        ShouldBeNear(vm.TypewriterTextOperations[1].Bounds, onSecond);
        ShownText(viewer, 1).Should().Equal("first");
        ShownText(viewer, 2).Should().Equal("second");

        viewer.ContinuousPart.RebuildContinuous();
        await SettleAsync(window);
        ShownText(viewer, 1).Should().Equal("first");
        ShownText(viewer, 2).Should().Equal("second");
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task AppliedRedactionsAndRevealedText_AreDrawnOnTheirPages()
    {
        var (window, _, viewer) = await OpenBetweenPagesAsync(1.6);
        var area = new PdfRectangle(100, 690, 220, 740);

        viewer.AddAppliedRedaction(PdfPageRect.FromContentPoints(2, area));
        viewer.HiddenTextHighlights = [new HiddenTextHighlight("under the box", PdfPageRect.FromContentPoints(1, new PdfRectangle(80, 60, 260, 100)), "a box")];
        await SettleAsync(window);

        var box = viewer.ContinuousPart.LayerOn(2, PageLayer.AppliedRedactions)!.Children.OfType<Rectangle>().Single();
        var (start, end) = WindowPoints(window, viewer, 2, area);
        var topLeft = box.TranslatePoint(default, window)!.Value;
        var bottomRight = box.TranslatePoint(new Point(box.Bounds.Width, box.Bounds.Height), window)!.Value;
        Point.Distance(topLeft, start).Should().BeLessThan(2);
        Point.Distance(bottomRight, end).Should().BeLessThan(2);
        viewer.ContinuousPart.LayerOn(1, PageLayer.HiddenText)!.Children.OfType<TextBlock>().Single().Text.Should().Be("under the box");

        viewer.ViewMode = PdfViewMode.SinglePage;
        await SettleAsync(window);
        viewer.PageLayerCanvas(PageLayer.AppliedRedactions).Children.Should().HaveCount(1, "the same box, on the same page, in single page");
        viewer.PageLayerCanvas(PageLayer.HiddenText).Children.Should().BeEmpty("that text is on another page");
        window.Close();
    }

    private static string?[] ShownText(PdfViewerControl viewer, int page) =>
        viewer.ContinuousPart.LayerOn(page, PageLayer.Typewriter)!.GetVisualDescendants().OfType<TextBox>().Select(b => b.Text).ToArray();

    /// <summary>Three pages, scrolled so that the end of page 1 and the start of page 2 are in view.</summary>
    private async Task<(MainWindow Window, MainWindowViewModel Vm, PdfViewerControl Viewer)> OpenBetweenPagesAsync(double zoom)
    {
        var path = Path.Combine(_dir, $"{Guid.NewGuid():N}.pdf");
        using (var document = PdfDocument.CreateNew())
        {
            for (var i = 0; i < 3; i++)
                document.Pages.AddBlank();
            document.Save(path);
        }
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        vm.ViewMode = PdfViewMode.Continuous;
        await vm.LoadDocumentAsync(path);
        var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;
        vm.ZoomLevel = zoom;
        await ViewerPages.WaitForPageShownAsync(window, viewer);
        var second = viewer.ContinuousPart.Slots![1];
        viewer.TryScrollViewportBy(second.TopDip - Offset(viewer) - 400);
        await SettleAsync(window);
        return (window, vm, viewer);
    }

    private static double Offset(PdfViewerControl viewer) => viewer.GetViewportDiagnostics().Offset.Y;

    private static async Task DragAsync(MainWindow window, PdfViewerControl viewer, int page, PdfRectangle area)
    {
        var (start, end) = WindowPoints(window, viewer, page, area);
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(end);
        window.MouseUp(end, MouseButton.Left);
        await SettleAsync(window);
    }

    private static void Click(MainWindow window, PdfViewerControl viewer, int page, double x, double y)
    {
        var at = WindowPoints(window, viewer, page, new PdfRectangle(x, y, x, y)).Start;
        window.MouseMove(at);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
    }

    private static (Point Start, Point End) WindowPoints(MainWindow window, PdfViewerControl viewer, int page, PdfRectangle area)
    {
        var at = viewer.GetViewerPositionForPageRect(page, area)!.Value;
        // The page is drawn inside the line around it.
        var edge = new Point(1, 1);
        return (viewer.TranslatePoint(at.TopLeft + edge, window)!.Value, viewer.TranslatePoint(at.BottomRight + edge, window)!.Value);
    }

    private static void ShouldBeNear(PdfRectangle actual, PdfRectangle expected, double within = 0.5)
    {
        actual.Left.Should().BeApproximately(expected.Left, within);
        actual.Bottom.Should().BeApproximately(expected.Bottom, within);
        actual.Right.Should().BeApproximately(expected.Right, within);
        actual.Top.Should().BeApproximately(expected.Top, within);
    }

    private static async Task SettleAsync(MainWindow window)
    {
        for (var i = 0; i < 4; i++)
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(30);
        }
    }
}
