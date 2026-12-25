using System;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Excise.App.SingleView;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>Page width on a phone without the blank margins (#2695).</summary>
[Collection("AvaloniaTests")]
public class SingleMainViewMarginTests
{
    private const double Middle = 306; // of a letter page, in points

    private static void Text(PdfGraphics g)
    {
        for (var y = 720; y > 72; y -= 14)
            g.DrawLine(72, y, 540, y, new PdfPen(PdfColor.Black, 1));
    }

    private static PrintedColumn? Measure(Action<PdfDocument, PdfPage> fill, int rotation = 0)
    {
        using var written = PdfDocument.CreateNew();
        fill(written, written.Pages.AddBlank());
        written.GetPage(1).Rotation = rotation;
        using var document = PdfDocument.Open(new MemoryStream(written.SaveToBytes()));
        return PrintedColumn.Measure(document.GetPage(1));
    }

    private static PrintedColumn? Drawn(Action<PdfGraphics> draw, int rotation = 0) => Measure((_, page) =>
    {
        using var g = page.GetGraphics();
        draw(g);
    }, rotation);

    /// <summary>In points from the left edge of a letter page, a little more than is printed and never less.</summary>
    private static void ShouldReach(PrintedColumn? column, double left, double right)
    {
        (column!.Value.Left * 0.75 + Middle).Should().BeInRange(left - 5, left);
        (column.Value.Right * 0.75 + Middle).Should().BeInRange(right, right + 5);
    }

    [Fact]
    public void WhateverShowsOnThePageCounts()
    {
        ShouldReach(Drawn(Text), 72, 540);
        ShouldReach(Drawn(g => { Text(g); g.DrawLine(20, 400, 40, 400, new PdfPen(PdfColor.Black, 0.25)); }), 20, 540);
        ShouldReach(Drawn(g => { g.DrawRectangle(0, 0, 612, 792, PdfBrush.White); Text(g); }), 72, 540);
        ShouldReach(Drawn(g => { g.DrawRectangle(0, 0, 612, 792, new PdfBrush(PdfColor.FromRgb(242, 242, 230))); Text(g); }), 0, 612);
        ShouldReach(Measure((document, page) =>
        {
            using (var g = page.GetGraphics())
                Text(g);
            document.AddTextField(1, new PdfRectangle(550, 300, 600, 320), "empty");
        }), 72, 600);
        Drawn(_ => { }).Should().BeNull();
    }

    [Fact]
    public void AShortLineIsNotBlownUp_AndATurnedPageIsMeasuredAsItIsSeen()
    {
        var line = Drawn(g => g.DrawLine(300, 400, 340, 400, new PdfPen(PdfColor.Black, 1)))!.Value;
        line.Width.Should().BeApproximately(816 * 0.5, 0.1);
        ((line.Left + line.Right) / 2).Should().BeApproximately((320 - Middle) / 0.75, 4);
        var corner = Drawn(g => g.DrawLine(1, 400, 10, 400, new PdfPen(PdfColor.Black, 1)))!.Value;
        corner.Left.Should().BeApproximately(-408, 0.1, "the page ends there");

        var turned = Drawn(Text, rotation: 90)!.Value; // 72 to 720 up the page is now across it
        (turned.Width * 0.75).Should().BeInRange(638, 656);
    }

    private static void Page(PdfDocument document, Action<PdfGraphics>? also = null)
    {
        using var g = document.Pages.AddBlank().GetGraphics();
        Text(g);
        also?.Invoke(g);
    }

    private static Rect OnScreen(SingleMainView view, int page, double left, double right) =>
        view.Viewer.GetViewerPositionForPageRect(page, new PdfRectangle(left, 300, right, 310))!.Value;

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task TheTextFillsTheScreen_DoesNotSlideSideways_AndTheSwitchBringsTheMarginsBack()
    {
        var (window, view, vm) = await SingleMainViewTests.OpenAsync(path =>
        {
            using var document = PdfDocument.CreateNew();
            for (var i = 0; i < 4; i++)
                Page(document);
            document.Save(path);
        });
        void Fills()
        {
            var text = OnScreen(view, vm.DisplayPageNumber, 72, 540);
            text.Left.Should().BeInRange(7, 14);
            text.Right.Should().BeInRange(412 - 14, 412 - 7);
        }
        (await UiWait.UntilAsync(() => vm.ZoomLevel > 0.6, window)).Should().BeTrue();
        Fills();
        var zoom = vm.ZoomLevel;

        var finger = window.TouchBegin(new Point(200, 600));
        window.TouchMove(finger, new Point(260, 500));
        window.TouchMove(finger, new Point(330, 400));
        view.Viewer.ContinuousPart.ContinuousScrollViewer.Offset.Y.Should().BeGreaterThan(50);
        Fills();
        // Held still before it lifts: three touches within a few milliseconds can count as a flick either way.
        await Task.Delay(100, TestContext.Current.CancellationToken);
        window.TouchEnd(finger, new Point(330, 400));

        vm.CurrentPageIndex = 2;
        await UiWait.UntilAsync(() => view.Margins!.IsDone, window);
        Fills();

        // Closer, the page moves every way, and page width is this width again.
        view.Viewer.ZoomAt(zoom * 2, new Point(0, 300));
        (await UiWait.UntilAsync(() => OnScreen(view, 3, 72, 540).Left > 0, window)).Should().BeTrue("what is at the left stays there");
        view.Viewer.HeldLeft.Should().BeNull();
        vm.Navigation.ZoomFitWidth();
        (await UiWait.UntilAsync(() => Math.Abs(OnScreen(view, 3, 72, 540).Left - 10) < 4, window)).Should().BeTrue();
        vm.ZoomLevel.Should().Be(zoom);

        vm.Navigation.CropsMargins = false;
        (await UiWait.UntilAsync(() => Math.Abs(OnScreen(view, 3, 0, 612).Left - 4) < 1, window)).Should().BeTrue();
        OnScreen(view, 3, 0, 612).Right.Should().BeApproximately(408, 1);
        window.Close();
    }

    /// <summary>Nothing may be cut off: a note in a margin and a sideways page make room for themselves when they come near.</summary>
    [FixedAvaloniaTheory(Timeout = 60000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APageThatNeedsMoreRoomGetsIt(bool sideways)
    {
        var (window, view, vm) = await SingleMainViewTests.OpenAsync(path =>
        {
            using var document = PdfDocument.CreateNew();
            for (var i = 1; i <= 12; i++)
                Page(document, i == 9 && !sideways ? g => g.DrawLine(590, 305, 606, 305, new PdfPen(PdfColor.Black, 1)) : null);
            if (sideways)
                document.GetPage(9).Rotation = 90;
            document.Save(path);
        });
        (await UiWait.UntilAsync(() => vm.ZoomLevel > 0.6, window)).Should().BeTrue();
        var zoom = vm.ZoomLevel;
        vm.CurrentPageIndex = 5;
        await UiWait.UntilAsync(() => view.Margins!.IsDone, window);
        vm.ZoomLevel.Should().Be(zoom, "it is still three pages away");

        vm.CurrentPageIndex = 8;
        (await UiWait.UntilAsync(() => view.Margins!.IsDone && vm.ZoomLevel < zoom, window)).Should().BeTrue();
        await UiWait.UntilAsync(() => false, window, TimeSpan.FromMilliseconds(300));
        vm.DisplayPageNumber.Should().Be(9, "the place is kept");
        var all = sideways
            ? view.Viewer.GetViewerPositionForPageRect(9, new PdfRectangle(72, 76, 540, 720))!.Value
            : OnScreen(view, 9, 72, 606);
        all.Left.Should().BeGreaterThanOrEqualTo(0);
        all.Right.Should().BeLessThanOrEqualTo(412);
        view.Viewer.ContinuousPart.ContinuousSlots![8].Bitmap.Should().NotBeNull();
        window.Close();
    }

    [FixedAvaloniaTheory(Timeout = 60000)]
    [InlineData(1.0)]
    [InlineData(1.2)]
    [InlineData(1.35)]
    [InlineData(1.6)]
    [InlineData(0)]
    public async Task AfterRotating_EveryPageInViewIsDrawn(double zoom)
    {
        var (window, view, vm) = await SingleMainViewTests.OpenAsync(path =>
        {
            using var document = PdfDocument.CreateNew();
            for (var i = 0; i < 4; i++)
                Page(document);
            document.Save(path);
        });
        await vm.GoToPageCommand.Execute(3);
        if (zoom > 0)
            vm.ZoomLevel = zoom;
        await UiWait.UntilAsync(() => Undrawn(view).Length == 0, window);
        var before = view.Viewer.ContinuousPart.ContinuousSlots;
        await vm.RotateViewRightCommand.Execute();
        await UiWait.UntilAsync(() => view.Viewer.ContinuousPart.ContinuousSlots != before, window);
        await UiWait.UntilAsync(() => Undrawn(view).Length == 0, window);
        Undrawn(view).Should().BeEmpty();
        window.Close();
    }

    [FixedAvaloniaTheory(Timeout = 60000)]
    [InlineData(1.0)]
    [InlineData(1.6)]
    public async Task AfterRotating_PagesOfTwoSizes_AreDrawn(double zoom)
    {
        var (window, view, vm) = await SingleMainViewTests.OpenAsync(path =>
        {
            using var document = PdfDocument.CreateNew();
            for (var i = 0; i < 12; i++)
            {
                Page(document);
                if (i % 2 == 1)
                    document.GetPage(i + 1).Rotation = 90;
            }
            document.Save(path);
        });
        vm.ZoomLevel = zoom;
        await vm.GoToPageCommand.Execute(9);
        await UiWait.UntilAsync(() => Undrawn(view).Length == 0, window);
        var before = view.Viewer.ContinuousPart.ContinuousSlots;
        await vm.RotateViewRightCommand.Execute();
        await UiWait.UntilAsync(() => view.Viewer.ContinuousPart.ContinuousSlots != before, window);
        await UiWait.UntilAsync(() => Undrawn(view).Length == 0, window);
        Undrawn(view).Should().BeEmpty();
        window.Close();
    }

    [FixedAvaloniaTheory(Timeout = 60000)]
    [InlineData(1.35)]
    [InlineData(0.83)]
    public async Task FarIntoALongDocument_EveryPageInViewIsDrawn(double zoom)
    {
        var (window, view, vm) = await SingleMainViewTests.OpenAsync(path =>
        {
            using var document = PdfDocument.CreateNew();
            for (var i = 0; i < 800; i++)
                Page(document);
            document.Save(path);
        });
        vm.ZoomLevel = zoom;
        await vm.GoToPageCommand.Execute(780);
        await UiWait.UntilAsync(() => view.Viewer.CurrentPage > 700 && Undrawn(view).Length == 0, window);
        view.Viewer.CurrentPage.Should().BeGreaterThan(700);
        Undrawn(view).Should().BeEmpty();
        window.Close();
    }

    /// <summary>The pages in view that show nothing, or that stand elsewhere than the viewer draws them for.</summary>
    private static string Undrawn(SingleMainView view)
    {
        var part = view.Viewer.ContinuousPart;
        var top = part.ContinuousScrollViewer.Offset.Y;
        var bottom = top + part.ContinuousScrollViewer.Viewport.Height;
        return string.Join("; ", part.ContinuousSlots!
            .Where(slot => slot.TopDip < bottom - 1 && slot.TopDip + slot.DisplayHeight > top + 1)
            .Select(slot => (slot, at: part.ContinuousItems.ContainerFromItem(slot)?.Bounds.Y))
            .Where(page => page.slot.Bitmap == null || page.at is not { } at || Math.Abs(at - page.slot.TopDip) > 1)
            .Select(page => $"page {page.slot.PageNumber} at {page.at}, expected {page.slot.TopDip}, view {top} to {bottom}"));
    }
}
