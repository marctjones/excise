using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AwesomeAssertions;
using Excise.Avalonia.Controls;
using Xunit;

namespace Excise.App.Tests.Controls;

/// <summary>
/// #1466: replaced and cleared continuous-view composites are released, and
/// releasing them never lets an Image read a disposed bitmap. Avalonia 12's
/// <c>Bitmap.Dispose</c> releases its <c>IRef</c>, after which any read through
/// the wrapper throws <see cref="ObjectDisposedException"/>; the composite is
/// bound to an Image, so its release is deferred until the binding has moved.
/// This drives real recomposites on Skia and renders frames through both paths
/// that read a bitmap: the compositor (<c>CaptureRenderedFrame</c>) and an
/// immediate render of the control (<see cref="RenderTargetBitmap"/>).
/// </summary>
[Collection("AvaloniaTests")]
public class ContinuousCompositeReleaseRenderTests
{
    private readonly ITestOutputHelper _out;
    public ContinuousCompositeReleaseRenderTests(ITestOutputHelper output) => _out = output;

    [FixedAvaloniaFact]
    public void ZoomWhileKeepingPreviousComposite_ScalesItsPageLocalPlacement()
    {
        // #1975: until replacement tiles arrive, the old band must track the
        // page's new size, including a band that starts partway down the page.
        var slot = new PdfPageSlot(1, 612, 792, 1);
        var bitmap = new WriteableBitmap(new PixelSize(240, 320), new Vector(96, 96),
            PixelFormat.Bgra8888, AlphaFormat.Premul);
        slot.SetComposite(bitmap, default, 40, 200, 400, 500);
        try
        {
            slot.ApplyZoom(0.62);
            slot.Bitmap.Should().BeSameAs(bitmap);
            slot.TileDisplayX.Should().BeApproximately(24.8, 0.001);
            slot.TileDisplayY.Should().BeApproximately(124, 0.001);
            slot.TileDisplayWidth.Should().BeApproximately(248, 0.001);
            slot.TileDisplayHeight.Should().BeApproximately(310, 0.001);
            slot.ApplyZoom(1);
            slot.TileDisplayX.Should().BeApproximately(40, 0.001);
            slot.TileDisplayY.Should().BeApproximately(200, 0.001);
            slot.TileDisplayWidth.Should().BeApproximately(400, 0.001);
            slot.TileDisplayHeight.Should().BeApproximately(500, 0.001);
        }
        finally { slot.ClearComposite(); }
    }

    [FixedAvaloniaFact]
    public async Task RecomposingRepeatedlyWhileRenderingFrames_ReleasesEveryReplacedComposite_WithoutObjectDisposed()
    {
        var (window, viewer, items) = ContinuousTileEvictionCompositeTests.ShowContinuousViewer(pageCount: 3);
        var dispatcherErrors = new List<Exception>();
        DispatcherUnhandledExceptionEventHandler onError = (_, e) => dispatcherErrors.Add(e.Exception);
        Dispatcher.UIThread.UnhandledException += onError;
        var seen = new HashSet<WriteableBitmap>(ReferenceEqualityComparer.Instance);
        try
        {
            await ContinuousTileEvictionCompositeTests.WaitForSettledCompositeAsync(window, viewer, items, pageNumber: 1);
            var slots = items.ItemsSource!.Cast<PdfPageSlot>().ToList();
            foreach (var s in slots)
            {
                if (s.Bitmap != null) seen.Add(s.Bitmap);
                var observed = s;
                observed.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(PdfPageSlot.Bitmap) && observed.Bitmap != null)
                        seen.Add(observed.Bitmap);
                };
            }

            // 1. The binding moves synchronously, which is what makes a deferred
            //    release safe.
            var slot = slots[0];
            var image = ImageFor(items, slot);
            image.Source.Should().BeSameAs(slot.Bitmap, "fixture: page 1's Image shows the slot's composite");

            var shown = slot.Bitmap!;
            var replacement = new WriteableBitmap(shown.PixelSize, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            slot.SetComposite(replacement, slot.CompositeKey,
                slot.TileDisplayX, slot.TileDisplayY, slot.TileDisplayWidth, slot.TileDisplayHeight);

            image.Source.Should().BeSameAs(replacement,
                "the Bitmap binding must move the Image off the old composite before SetComposite returns");
            IsDisposed(shown).Should().BeFalse("the old composite is not disposed inside SetComposite");
            RenderFrames(window, viewer);
            Dispatcher.UIThread.RunJobs();
            IsDisposed(shown).Should().BeTrue("once the dispatcher has run, the replaced composite is released");
            RenderFrames(window, viewer);

            // 2. Real recomposites. Each zoom step changes the composite key, so
            //    every pass publishes a new band bitmap and releases the previous.
            const int steps = 12;
            for (int i = 0; i < steps; i++)
            {
                var before = slot.Bitmap;
                viewer.ZoomLevel = i % 2 == 0 ? 1.1 : 1.0;
                await ContinuousTileEvictionCompositeTests.WaitForSettledCompositeAsync(
                    window, viewer, items, pageNumber: 1, notThis: before);
                RenderFrames(window, viewer);
            }

            Dispatcher.UIThread.RunJobs();
            RenderFrames(window, viewer);

            var live = new HashSet<WriteableBitmap>(
                slots.Where(s => s.Bitmap != null).Select(s => s.Bitmap!), ReferenceEqualityComparer.Instance);
            ReportBitmapMemory(viewer, $"after {steps} zoom recomposites");
            _out.WriteLine($"composites observed={seen.Count} live={live.Count} " +
                           $"residentBytes={viewer.ContinuousPart.ContinuousCompositeResidentBytes()}");

            seen.Count.Should().BeGreaterThan(steps, "fixture: every zoom step must have published a composite");
            foreach (var bitmap in seen)
            {
                IsDisposed(bitmap).Should().Be(!live.Contains(bitmap),
                    "a composite that no slot shows is released, and a shown one never is");
            }

            long liveBytes = live.Sum(b => PdfViewerControl.ContinuousTileByteSize(b.PixelSize.Width, b.PixelSize.Height));
            viewer.ContinuousPart.ContinuousCompositeResidentBytes().Should().Be(liveBytes,
                "composite accounting counts exactly the composites the slots hold");
            liveBytes.Should().BeLessThanOrEqualTo(PdfViewerControl.ContinuousCompositeByteBound);
            dispatcherErrors.Should().BeEmpty("no dispatcher job may throw while composites are released");
        }
        finally
        {
            Dispatcher.UIThread.UnhandledException -= onError;
            window.Close();
            viewer.Document?.Dispose();
        }
    }

    /// <summary>
    /// The #1466 bound is checked in production after every published composite:
    /// composites above it raise the over-bound warning, and composites inside it
    /// do not. The override shrinks the bound so ordinary composites exceed it.
    /// </summary>
    [FixedAvaloniaFact]
    public async Task CompositesAboveTheByteBound_RaiseTheOverBoundWarning_AndCompositesInsideItDoNot()
    {
        var (window, viewer, items) = ContinuousTileEvictionCompositeTests.ShowContinuousViewer(pageCount: 1);
        try
        {
            var original = await ContinuousTileEvictionCompositeTests.WaitForSettledCompositeAsync(
                window, viewer, items, pageNumber: 1);
            viewer.ContinuousPart.ContinuousCompositeResidentBytes().Should().BeGreaterThan(1,
                "fixture: the page must hold a composite for a 1-byte bound to be exceeded");
            viewer.ContinuousPart.ContinuousCompositeOverBoundCount.Should().Be(0,
                "a one-page document at the default zoom is far inside the documented bound");

            viewer.ContinuousPart.ContinuousCompositeByteBoundOverride = 1;
            viewer.ZoomLevel = 1.1;
            await ContinuousTileEvictionCompositeTests.WaitForSettledCompositeAsync(
                window, viewer, items, pageNumber: 1, notThis: original);

            _out.WriteLine($"overBound={viewer.ContinuousPart.ContinuousCompositeOverBoundCount} " +
                           $"residentBytes={viewer.ContinuousPart.ContinuousCompositeResidentBytes()}");
            viewer.ContinuousPart.ContinuousCompositeOverBoundCount.Should().BeGreaterThan(0,
                "a composite published while the slots' composites exceed the bound must raise the warning");
        }
        finally
        {
            viewer.ContinuousPart.ContinuousCompositeByteBoundOverride = null;
            window.Close();
            viewer.Document?.Dispose();
        }
    }

    /// <summary>
    /// #1466, found live: paging through a 126-page document with Next Page kept
    /// every composite ever published (37 pages, 940 MB at page 126). Composites
    /// were released only from <c>ContainerClearing</c>, and Avalonia 12 raises
    /// that event after <c>ClearContainerForItemOverride</c> has cleared the
    /// presenter's Content, which clears its DataContext too, so the handler
    /// never saw a <see cref="PdfPageSlot"/>. A page that is no longer realized
    /// must not keep a composite, and the ones it dropped must be released.
    /// </summary>
    [FixedAvaloniaFact]
    public async Task PagingThroughTheDocument_KeepsCompositesOnlyForRealizedPages_AndReleasesTheRest()
    {
        const int pageCount = 30;
        var (window, viewer, items) = ContinuousTileEvictionCompositeTests.ShowContinuousViewer(pageCount);
        int clearings = 0;
        EventHandler<ContainerClearingEventArgs> onClearing = (_, _) => clearings++;
        items.ContainerClearing += onClearing;
        var seen = new HashSet<WriteableBitmap>(ReferenceEqualityComparer.Instance);
        try
        {
            await ContinuousTileEvictionCompositeTests.WaitForSettledCompositeAsync(window, viewer, items, pageNumber: 1);
            var slots = items.ItemsSource!.Cast<PdfPageSlot>().ToList();
            foreach (var s in slots)
            {
                if (s.Bitmap != null) seen.Add(s.Bitmap);
                var observed = s;
                observed.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(PdfPageSlot.Bitmap) && observed.Bitmap != null)
                        seen.Add(observed.Bitmap);
                };
            }

            ReportBitmapMemory(viewer, "paging start (page 1)");
            var overlapSamples = new List<PdfViewerControl.ContinuousBitmapOverlap>();
            for (int page = 2; page <= pageCount; page++)
            {
                viewer.CurrentPage = page;
                await ContinuousTileEvictionCompositeTests.WaitForSettledCompositeAsync(window, viewer, items, page);
                overlapSamples.Add(viewer.ContinuousPart.MeasureContinuousBitmapOverlap());
            }
            ReportOverlapSummary(overlapSamples);
            ReportBitmapMemory(viewer, $"paging end (page {pageCount})");

            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var realized = new HashSet<PdfPageSlot>(
                items.GetRealizedContainers().Select(c => c.DataContext).OfType<PdfPageSlot>(),
                ReferenceEqualityComparer.Instance);
            var holding = slots.Where(s => s.Bitmap != null).ToList();
            _out.WriteLine($"clearings={clearings} realized=[{string.Join(",", realized.Select(s => s.PageNumber).Order())}] " +
                           $"holding=[{string.Join(",", holding.Select(s => s.PageNumber))}] composites observed={seen.Count} " +
                           $"residentBytes={viewer.ContinuousPart.ContinuousCompositeResidentBytes()}");

            clearings.Should().BeGreaterThan(0, "fixture: paging 30 pages must recycle containers");
            seen.Count.Should().BeGreaterThanOrEqualTo(pageCount, "fixture: every visited page must have published a composite");
            holding.Where(s => !realized.Contains(s)).Select(s => s.PageNumber).Should().BeEmpty(
                "a page that is no longer realized must not keep its composite");

            var live = new HashSet<WriteableBitmap>(holding.Select(s => s.Bitmap!), ReferenceEqualityComparer.Instance);
            foreach (var bitmap in seen)
            {
                IsDisposed(bitmap).Should().Be(!live.Contains(bitmap),
                    "a composite that no slot shows is released, and a shown one never is");
            }
            viewer.ContinuousPart.ContinuousCompositeResidentBytes().Should().Be(
                live.Sum(b => PdfViewerControl.ContinuousTileByteSize(b.PixelSize.Width, b.PixelSize.Height)),
                "composite accounting counts exactly the composites the slots hold");
        }
        finally
        {
            items.ContainerClearing -= onClearing;
            window.Close();
            viewer.Document?.Dispose();
        }
    }

    // #1479 report-only memory lines, deliberately not asserted. WorkingSet64 is
    // the process number that moves with bitmap pixels: WriteableBitmap pixels are
    // native Skia allocations, which GC.GetTotalMemory and TotalCommittedBytes do
    // not see (they report the managed heap only). "baked" = tile bytes whose cell
    // is also inside a live composite of the same page, DPI and zoom.
    private void ReportBitmapMemory(PdfViewerControl viewer, string label)
    {
        Dispatcher.UIThread.RunJobs();
        var o = viewer.ContinuousPart.MeasureContinuousBitmapOverlap();
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        _out.WriteLine($"[#1479 report-only] {label}: tiles={o.Tiles} tileMB={Mb(o.TileBytes)} " +
                       $"compositeMB={Mb(o.CompositeBytes)} bakedTiles={o.BakedTiles} bakedTileMB={Mb(o.BakedTileBytes)} " +
                       $"baked/composite={Share(o.BakedTileBytes, o.CompositeBytes)} " +
                       $"baked/allBitmaps={Share(o.BakedTileBytes, o.TileBytes + o.CompositeBytes)} " +
                       $"workingSetMB={Mb(process.WorkingSet64)} gcHeapMB={Mb(GC.GetTotalMemory(false))} " +
                       $"gcCommittedMB={Mb(GC.GetGCMemoryInfo().TotalCommittedBytes)} (GC counters exclude native pixels)");
    }

    private void ReportOverlapSummary(IReadOnlyList<PdfViewerControl.ContinuousBitmapOverlap> samples)
    {
        if (samples.Count == 0) return;
        double meanBakedOfComposite = samples.Average(s => s.CompositeBytes == 0 ? 0 : (double)s.BakedTileBytes / s.CompositeBytes);
        double meanBakedOfAll = samples.Average(s => (double)s.BakedTileBytes / Math.Max(1, s.TileBytes + s.CompositeBytes));
        _out.WriteLine($"[#1479 report-only] over {samples.Count} settled pages: " +
                       $"tileMB max={Mb(samples.Max(s => s.TileBytes))} compositeMB max={Mb(samples.Max(s => s.CompositeBytes))} " +
                       $"bakedTileMB max={Mb(samples.Max(s => s.BakedTileBytes))} " +
                       $"baked/composite mean={meanBakedOfComposite:P0} baked/allBitmaps mean={meanBakedOfAll:P0} " +
                       $"max={samples.Max(s => (double)s.BakedTileBytes / Math.Max(1, s.TileBytes + s.CompositeBytes)):P0}");
    }

    private static string Mb(long bytes) => (bytes / 1024.0 / 1024.0).ToString("0.0");

    private static string Share(long part, long whole) => whole <= 0 ? "n/a" : ((double)part / whole).ToString("P0");

    private static Image ImageFor(ItemsControl items, PdfPageSlot slot)
    {
        var container = items.ContainerFromItem(slot)
            ?? throw new InvalidOperationException($"page {slot.PageNumber} is not realized");
        return container.GetVisualDescendants().OfType<Image>().First();
    }

    private static void RenderFrames(Window window, PdfViewerControl viewer)
    {
        window.UpdateLayout();
        using (window.CaptureRenderedFrame()) { }

        var w = Math.Max(1, (int)viewer.Bounds.Width);
        var h = Math.Max(1, (int)viewer.Bounds.Height);
        using var target = new RenderTargetBitmap(new PixelSize(w, h));
        target.Render(viewer);
    }

    private static bool IsDisposed(Bitmap bitmap)
    {
        try
        {
            _ = bitmap.PixelSize;
            return false;
        }
        catch (ObjectDisposedException)
        {
            return true;
        }
    }
}
