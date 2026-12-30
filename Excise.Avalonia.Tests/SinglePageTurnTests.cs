using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AwesomeAssertions;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Drawing;
using Excise.Fonts;
using Excise.Objects.Primitives;
using Xunit;

namespace Excise.Avalonia.Tests;

/// <summary>Where one page shows at a time, a turn never shows a white page: the old one stays until the next is drawn.</summary>
public class SinglePageTurnTests
{
    [Fact]
    public Task ATurn_KeepsThePageOnScreen_UntilTheNextIsDrawn() => OnShownPage((window, viewer) =>
    {
        using var hold = new ManualResetEventSlim(false);
        var view = viewer.ContinuousPart;
        view.ContinuousBandRenderStartingForTests = page =>
        {
            if (page == 3) hold.Wait(TimeSpan.FromSeconds(30));
        };
        try
        {
            viewer.CurrentPage = 3;
            Pump(window, 10);

            view.ShownAlone!.PageNumber.Should().Be(1, "page 3 isn't drawn yet");
            view.ShownAlone.Bitmap.Should().NotBeNull();
            viewer.IsLoading.Should().BeTrue();

            hold.Set();
            RunUntil(window, () => !viewer.IsLoading);
            view.ShownAlone!.PageNumber.Should().Be(3);
            view.ShownAlone.Bitmap.Should().NotBeNull();
        }
        finally
        {
            hold.Set();
            view.ContinuousBandRenderStartingForTests = null;
        }
    });

    [Fact]
    public Task ATurnDuringATurn_EndsOnTheLastPageAskedFor() => OnShownPage((window, viewer) =>
    {
        using var hold = new ManualResetEventSlim(false);
        var view = viewer.ContinuousPart;
        view.ContinuousBandRenderStartingForTests = page =>
        {
            if (page == 3) hold.Wait(TimeSpan.FromSeconds(30));
        };
        try
        {
            viewer.CurrentPage = 3;
            Pump(window, 5);
            viewer.CurrentPage = 4;
            hold.Set();
            RunUntil(window, () => !viewer.IsLoading);
            Pump(window, 10);

            viewer.CurrentPage.Should().Be(4);
            view.ShownAlone!.PageNumber.Should().Be(4);
        }
        finally
        {
            hold.Set();
            view.ContinuousBandRenderStartingForTests = null;
        }
    });

    [Fact]
    public Task APagePassed_IsNoLongerDrawn_AndIsDrawnWhenTurnedBackTo() => OnShownPage((window, viewer) =>
    {
        using var hold = new ManualResetEventSlim(false);
        var starts = 0;
        var view = viewer.ContinuousPart;
        view.ContinuousBandRenderStartingForTests = page =>
        {
            if (page != 3) return;
            Interlocked.Increment(ref starts);
            hold.Wait(TimeSpan.FromSeconds(30));
        };
        try
        {
            viewer.CurrentPage = 3;
            RunUntil(window, () => Volatile.Read(ref starts) == 1);
            viewer.CurrentPage = 5;
            Pump(window, 5);
            viewer.CurrentPage = 3;
            Pump(window, 5);
            hold.Set();
            RunUntil(window, () => !viewer.IsLoading);

            Volatile.Read(ref starts).Should().BeGreaterThan(1, "the first drawing was stopped");
            view.ShownAlone!.PageNumber.Should().Be(3);
            view.ShownAlone.Bitmap.Should().NotBeNull();
        }
        finally
        {
            hold.Set();
            view.ContinuousBandRenderStartingForTests = null;
        }
    });

    [Fact]
    public Task ARedraw_KeepsThePageOnScreen() => OnShownPage((window, viewer) =>
    {
        using var hold = new ManualResetEventSlim(false);
        var view = viewer.ContinuousPart;
        view.ContinuousBandRenderStartingForTests = _ => hold.Wait(TimeSpan.FromSeconds(30));
        try
        {
            viewer.RenderVersion++;
            for (var i = 0; i < 10; i++)
            {
                Pump(window, 1);
                view.ShownAlone!.Bitmap.Should().NotBeNull("a redraw replaces the picture and never removes it first");
            }
            hold.Set();
            RunUntil(window, () => !viewer.IsLoading);
        }
        finally
        {
            hold.Set();
            view.ContinuousBandRenderStartingForTests = null;
        }
    });

    [Fact]
    public Task APageThatCantBeDrawn_ShowsTheError_AndTheNextTurnClearsIt() => OnShownPage((window, viewer) =>
    {
        var view = viewer.ContinuousPart;
        view.ContinuousBandRenderStartingForTests = page =>
        {
            if (page == 3) throw new InvalidOperationException("broken page");
        };
        try
        {
            viewer.CurrentPage = 3;
            RunUntil(window, () => viewer.HasError);
            viewer.ErrorMessage.Should().Contain("broken page");
            viewer.IsLoading.Should().BeFalse();
            view.ShownAlone!.PageNumber.Should().Be(3, "staying on page 1 would name the wrong page");

            viewer.CurrentPage = 2;
            RunUntil(window, () => !viewer.IsLoading);
            viewer.HasError.Should().BeFalse();
            view.ShownAlone!.PageNumber.Should().Be(2);
        }
        finally
        {
            view.ContinuousBandRenderStartingForTests = null;
        }
    });

    [Fact]
    public Task SwitchingViews_KeepsThePicture() => OnShownPage((window, viewer) =>
    {
        var view = viewer.ContinuousPart;
        foreach (var mode in new[] { PdfViewMode.Continuous, PdfViewMode.SinglePage })
        {
            viewer.ViewMode = mode;
            window.UpdateLayout();
            view.ContinuousSlots![viewer.CurrentPage - 1].Bitmap.Should().NotBeNull($"the page was drawn before the switch to {mode}");
            RunUntil(window, () => !viewer.IsLoading);
        }
    });

    [Fact]
    public Task SwitchingViews_KeepsThePlaceOnThePage() => OnShownPage((window, viewer) =>
    {
        var view = viewer.ContinuousPart;
        double Fraction()
        {
            var slot = view.ContinuousSlots![viewer.CurrentPage - 1];
            return (view.ContinuousScrollViewer.Offset.Y - slot.TopDip) / slot.DisplayHeight;
        }
        void ScrollTo(double fraction)
        {
            var slot = view.ContinuousSlots![1];
            view.ContinuousScrollViewer.Offset = new Vector(0, slot.TopDip + (fraction * slot.DisplayHeight));
            Pump(window, 5);
            viewer.CurrentPage.Should().Be(2);
            Fraction().Should().BeApproximately(fraction, 0.001);
        }

        viewer.ViewMode = PdfViewMode.Continuous;
        Pump(window, 5);
        ScrollTo(0.05);
        viewer.ViewMode = PdfViewMode.SinglePage;
        Pump(window, 10);
        viewer.CurrentPage.Should().Be(2);
        Fraction().Should().BeApproximately(0.05, 0.01);

        ScrollTo(0.3);
        viewer.ViewMode = PdfViewMode.Continuous;
        Pump(window, 10);
        viewer.CurrentPage.Should().Be(2);
        Fraction().Should().BeApproximately(0.3, 0.01);
    });

    [Fact]
    public Task APageSmallerThanTheWindow_StandsInItsMiddle() => OnShownPage((window, viewer) =>
    {
        viewer.ZoomLevel = 0.4;
        Pump(window, 5);
        RunUntil(window, () => !viewer.IsLoading);

        var page = viewer.ContinuousPart.OverlayOn(1)!;
        var middle = page.TranslatePoint(new Point(page.Width / 2, page.Height / 2), viewer)!.Value;
        middle.X.Should().BeApproximately(viewer.Bounds.Width / 2, 10);
    });

    [Theory]
    [InlineData(PdfViewMode.SinglePage)]
    [InlineData(PdfViewMode.Continuous)]
    public Task EverythingOnAPage_StartsWhereItsPictureDoes(PdfViewMode mode) => OnShownPage((window, viewer) =>
    {
        viewer.ViewMode = mode;
        viewer.ContinuousPart.OverlayOn(1);
        Pump(window, 5);

        var page = viewer.ContinuousPart.ContinuousItems!.GetVisualDescendants().OfType<Border>()
            .First(b => b.DataContext is PdfPageSlot { PageNumber: 1 } && b.Child is Panel);
        var parts = ((Panel)page.Child!).Children.Where(part => part.IsVisible).ToList();
        parts.Should().HaveCountGreaterThan(5);
        parts.Should().OnlyContain(part => part.TranslatePoint(default, page) == new Point(0, 0));
    });

    [Fact]
    public Task AViewerPutBackInAWindow_ShowsItsPageAgain() => OnShownPage((window, viewer) =>
    {
        viewer.CurrentPage = 2;
        RunUntil(window, () => !viewer.IsLoading);

        window.Content = null;
        Pump(window, 3);
        window.Content = viewer;
        Pump(window, 3);
        RunUntil(window, () => !viewer.IsLoading && viewer.ContinuousPart.ShownAlone?.Bitmap != null);

        viewer.ContinuousPart.ShownAlone!.PageNumber.Should().Be(2);
    });

    [Fact]
    public Task ABarThatTakesAStripOfTheView_KeepsThePicture() => OnShownPage((window, viewer) =>
    {
        var page = viewer.ContinuousPart.ShownAlone!;
        var picture = page.Bitmap;
        var height = page.TileDisplayHeight;

        window.Height = 500;
        Pump(window, 5);
        page.Bitmap.Should().BeSameAs(picture, "it holds all that shows");
        window.Height = 600;
        Pump(window, 5);
        page.Bitmap.Should().BeSameAs(picture);

        window.Height = 200;
        Pump(window, 5);
        page.TileDisplayHeight.Should().BeLessThan(height, "a picture far larger than the view isn't kept");
    });

    [Fact]
    public Task PagesLongPassed_GiveBackTheirPartsAndContent() => OnShownPage((window, viewer) =>
    {
        var view = viewer.ContinuousPart;
        for (var page = 2; page <= 5; page++)
        {
            viewer.CurrentPage = page;
            RunUntil(window, () => !viewer.IsLoading && view.ShownAlone!.PageNumber == page && view.ContinuousInFlightCount == 0);
            Pump(window, 5);
        }

        var pages = view.ContinuousCacheEntriesForTests().Select(tile => tile.Key.Page).Distinct().ToList();
        pages.Should().Contain(5).And.NotContain(1);
        pages.Count.Should().BeLessThanOrEqualTo(ContinuousTileStore.PagesKeptWhenShownAlone);
        RunUntil(window, () => !ContentIsDecoded(viewer, 1) && !ContentIsDecoded(viewer, 2) && !ContentIsDecoded(viewer, 3));

        viewer.CurrentPage = 1;
        RunUntil(window, () => !viewer.IsLoading && view.ShownAlone!.PageNumber == 1);
        view.ShownAlone!.Bitmap.Should().NotBeNull("the page is drawn again");
    });

    private static bool ContentIsDecoded(PdfViewerControl viewer, int page)
    {
        var document = viewer.Document!;
        return ((PdfStream)document.Resolve(document.GetPage(page).Dictionary.GetOptional("Contents")!)).IsDecoded;
    }

    private static Task OnShownPage(Action<Window, PdfViewerControl> test) =>
        HeadlessSessionGuard.Session().Dispatch(() =>
        {
            using var document = PdfDocument.Open(FivePages());
            var viewer = new PdfViewerControl();
            var window = new Window { Width = 800, Height = 600, Content = viewer };
            window.Show();
            try
            {
                viewer.Document = document;
                RunUntil(window, () => !viewer.IsLoading && viewer.ContinuousPart.ShownAlone?.Bitmap != null);
                test(window, viewer);
            }
            finally
            {
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
            return true;
        }, TestContext.Current.CancellationToken);

    private static byte[] FivePages()
    {
        using var document = PdfDocument.CreateNew();
        for (var number = 1; number <= 5; number++)
        {
            using var graphics = document.Pages.AddBlank(612, 792).GetGraphics();
            graphics.DrawString($"Page {number}", PdfFont.Helvetica(40), PdfBrush.Black, 72, 600);
            graphics.Flush();
        }
        return document.SaveToBytes();
    }

    private static void Pump(Window window, int times)
    {
        for (var i = 0; i < times; i++)
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
    }

    private static void RunUntil(Window window, Func<bool> done)
    {
        var waited = Stopwatch.StartNew();
        do
            Pump(window, 1);
        while (!done() && waited.Elapsed < TimeSpan.FromSeconds(10));
        done().Should().BeTrue();
    }
}
