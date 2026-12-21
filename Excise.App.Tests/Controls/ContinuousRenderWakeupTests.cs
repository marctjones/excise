using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using AwesomeAssertions;
using Excise.Avalonia.Controls;

namespace Excise.App.Tests.Controls;

/// <summary>
/// Orderings of the continuous render pipeline that a normal run reaches only under load,
/// forced by holding a band render on the render thread (<c>ContinuousBandRenderStartingForTests</c>).
/// </summary>
[Collection("AvaloniaTests")]
public class ContinuousRenderWakeupTests
{
    private readonly ITestOutputHelper _out;
    public ContinuousRenderWakeupTests(ITestOutputHelper output) => _out = output;

    /// <summary>
    /// A band render that waited for the render gate while the reader scrolled past drops its cells
    /// as stale. Those cells must stop counting as in flight, or every later pass coalesces onto a
    /// render that will never come and the page never draws.
    /// </summary>
    [FixedAvaloniaFact(Timeout = 120_000)]
    public async Task ABandDroppedAsStaleAtTheGate_IsRenderedWhenTheReaderComesBack()
    {
        var (window, viewer, items) = ContinuousTileEvictionCompositeTests.ShowContinuousViewer(pageCount: 6);
        using var hold = new ManualResetEventSlim(false);
        try
        {
            viewer.RenderAheadEnabled = false;
            viewer.ContinuousRenderConcurrency = 1;
            await ContinuousTileEvictionCompositeTests.WaitForSettledCompositeAsync(window, viewer, items, pageNumber: 1);
            var scroll = viewer.ContinuousPart.ContinuousScrollViewer!;
            var slots = items.ItemsSource!.Cast<PdfPageSlot>().ToList();

            // Page 3's band render takes the only gate slot and holds it.
            int holding = 0;
            viewer.ContinuousPart.ContinuousBandRenderStartingForTests = page =>
            {
                if (page == 3 && Interlocked.Exchange(ref holding, 1) == 0)
                    hold.Wait(TimeSpan.FromSeconds(30));
            };
            scroll.Offset = new Vector(0, slots[2].TopDip);
            await WaitUntilAsync(window, () => Volatile.Read(ref holding) == 1, "page 3's band render to hold the gate");

            // Page 5's band queues behind it; the reader leaves before it gets the gate.
            scroll.Offset = new Vector(0, slots[4].TopDip);
            Pump(window);
            int inFlightAtPage5 = viewer.ContinuousPart.ContinuousInFlightCount;
            scroll.Offset = new Vector(0, slots[2].TopDip);
            Pump(window);
            hold.Set();
            await WaitUntilAsync(window, () => viewer.ContinuousPart.ContinuousRenderCancellationCount > 0
                    && slots[2].Bitmap != null,
                "page 3 to draw and page 5's queued band to be dropped as stale");
            _out.WriteLine($"in flight at page 5: {inFlightAtPage5}; after page 3 drew: " +
                           viewer.ContinuousPart.ContinuousDiagnostics());
            inFlightAtPage5.Should().BeGreaterThan(0, "fixture: page 5's band was queued behind page 3's");

            viewer.ContinuousPart.ContinuousInFlightCount.Should().Be(0,
                "no band render is running, so no cell may count as in flight");

            // Back to page 5: its band must render.
            scroll.Offset = new Vector(0, slots[4].TopDip);
            var sw = Stopwatch.StartNew();
            while (slots[4].Bitmap == null && sw.Elapsed < TimeSpan.FromSeconds(15))
            {
                Pump(window);
                await Task.Delay(25);
            }
            _out.WriteLine("back at page 5: " + viewer.ContinuousPart.ContinuousDiagnostics());
            slots[4].Bitmap.Should().NotBeNull("page 5's band was rendered when the reader came back");
        }
        finally
        {
            hold.Set();
            viewer.ContinuousPart.ContinuousBandRenderStartingForTests = null;
            window.Close();
            viewer.Document?.Dispose();
        }
    }

    /// <summary>
    /// A content change (RenderVersion) clears the in-flight set for a new generation while a band
    /// render of the old one is still running. When the old render lands, it must not end the
    /// claims the new generation took on the same keys (#2305), or the next pass renders the band
    /// again and render-ahead starts while that render is still running.
    /// </summary>
    [FixedAvaloniaFact(Timeout = 120_000)]
    public async Task AnOldGenerationsBandRender_DoesNotEndTheNewGenerationsClaims()
    {
        var (window, viewer, items) = ContinuousTileEvictionCompositeTests.ShowContinuousViewer(pageCount: 3);
        using var holdOld = new ManualResetEventSlim(false);
        using var holdNew = new ManualResetEventSlim(false);
        try
        {
            viewer.RenderAheadEnabled = false;
            viewer.ContinuousRenderConcurrency = 2;
            await ContinuousTileEvictionCompositeTests.WaitForSettledCompositeAsync(window, viewer, items, pageNumber: 1);

            // The first band render after the bump holds on holdOld; every later one on holdNew.
            int renders = 0;
            viewer.ContinuousPart.ContinuousBandRenderStartingForTests = _ =>
            {
                if (Interlocked.Increment(ref renders) == 1) holdOld.Wait(TimeSpan.FromSeconds(30));
                else holdNew.Wait(TimeSpan.FromSeconds(30));
            };
            viewer.RenderVersion++;
            await WaitUntilAsync(window, () => Volatile.Read(ref renders) >= 1, "the old generation's band render to hold");

            viewer.RenderVersion++;
            Pump(window);
            await WaitUntilAsync(window, () => viewer.ContinuousPart.ContinuousInFlightCount > 0,
                "the new generation to claim the band");
            int newClaims = viewer.ContinuousPart.ContinuousInFlightCount;
            int cancelled = viewer.ContinuousPart.ContinuousRenderCancellationCount;

            // #2384: the old generation's band holds the cancelled document token, so it ends
            // as a cancellation, not a completed render.
            holdOld.Set();
            await WaitUntilAsync(window, () => viewer.ContinuousPart.ContinuousRenderCancellationCount > cancelled,
                "the old generation's band render to end");
            Pump(window);
            _out.WriteLine($"new claims: {newClaims}; after the old render landed: " +
                           viewer.ContinuousPart.ContinuousDiagnostics());

            viewer.ContinuousPart.ContinuousInFlightCount.Should().BeGreaterThanOrEqualTo(newClaims,
                "the new generation's renders are still held, so their claims still stand");
        }
        finally
        {
            holdOld.Set();
            holdNew.Set();
            viewer.ContinuousPart.ContinuousBandRenderStartingForTests = null;
            window.Close();
            viewer.Document?.Dispose();
        }
    }

    /// <summary>
    /// A Critical trim while one row of a band is still rendering must not drop the band's other,
    /// cached rows: when the row lands, nothing asks for them again, and the page keeps its
    /// pre-scroll composite (#2304). The trim itself still causes no render (#1478).
    /// </summary>
    [FixedAvaloniaFact(Timeout = 120_000)]
    public async Task ACriticalTrimDuringABandRender_LetsTheBandComplete()
    {
        var (window, viewer, items) = ContinuousTileEvictionCompositeTests.ShowContinuousViewer(pageCount: 3);
        using var hold = new ManualResetEventSlim(false);
        try
        {
            viewer.RenderAheadEnabled = false;
            var preScroll = await ContinuousTileEvictionCompositeTests.WaitForSettledCompositeAsync(window, viewer, items, pageNumber: 1);
            var page1 = items.ItemsSource!.Cast<PdfPageSlot>().First();

            int held = 0;
            viewer.ContinuousPart.ContinuousBandRenderStartingForTests = page =>
            {
                if (page == 1 && Interlocked.Exchange(ref held, 1) == 0) hold.Wait(TimeSpan.FromSeconds(30));
            };
            // One tile quantum down: page 1 needs one new row; the rest of its band is cached.
            viewer.ContinuousPart.ContinuousScrollViewer!.Offset = new Vector(0, 256);
            await WaitUntilAsync(window, () => Volatile.Read(ref held) == 1, "page 1's new row to start rendering and hold");

            viewer.TrimCaches(PdfViewerCacheTrimLevel.Critical);
            int startsAtTrim = viewer.ContinuousPart.ContinuousRenderStartCount;
            int completed = viewer.ContinuousPart.ContinuousRenderCompletedCount;
            hold.Set();
            await WaitUntilAsync(window, () => viewer.ContinuousPart.ContinuousRenderCompletedCount > completed
                && viewer.ContinuousPart.ContinuousInFlightCount == 0, "the held row to land");
            for (int i = 0; i < 5; i++) { Pump(window); await Task.Delay(25); }
            _out.WriteLine("after the row landed: " + viewer.ContinuousPart.ContinuousDiagnostics());

            viewer.ContinuousPart.ContinuousBandPagesAwaitingTiles().Should().BeEmpty(
                "the band's cached rows survived the trim, so the landed row completes it");
            ReferenceEquals(page1.Bitmap, preScroll).Should().BeFalse("page 1's composite now covers the scrolled-in row");
            viewer.ContinuousPart.ContinuousRenderStartCount.Should().Be(startsAtTrim, "a trim causes no render (#1478)");
        }
        finally
        {
            hold.Set();
            viewer.ContinuousPart.ContinuousBandRenderStartingForTests = null;
            window.Close();
            viewer.Document?.Dispose();
        }
    }

    private static void Pump(Window window)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task WaitUntilAsync(Window window, Func<bool> condition, string what)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.Elapsed > TimeSpan.FromSeconds(30))
                throw new TimeoutException($"timed out waiting for {what}");
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(25);
        }
    }
}
