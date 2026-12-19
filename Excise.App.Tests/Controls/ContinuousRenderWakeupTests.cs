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
