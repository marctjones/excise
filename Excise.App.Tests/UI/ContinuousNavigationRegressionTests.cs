using System;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Avalonia.Controls;
using Avalonia.Threading;
using Excise.Avalonia.Controls;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// Programmatic page navigation must survive continuous mode.
///
/// Found by the v2.28.0 release gate. Making continuous scroll the default
/// exposed a latent bug in the viewer:
///
///   ScrollToPageContinuous sets ScrollViewer.Offset. A ScrollViewer CLAMPS
///   Offset to its extent, and before layout has run the extent is 0 — so the
///   assignment silently becomes Offset.Y = 0. The scroll handler then computes
///   "topmost visible page = 1" and OVERWRITES CurrentPage back to 1, swallowing
///   the navigation. Worse, when the document had only just loaded, the slots
///   were still null and the navigation was dropped before it was even attempted.
///
/// For a user, that is: open a document, immediately click an outline entry / type
/// a page number / jump to a search hit — and land on page 1 with no feedback.
///
/// It was invisible while single-page was the default, which is exactly why the
/// default change had to be gated. These tests pin the behaviour so it cannot
/// regress the next time the continuous scroll pipeline is touched.
/// </summary>
[Collection("AvaloniaTests")]
public class ContinuousNavigationRegressionTests : IDisposable
{
    private readonly List<string> _folders = [];

    public void Dispose()
    {
        foreach (var folder in _folders)
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { }
    }

    private string TempPdf(string name)
    {
        var dir = Path.Combine(Path.GetTempPath(), "excise-nav-" + Guid.NewGuid().ToString("N"));
        _folders.Add(dir);
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, name);
    }

    /// <summary>
    /// The items panel sized the pages of a newly opened document from the previous one's, so the
    /// scroll bar's end came before the document's: the last page drew white under an earlier
    /// page's number.
    /// </summary>
    [FixedAvaloniaFact(Timeout = 30000)]
    public async Task OpeningADocumentOfTallerPages_MeasuresItsOwnPages_SoTheEndIsItsLastPage()
    {
        var small = TempPdf("small.pdf");
        WriteBlankPages(small, 3, 400);
        var tall = TempPdf("tall.pdf");
        WriteBlankPages(tall, 9, 1200);

        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 900, Height = 600 };
        window.Show();
        await vm.LoadDocumentAsync(small);
        await Task.Delay(500);
        await vm.LoadDocumentAsync(tall);
        await Task.Delay(800);
        window.UpdateLayout();

        var scroller = window.FindControl<PdfViewerControl>("PdfViewerControl")!.ContinuousPart.ContinuousScrollViewer!;
        scroller.Extent.Height.Should().BeGreaterThan(9 * 1200 * vm.ZoomLevel, "nine pages of 1200 points are in it");
        scroller.Offset = new global::Avalonia.Vector(0, scroller.Extent.Height);
        await Task.Delay(800);

        vm.CurrentPageIndex.Should().Be(8);
        window.Close();

        static void WriteBlankPages(string path, int count, double height)
        {
            using var document = Excise.Core.Document.PdfDocument.CreateNew();
            for (int i = 0; i < count; i++)
                document.Pages.AddBlank(612, height);
            document.Save(path);
        }
    }

    /// <summary>
    /// The viewer kept the scroll position of a closed document, so the next one opened partway down (#2678).
    /// </summary>
    [FixedAvaloniaFact(Timeout = 30000)]
    public async Task OpeningADocumentAfterClosingAScrolledOne_StartsAtItsTop()
    {
        var first = TempPdf("first.pdf");
        TestPdfGenerator.CreateMultiPagePdf(first, pageCount: 8);
        var second = TempPdf("second.pdf");
        TestPdfGenerator.CreateMultiPagePdf(second, pageCount: 3);

        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 900, Height = 600 };
        window.Show();
        await vm.LoadDocumentAsync(first);
        vm.CurrentPageIndex = 5;
        await Task.Delay(800);
        await vm.CloseDocumentCommand.Execute();
        await Task.Delay(300);
        await vm.LoadDocumentAsync(second);
        await Task.Delay(800);

        var scroller = window.FindControl<PdfViewerControl>("PdfViewerControl")!.ContinuousPart.ContinuousScrollViewer!;
        vm.CurrentPageIndex.Should().Be(0);
        scroller.Offset.Y.Should().BeLessThan(50, "the first page's top is on screen");
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 20000)]
    public async Task NavigatingImmediatelyAfterOpen_IsNotSwallowedByTheScrollSync()
    {
        var path = TempPdf("continuous-nav.pdf");
        TestPdfGenerator.CreateMultiPagePdf(path, pageCount: 8);

        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();

        await vm.LoadDocumentAsync(path);

        vm.IsContinuousView.Should().BeTrue("continuous scroll is the default view mode");

        // The instant after open — before layout has necessarily settled. This is
        // the exact window in which the navigation used to be lost.
        vm.CurrentPageIndex = 4;

        await KeyboardTestHelpers.FlushDispatcherAsync();
        window.UpdateLayout();
        await KeyboardTestHelpers.FlushDispatcherAsync();

        vm.CurrentPageIndex.Should().Be(4,
            "a page set programmatically must stick. The ScrollViewer clamps Offset to a " +
            "not-yet-computed extent, and the scroll handler then derives CurrentPage from " +
            "that stale offset and snaps the user back to page 1.");
    }

    [FixedAvaloniaFact(Timeout = 20000)]
    public async Task ScrollDrivenPageSync_StillWorksAfterAPendingNavigationResolves()
    {
        // The inverse guard. The fix suppresses the scroll->CurrentPage sync while a
        // programmatic jump is in flight. If that suppression ever failed to clear,
        // the page number would freeze while the user scrolls — trading a lost jump
        // for a dead page counter.
        var path = TempPdf("continuous-nav-sync.pdf");
        TestPdfGenerator.CreateMultiPagePdf(path, pageCount: 8);

        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();

        await vm.LoadDocumentAsync(path);

        vm.CurrentPageIndex = 3;
        await KeyboardTestHelpers.FlushDispatcherAsync();
        window.UpdateLayout();
        await KeyboardTestHelpers.FlushDispatcherAsync();

        vm.CurrentPageIndex.Should().Be(3);

        // And a subsequent navigation still lands — proving the pending-page latch
        // was released rather than left permanently engaged.
        vm.CurrentPageIndex = 6;
        await KeyboardTestHelpers.FlushDispatcherAsync();
        window.UpdateLayout();
        await KeyboardTestHelpers.FlushDispatcherAsync();

        vm.CurrentPageIndex.Should().Be(6,
            "the pending-navigation latch must clear once the jump lands, or every later " +
            "scroll/navigation is silently ignored");
    }

    /// <summary>
    /// #1842 step 0 (c): the scroll → page → scroll loop. A scroll derives
    /// <c>CurrentPage</c> from the offset (the top-edge anchor, #1650); that write must
    /// not come back as a "go to page" that snaps the reader to the page's top. The
    /// guard is <c>_syncingPageFromScroll</c>, set around the write and read by
    /// <c>OnCurrentPageChanged</c>; the split puts the write in the continuous view
    /// and the reaction in the facade, which is exactly where such a guard gets lost.
    /// </summary>
    [FixedAvaloniaFact(Timeout = 30000)]
    public async Task ScrollDerivedPageChange_DoesNotScrollBackToThePageTop()
    {
        var path = TempPdf("continuous-scroll-anchor.pdf");
        TestPdfGenerator.CreateMultiPagePdf(path, pageCount: 8);

        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        try
        {
            await vm.LoadDocumentAsync(path);
            vm.IsContinuousView.Should().BeTrue("continuous scroll is the default view mode");

            var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;
            var cont = viewer.ContinuousPart.ContinuousScrollViewer!;
            var items = viewer.ContinuousPart.ContinuousItems!;
            // Settled means the extent is there AND the scrolls the load posted (ShowAt,
            // RebuildContinuous: "scroll to CurrentPage", read when they run) have run: a
            // flush leaves the offset where it was. The extent is often there before the
            // first flush, and a loop that checked it first scrolled with those posts still
            // queued; they then read CurrentPage = 3 and moved the reader to page 3's top
            // (2099.76 for 2514.92), with or without #2266.
            var deadline = DateTime.UtcNow.AddSeconds(15);
            double offsetBeforeFlush;
            do
            {
                offsetBeforeFlush = cont.Offset.Y;
                await KeyboardTestHelpers.FlushDispatcherAsync();
                window.UpdateLayout();
            }
            while (DateTime.UtcNow < deadline
                && !(items.ItemsSource != null && cont.Extent.Height > cont.Viewport.Height * 3
                     && cont.Offset.Y == offsetBeforeFlush));
            viewer.CurrentPage.Should().Be(1, "fixture: the document opened on page 1");

            var page3 = items.ItemsSource!.Cast<PdfPageSlot>().Single(s => s.PageNumber == 3);
            double target = page3.TopDip + 0.4 * page3.DisplayHeight;
            cont.Offset = new global::Avalonia.Vector(cont.Offset.X, target);
            for (int i = 0; i < 3; i++)
            {
                await KeyboardTestHelpers.FlushDispatcherAsync();
                window.UpdateLayout();
            }

            viewer.CurrentPage.Should().Be(3, "the scroll moved page 3 to the viewport top");
            vm.CurrentPageIndex.Should().Be(2);
            cont.Offset.Y.Should().BeApproximately(target, 1.0,
                "a page change the scroll itself produced must not scroll the reader to that page's top");
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>
    /// #1931: a page turn can still be awaiting its single-page render when the
    /// reader switches to continuous view. The switch carries the reading fraction;
    /// completing the turn must not replace it with a late page-top scroll.
    ///
    /// <para>Deterministic, not a race: the page-2 render-ahead is held on its render
    /// thread, so the page turn joins it and stays inside the await while the view
    /// switches and settles; releasing the hold lets the turn finish.</para>
    /// </summary>
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task PageTurnStillRenderingWhenTheViewSwitchesToContinuous_PreservesReadingFraction()
    {
        var path = TempPdf("continuous-late-turn.pdf");
        TestPdfGenerator.CreateMultiPagePdf(path, pageCount: 4);
        var bytes = File.ReadAllBytes(path);

        using var hold = new System.Threading.ManualResetEventSlim(false);
        var viewer = new PdfViewerControl();
        viewer.SinglePagePart.SinglePageLookAheadStartingForTests = page =>
        {
            if (page == 2) hold.Wait(TimeSpan.FromSeconds(30));
        };
        var window = new Window { Content = viewer, Width = 900, Height = 700 };
        window.Show();
        viewer.Document = Excise.Core.Document.PdfDocument.Open(bytes);
        try
        {
            var single = viewer.SinglePagePart.PdfScrollViewer!;
            var cont = viewer.ContinuousPart.ContinuousScrollViewer!;
            var items = viewer.ContinuousPart.ContinuousItems!;
            await PumpUntilAsync(window, () => viewer.SinglePagePart.SinglePageLookAheadInFlight && !viewer.IsLoading
                && single.Extent.Height > single.Viewport.Height + 100, "page 1 shown and page 2 rendering ahead");

            const double fraction = 0.2;
            single.Offset = new global::Avalonia.Vector(single.Offset.X, fraction * single.Extent.Height);
            await PumpUntilAsync(window, () => Math.Abs(single.Offset.Y / single.Extent.Height - fraction) < 0.001,
                "the single-page scroller at the probe fraction");

            int pageChanged = 0;
            viewer.PageChanged += (_, _) => pageChanged++;
            viewer.CurrentPage = 2;
            viewer.IsLoading.Should().BeTrue("fixture: the turn joined the held render-ahead and is still awaiting it");
            viewer.ViewMode = PdfViewMode.Continuous;

            PdfPageSlot Page2() => items.ItemsSource!.Cast<PdfPageSlot>().Single(s => s.PageNumber == 2);
            await PumpUntilAsync(window, () => items.ItemsSource != null && cont.Extent.Height > 0
                && Math.Abs(cont.Offset.Y - (Page2().TopDip + fraction * Page2().DisplayHeight)) < 1,
                "continuous view at the carried fraction of page 2");
            pageChanged.Should().Be(0, "fixture: the page turn has not finished yet");

            hold.Set();
            await PumpUntilAsync(window, () => pageChanged > 0, "the page turn to finish");
            for (int i = 0; i < 5; i++) await PumpOnceAsync(window);

            viewer.CurrentPage.Should().Be(2);
            cont.Offset.Y.Should().BeApproximately(Page2().TopDip + fraction * Page2().DisplayHeight, 1.0,
                "the finishing turn must preserve the fraction carried by the mode switch");
        }
        finally
        {
            hold.Set();
            viewer.SinglePagePart.SinglePageLookAheadStartingForTests = null;
            window.Close();
            Dispatcher.UIThread.RunJobs();
            viewer.Document?.Dispose();
            File.Delete(path);
        }
    }

    private static async Task PumpOnceAsync(Window window)
    {
        await Dispatcher.UIThread.InvokeAsync(
            () => { if (window.IsVisible) window.UpdateLayout(); }, DispatcherPriority.Background);
        Dispatcher.UIThread.RunJobs();
        await Task.Delay(25);
    }

    private static async Task PumpUntilAsync(Window window, Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException($"timed out waiting for {what}");
            await PumpOnceAsync(window);
        }
    }
}
