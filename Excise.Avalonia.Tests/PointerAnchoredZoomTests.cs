using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using AwesomeAssertions;
using Excise.Avalonia.Controls;
using Excise.Core.Document;

namespace Excise.Avalonia.Tests;

/// <summary>
/// #2390: Ctrl/⌘ + wheel, trackpad pinch and the macOS two-finger double-tap zoom around the
/// pointer. The document point under the pointer must stay within 2 px of where it was, and
/// the zoom must follow the size of the gesture instead of stepping once per event.
/// </summary>
public class PointerAnchoredZoomTests
{
    private const double AnchorTolerancePx = 2.0;

    private static Task<T> OnUiThread<T>(Func<T> body) =>
        HeadlessSessionGuard.Session().Dispatch(body, CancellationToken.None);

    [Theory]
    [InlineData(1.0, 0.0)]
    [InlineData(1.0, 1.0)]
    [InlineData(1.0, -1.0)]
    [InlineData(1.0, 0.1)]
    [InlineData(2.0, -0.05)]
    public void WheelZoomTarget_IsOneToolbarStepPerNotch_AndProportionalBelowIt(double zoom, double deltaY)
    {
        var target = PdfViewerControl.WheelZoomTarget(zoom, deltaY);

        target.Should().BeApproximately(zoom * Math.Pow(PdfViewerControl.WheelZoomStep, deltaY), 1e-9);
        if (Math.Abs(deltaY) < 1)
        {
            // A trackpad's small delta moves the zoom by less than one toolbar step.
            Math.Abs(Math.Log(target / zoom)).Should().BeLessThan(Math.Log(PdfViewerControl.WheelZoomStep));
        }
    }

    [Fact]
    public void PinchZoomTarget_AppliesTheRelativeMagnification()
    {
        PdfViewerControl.PinchZoomTarget(1.0, 0.1).Should().BeApproximately(1.1, 1e-9);
        PdfViewerControl.PinchZoomTarget(2.0, -0.05).Should().BeApproximately(1.9, 1e-9);
        PdfViewerControl.PinchZoomTarget(1.0, -5).Should().BeApproximately(0.5, 1e-9, "one event cannot collapse the zoom");
    }

    [Theory]
    [InlineData(1.0, 1.6, 420, 260)]
    [InlineData(1.6, 0.8, 150, 330)]
    [InlineData(1.0, 2.5, 600, 60)]
    public async Task ContinuousView_ZoomAt_KeepsThePointUnderThePointer(double from, double to, double pointerX, double pointerY)
    {
        await OnUiThread(() =>
        {
            using var doc = BlankDocument(12);
            var (window, viewer) = ShowContinuous(doc, from);

            var scroller = viewer.ContinuousPart.ContinuousScrollViewer;
            scroller.Offset = new Vector(scroller.Offset.X, 1500);
            Settle(window);
            var pointer = new Point(pointerX, pointerY);
            var before = ContinuousPagePointAt(viewer, pointer);

            viewer.ZoomAt(to, pointer);
            Settle(window);

            viewer.ZoomLevel.Should().BeApproximately(to, 1e-9);
            var after = ContinuousPagePointAt(viewer, pointer);
            after.Page.Should().Be(before.Page, "the same page stays under the pointer");
            ((after.X - before.X) * to).Should().BeInRange(-AnchorTolerancePx, AnchorTolerancePx,
                "the document point under the pointer stays put horizontally");
            ((after.Y - before.Y) * to).Should().BeInRange(-AnchorTolerancePx, AnchorTolerancePx,
                "the document point under the pointer stays put vertically");

            window.Close();
            return true;
        });
    }

    [Fact]
    public async Task ContinuousView_CtrlWheel_ZoomsByTheDelta_AroundThePointer()
    {
        await OnUiThread(() =>
        {
            using var doc = BlankDocument(12);
            var (window, viewer) = ShowContinuous(doc, 1.0);
            var scroller = viewer.ContinuousPart.ContinuousScrollViewer;
            scroller.Offset = new Vector(scroller.Offset.X, 900);
            Settle(window);
            var pointer = new Point(380, 200);
            var before = ContinuousPagePointAt(viewer, pointer);

            // Ten small trackpad deltas: smooth, not ten toolbar steps.
            for (int i = 0; i < 10; i++)
                window.MouseWheel(pointer, new Vector(0, 0.05), RawInputModifiers.Control);
            Settle(window);

            var expected = Math.Pow(PdfViewerControl.WheelZoomStep, 0.5);
            viewer.ZoomLevel.Should().BeApproximately(expected, 1e-6,
                "ten deltas of 0.05 zoom as much as half a notch");
            scroller.Offset.Y.Should().BeGreaterThan(0, "fixture: scrolled into the document");
            var after = ContinuousPagePointAt(viewer, pointer);
            after.Page.Should().Be(before.Page);
            ((after.Y - before.Y) * viewer.ZoomLevel).Should().BeInRange(-AnchorTolerancePx, AnchorTolerancePx);
            ((after.X - before.X) * viewer.ZoomLevel).Should().BeInRange(-AnchorTolerancePx, AnchorTolerancePx);

            // A mouse notch is still one toolbar step.
            window.MouseWheel(pointer, new Vector(0, 1), RawInputModifiers.Control);
            Settle(window);
            viewer.ZoomLevel.Should().BeApproximately(expected * PdfViewerControl.WheelZoomStep, 1e-6);

            window.Close();
            return true;
        });
    }

    [Fact]
    public async Task ContinuousView_Pinch_ZoomsAroundThePointer_AndRendersOnlyWhenItEnds()
    {
        await OnUiThread(() =>
        {
            using var doc = BlankDocument(12);
            var (window, viewer) = ShowContinuous(doc, 1.0);
            var scroller = viewer.ContinuousPart.ContinuousScrollViewer;
            scroller.Offset = new Vector(scroller.Offset.X, 1200);
            Settle(window);
            var pointer = new Point(300, 250);
            var before = ContinuousPagePointAt(viewer, pointer);

            RaiseGesture(viewer, window, pointer, InputElement.PointerTouchPadGestureMagnifyStartedEvent);
            for (int i = 0; i < 5; i++)
            {
                RaiseMagnify(viewer, window, pointer, 0.1);
                Settle(window);
                viewer.ContinuousPart.DeferTileRenders.Should().BeTrue("no tile renders while the pinch runs");
            }

            viewer.ZoomLevel.Should().BeApproximately(Math.Pow(1.1, 5), 1e-6);
            var after = ContinuousPagePointAt(viewer, pointer);
            after.Page.Should().Be(before.Page);
            ((after.Y - before.Y) * viewer.ZoomLevel).Should().BeInRange(-AnchorTolerancePx, AnchorTolerancePx);
            ((after.X - before.X) * viewer.ZoomLevel).Should().BeInRange(-AnchorTolerancePx, AnchorTolerancePx);

            RaiseGesture(viewer, window, pointer, InputElement.PointerTouchPadGestureMagnifyEndedEvent);
            viewer.ContinuousPart.DeferTileRenders.Should().BeFalse("the pinch's end renders the final zoom");

            window.Close();
            return true;
        });
    }

    [Fact]
    public async Task SinglePageView_ZoomAt_KeepsThePointUnderThePointer()
    {
        await OnUiThread(() =>
        {
            var viewer = new PdfViewerControl();
            var window = new Window { Width = 700, Height = 500, Content = viewer };
            window.Show();
            // Stand-in for a rendered page: the content the wrapper scales.
            viewer.SinglePagePart.ContentGrid.Width = 816;
            viewer.SinglePagePart.ContentGrid.Height = 1056;
            Settle(window);
            viewer.ZoomAt(1.5, new Point(0, 0));
            Settle(window);
            var scroller = viewer.SinglePagePart.PdfScrollViewer;
            scroller.Offset = new Vector(120, 300);
            Settle(window);

            var pointer = new Point(250, 180);
            var before = viewer.TranslatePoint(pointer, viewer.SinglePagePart.ContentGrid)!.Value;

            viewer.ZoomAt(2.4, pointer);
            Settle(window);

            var after = viewer.TranslatePoint(pointer, viewer.SinglePagePart.ContentGrid)!.Value;
            var scale = viewer.SinglePagePart.ZoomHost.Bounds.Width / 816;
            ((after.X - before.X) * scale).Should().BeInRange(-AnchorTolerancePx, AnchorTolerancePx);
            ((after.Y - before.Y) * scale).Should().BeInRange(-AnchorTolerancePx, AnchorTolerancePx);

            window.Close();
            return true;
        });
    }

    [Fact]
    public async Task SmartMagnify_GoesTo100Percent_AndBack()
    {
        await OnUiThread(() =>
        {
            using var doc = BlankDocument(4);
            var (window, viewer) = ShowContinuous(doc, 0.6);
            var pointer = new Point(300, 200);

            RaiseGesture(viewer, window, pointer, MacOSEvents.SmartMagnifyEvent);
            Settle(window);
            viewer.ZoomLevel.Should().BeApproximately(1.0, 1e-9);

            RaiseGesture(viewer, window, pointer, MacOSEvents.SmartMagnifyEvent);
            Settle(window);
            viewer.ZoomLevel.Should().BeApproximately(0.6, 1e-9);

            window.Close();
            return true;
        });
    }

    [Fact]
    public async Task ZoomAt_ClampsToTheGestureRange()
    {
        await OnUiThread(() =>
        {
            var viewer = new PdfViewerControl();
            viewer.ZoomAt(50, new Point(0, 0));
            viewer.ZoomLevel.Should().Be(PdfViewerControl.GestureMaximumZoom);
            viewer.ZoomAt(0.01, new Point(0, 0));
            viewer.ZoomLevel.Should().Be(PdfViewerControl.GestureMinimumZoom);
            return true;
        });
    }

    private static PdfDocument BlankDocument(int pages)
    {
        var doc = PdfDocument.CreateNew();
        for (int i = 0; i < pages; i++)
            doc.Pages.AddBlank(612, 792);
        return doc;
    }

    private static (Window Window, PdfViewerControl Viewer) ShowContinuous(PdfDocument doc, double zoom)
    {
        var viewer = new PdfViewerControl { ViewMode = PdfViewMode.Continuous, ZoomLevel = zoom };
        var window = new Window { Width = 800, Height = 600, Content = viewer };
        window.Show();
        viewer.Document = doc;
        Settle(window);
        viewer.ContinuousPart.ContinuousSlots.Should().NotBeNullOrEmpty("fixture: the continuous view laid out its pages");
        return (window, viewer);
    }

    /// <summary>
    /// The page under <paramref name="pointer"/> and the point on it in zoom-1 DIPs, mapped
    /// through the visual tree (not the zoom code's own arithmetic): the items panel's
    /// coordinates include the scroll offset, and each page is centred in it.
    /// </summary>
    private static (int Page, double X, double Y) ContinuousPagePointAt(PdfViewerControl viewer, Point pointer)
    {
        var items = viewer.ContinuousPart.ContinuousItems;
        var p = viewer.TranslatePoint(pointer, items)!.Value;
        var zoom = viewer.ZoomLevel;
        foreach (var slot in viewer.ContinuousPart.ContinuousSlots!)
        {
            if (p.Y >= slot.TopDip && p.Y < slot.TopDip + slot.DisplayHeight)
            {
                var left = (items.Bounds.Width - slot.DisplayWidth) / 2;
                return (slot.PageNumber, (p.X - left) / zoom, (p.Y - slot.TopDip) / zoom);
            }
        }
        throw new InvalidOperationException($"fixture: no page under {pointer} (content point {p})");
    }

    private static void RaiseMagnify(PdfViewerControl viewer, Window window, Point pointer, double magnification)
    {
        var position = viewer.TranslatePoint(pointer, window)!.Value;
        viewer.RaiseEvent(new PointerDeltaEventArgs(
            InputElement.PointerTouchPadGestureMagnifyEvent, viewer, TouchPad, window, position, 0,
            new PointerPointProperties(), KeyModifiers.None, new Vector(magnification, magnification)));
    }

    private static void RaiseGesture<TArgs>(PdfViewerControl viewer, Window window, Point pointer, global::Avalonia.Interactivity.RoutedEvent<TArgs> routedEvent)
        where TArgs : global::Avalonia.Interactivity.RoutedEventArgs
    {
        var position = viewer.TranslatePoint(pointer, window)!.Value;
        global::Avalonia.Interactivity.RoutedEventArgs args = routedEvent switch
        {
            _ when ReferenceEquals(routedEvent, InputElement.PointerTouchPadGestureMagnifyStartedEvent) =>
                new PointerTouchPadGestureStartedEventArgs(InputElement.PointerTouchPadGestureMagnifyStartedEvent, viewer, TouchPad, window, position, 0, new PointerPointProperties(), KeyModifiers.None),
            _ when ReferenceEquals(routedEvent, InputElement.PointerTouchPadGestureMagnifyEndedEvent) =>
                new PointerTouchPadGestureEndedEventArgs(InputElement.PointerTouchPadGestureMagnifyEndedEvent, viewer, TouchPad, window, position, 0, new PointerPointProperties(), KeyModifiers.None),
            _ => new PointerEventArgs(MacOSEvents.SmartMagnifyEvent, viewer, TouchPad, window, position, 0, new PointerPointProperties(), KeyModifiers.None),
        };
        viewer.RaiseEvent(args);
    }

    private static readonly IPointer TouchPad = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, isPrimary: true);

    private static void Settle(Window window)
    {
        for (int i = 0; i < 4; i++)
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
    }
}
