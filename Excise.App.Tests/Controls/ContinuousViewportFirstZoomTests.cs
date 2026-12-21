using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Threading;
using AwesomeAssertions;
using Excise.Avalonia.Controls;

namespace Excise.App.Tests.Controls;

/// <summary>
/// #2359: at a new zoom a page renders the cells in the viewport first and its overscan after,
/// and the overscan landing moves no visible pixel.
/// </summary>
[Collection("AvaloniaTests")]
public class ContinuousViewportFirstZoomTests
{
    private readonly ITestOutputHelper _out;
    public ContinuousViewportFirstZoomTests(ITestOutputHelper output) => _out = output;

    [FixedAvaloniaFact(Timeout = 120_000)]
    public async Task AZoomStep_ShowsTheViewportBeforeTheOverscan_AndTheOverscanMovesNoVisiblePixel()
    {
        var (window, viewer, items) = ContinuousTileEvictionCompositeTests.ShowContinuousViewer(pageCount: 2);
        using var hold = new ManualResetEventSlim(false);
        try
        {
            viewer.RenderAheadEnabled = false;
            await ContinuousTileEvictionCompositeTests.WaitForSettledCompositeAsync(window, viewer, items, pageNumber: 1);
            var slot = items.ItemsSource!.Cast<PdfPageSlot>().First(s => s.PageNumber == 1);

            // The second band render of page 1 after the zoom is its overscan: hold it.
            int renders = 0, holding = 0;
            viewer.ContinuousPart.ContinuousBandRenderStartingForTests = page =>
            {
                if (page == 1 && Interlocked.Increment(ref renders) == 2)
                {
                    Volatile.Write(ref holding, 1);
                    hold.Wait(TimeSpan.FromSeconds(30));
                }
            };
            var before = slot.Bitmap;
            viewer.ZoomLevel = 2.0; // the page is wider and taller than the viewport
            await WaitUntilAsync(window, () => Volatile.Read(ref holding) == 1
                    && slot.Bitmap != null && !ReferenceEquals(slot.Bitmap, before),
                "the viewport's composite while the overscan render is held");

            slot.CompositeIsPartial.Should().BeTrue("the viewport is shown before the overscan has rendered");
            var partial = ContinuousTileEvictionCompositeTests.PixelCopy.Of(slot.Bitmap!);
            var partialGeometry = (slot.TileDisplayX, slot.TileDisplayY, slot.TileDisplayWidth, slot.TileDisplayHeight);
            _out.WriteLine($"partial: {partial.Width}x{partial.Height} missing={slot.CompositeMissingCells} {partialGeometry}");

            hold.Set();
            await WaitUntilAsync(window, () => !slot.CompositeIsPartial
                    && viewer.ContinuousPart.ContinuousInFlightCount == 0,
                "the full band's composite");
            var full = ContinuousTileEvictionCompositeTests.PixelCopy.Of(slot.Bitmap!);
            _out.WriteLine($"full: {full.Width}x{full.Height} " +
                           $"{(slot.TileDisplayX, slot.TileDisplayY, slot.TileDisplayWidth, slot.TileDisplayHeight)}");

            (slot.TileDisplayX, slot.TileDisplayY, slot.TileDisplayWidth, slot.TileDisplayHeight)
                .Should().Be(partialGeometry, "both composites cover the same band at the same scale");
            full.Width.Should().Be(partial.Width);
            full.Height.Should().Be(partial.Height);

            // Every pixel the viewport's composite drew is in the full one, unchanged; the rest
            // (the overscan, off screen) was transparent.
            long drawn = 0, blank = 0, moved = 0;
            for (int i = 0; i < partial.Bgra.Length; i += 4)
            {
                if (partial.Bgra[i + 3] == 0) { blank++; continue; }
                drawn++;
                if (partial.Bgra[i] != full.Bgra[i] || partial.Bgra[i + 1] != full.Bgra[i + 1]
                    || partial.Bgra[i + 2] != full.Bgra[i + 2] || partial.Bgra[i + 3] != full.Bgra[i + 3])
                    moved++;
            }
            _out.WriteLine($"drawn={drawn} blank={blank} moved={moved}");
            drawn.Should().BeGreaterThan(0);
            blank.Should().BeGreaterThan(0, "the overscan cells were not in the first composite");
            moved.Should().Be(0, "the overscan landing must not change a pixel the reader already sees");
        }
        finally
        {
            hold.Set();
            viewer.ContinuousPart.ContinuousBandRenderStartingForTests = null;
            window.Close();
            viewer.Document?.Dispose();
        }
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
