using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using AwesomeAssertions;
using Excise.App.Tests.Utilities;
using Excise.Avalonia.Controls;
using Xunit;
using PdfCoreDocument = Excise.Core.Document.PdfDocument;
using PixelCopy = Excise.App.Tests.Controls.ContinuousTileEvictionCompositeTests.PixelCopy;

namespace Excise.App.Tests.Controls;

/// <summary>
/// #1564: the viewer renders the page a turn would show next (then the one
/// before it) once the visible page has drawn, so the turn is a cache hit.
/// On Skia with real renders. The properties pinned here are the ones the
/// change could break: it starts only after the visible band, it is cancelled
/// when the reader moves elsewhere (and NOT when the reader moves onto it), it
/// never renders what is cached, trims drop it first and do not restart it,
/// and a pre-rendered page is pixel-identical to the same page rendered cold.
/// </summary>
[Collection("AvaloniaTests")]
public class RenderAheadTests
{
    private readonly ITestOutputHelper _out;
    public RenderAheadTests(ITestOutputHelper output) => _out = output;

    // ---- Continuous view --------------------------------------------------

    [FixedAvaloniaFact]
    public async Task Continuous_TurnToAPreRenderedPage_IsACacheHit_AndPixelIdenticalToAColdTurn()
    {
        const int pageCount = 4;
        var (window, viewer, items) = ContinuousTileEvictionCompositeTests.ShowContinuousViewer(pageCount);
        var (coldWindow, coldViewer, coldItems) = ContinuousTileEvictionCompositeTests.ShowContinuousViewer(pageCount);
        coldViewer.RenderAheadEnabled = false;
        try
        {
            await ContinuousTileEvictionCompositeTests.WaitForSettledCompositeAsync(window, viewer, items, pageNumber: 1);
            await WaitLookAheadIdleAsync(window, viewer);
            viewer.ContinuousPart.ContinuousLookAheadCompletedCount.Should().Be(1, "page 2 is rendered ahead; page 0 does not exist");
            viewer.ContinuousPart.ContinuousLookAheadTilesForTests.Should().NotBeEmpty()
                .And.OnlyContain(k => k.Page == 2, "the only page a turn from page 1 would show is page 2");

            viewer.ContinuousPart.PreComposedBuiltCount.Should().Be(1, "#2517: page 2's band is composed while idle");
            viewer.ContinuousPart.PreComposedBytes.Should().BeGreaterThan(0);
            int visibleStarts = viewer.ContinuousPart.ContinuousRenderStartCount;
            viewer.CurrentPage = 2;
            var warm = await ContinuousTileEvictionCompositeTests.WaitForSettledCompositeAsync(window, viewer, items, pageNumber: 2);
            viewer.ContinuousPart.PreComposedTakenCount.Should().Be(1, "#2517: the turn shows the idle composite instead of composing again");
            viewer.ContinuousPart.ContinuousRenderStartCount.Should().Be(visibleStarts,
                "every cell of the turned-to page was rendered ahead, so the turn renders nothing");
            viewer.ContinuousPart.ContinuousLookAheadTilesForTests.Should().NotContain(k => k.Page == 2,
                "a look-ahead tile the visible pass used is an ordinary tile from then on");

            await ContinuousTileEvictionCompositeTests.WaitForSettledCompositeAsync(coldWindow, coldViewer, coldItems, pageNumber: 1);
            int coldStarts = coldViewer.ContinuousPart.ContinuousRenderStartCount;
            coldViewer.CurrentPage = 2;
            var cold = await ContinuousTileEvictionCompositeTests.WaitForSettledCompositeAsync(coldWindow, coldViewer, coldItems, pageNumber: 2);
            coldViewer.ContinuousPart.ContinuousRenderStartCount.Should().BeGreaterThan(coldStarts, "fixture: the cold turn renders");
            coldViewer.ContinuousPart.ContinuousLookAheadStartCount.Should().Be(0, "fixture: render-ahead is off on the cold viewer");

            var a = PixelCopy.Of(warm);
            var b = PixelCopy.Of(cold);
            b.InkFraction().Should().BeGreaterThan(0.0005, "fixture: page 2 must show content");
            a.Width.Should().Be(b.Width);
            a.Height.Should().Be(b.Height);
            double mismatch = a.MismatchFraction(b, channelTolerance: 0);
            _out.WriteLine($"page 2 composite {a.Width}x{a.Height}px, pre-rendered vs cold mismatch={mismatch:P4}");
            mismatch.Should().Be(0, "render-ahead changes when a page is rendered, never its pixels");
        }
        finally
        {
            Close(window, viewer);
            Close(coldWindow, coldViewer);
        }
    }

    [FixedAvaloniaFact]
    public async Task Continuous_TurnToAPreRenderedPage_ShowsItInTheSameLayoutPass_WithoutRunningTheDispatcher()
    {
        var (window, viewer, items) = ContinuousTileEvictionCompositeTests.ShowContinuousViewer(pageCount: 3);
        try
        {
            await ContinuousTileEvictionCompositeTests.WaitForSettledCompositeAsync(window, viewer, items, pageNumber: 1);
            await WaitLookAheadIdleAsync(window, viewer);
            var page2 = items.ItemsSource!.Cast<PdfPageSlot>().Single(s => s.PageNumber == 2);
            page2.Bitmap.Should().BeNull("fixture: page 2 is not realized, so it has no composite yet");

            // The frame that shows the new offset: set the page, lay out, and
            // nothing else. The posted render pass has NOT run.
            viewer.CurrentPage = 2;
            viewer.ContinuousPart.RecomposeFromCacheOnLayoutPending.Should().BeTrue("the turn scrolled");
            window.UpdateLayout();

            viewer.ContinuousPart.RecomposeFromCacheOnLayoutPending.Should().BeFalse("the layout pass consumed it");
            var sameFrame = page2.Bitmap;
            sameFrame.Should().NotBeNull(
                "every tile of page 2 was rendered ahead, so its composite is published in the frame that scrolls to it");

            var settled = await ContinuousTileEvictionCompositeTests.WaitForSettledCompositeAsync(window, viewer, items, pageNumber: 2);
            settled.Should().BeSameAs(sameFrame, "the posted pass finds the band already composited and leaves it");
        }
        finally
        {
            Close(window, viewer);
        }
    }

    [FixedAvaloniaFact]
    public async Task Continuous_LookAheadStartsOnlyAfterTheVisibleBandHasLanded()
    {
        var (window, viewer, items) = ContinuousTileEvictionCompositeTests.ShowContinuousViewer(pageCount: 3);
        using var hold = new ManualResetEventSlim(false);
        var started = new ConcurrentQueue<int>();
        viewer.ContinuousPart.ContinuousBandRenderStartingForTests = page =>
        {
            started.Enqueue(page);
            if (page == 1) hold.Wait(TimeSpan.FromSeconds(30));
        };
        try
        {
            await WaitUntilAsync(window, () => started.Contains(1), "page 1's band render to start");
            await PumpAsync(window, TimeSpan.FromMilliseconds(500));
            viewer.ContinuousPart.ContinuousLookAheadStartCount.Should().Be(0, "page 1 has not drawn yet");
            started.Should().NotContain(2, "nothing renders ahead while the visible band is in flight");

            hold.Set();
            await ContinuousTileEvictionCompositeTests.WaitForSettledCompositeAsync(window, viewer, items, pageNumber: 1);
            await WaitLookAheadIdleAsync(window, viewer);
            viewer.ContinuousPart.ContinuousLookAheadCompletedCount.Should().Be(1);
            started.Should().Equal(new[] { 1, 2 }, "the visible band first, then the next page");
        }
        finally
        {
            hold.Set();
            viewer.ContinuousPart.ContinuousBandRenderStartingForTests = null;
            Close(window, viewer);
        }
    }

    [FixedAvaloniaFact]
    public async Task Continuous_LookAheadIsCancelledWhenTheReaderGoesElsewhere()
    {
        var (window, viewer, items) = ContinuousTileEvictionCompositeTests.ShowContinuousViewer(pageCount: 5);
        using var holds = new RenderHolds();
        var holdPage2 = holds.Hold(2);
        viewer.ContinuousPart.ContinuousBandRenderStartingForTests = holds.Wait;
        try
        {
            await WaitUntilAsync(window, () => viewer.ContinuousPart.ContinuousLookAheadInFlight, "page 2 to be rendered ahead");
            viewer.ContinuousPart.ContinuousLookAheadCancellationRequested.Should().BeFalse();

            viewer.CurrentPage = 4;
            await WaitUntilAsync(window, () => viewer.ContinuousPart.ContinuousLookAheadCancellationRequested,
                "the jump to page 4 to cancel page 2's render-ahead");
            holdPage2.Set();
            await ContinuousTileEvictionCompositeTests.WaitForSettledCompositeAsync(window, viewer, items, pageNumber: 4);
            await WaitLookAheadIdleAsync(window, viewer);
            viewer.ContinuousPart.ContinuousLookAheadCancellationCount.Should().Be(1);
            viewer.ContinuousPart.ContinuousCacheEntriesForTests().Should().NotContain(e => e.Key.Page == 2,
                "the cancelled render cached nothing");
            viewer.ContinuousPart.ContinuousLookAheadTilesForTests.Should().NotBeEmpty()
                .And.OnlyContain(k => k.Page == 3 || k.Page == 5, "from page 4 the neighbours are rendered ahead instead");

            // Zoom: the plan's DPI and page sizes change, so its cells are dead.
            var holdPage5 = holds.Hold(5);
            viewer.ZoomLevel = 1.25;
            await WaitUntilAsync(window, () => viewer.ContinuousPart.ContinuousLookAheadInFlight, "page 5 to be rendered ahead at zoom 1.25");
            int dpiAtStart = viewer.ContinuousPart.ContinuousEffectiveRenderDpi;
            viewer.ZoomLevel = 1.5;
            await WaitUntilAsync(window, () => viewer.ContinuousPart.ContinuousLookAheadCancellationRequested,
                "the zoom change to cancel the render-ahead");
            holds.Release(5);
            holdPage5.Set();
            await WaitLookAheadIdleAsync(window, viewer);
            viewer.ContinuousPart.ContinuousLookAheadCancellationCount.Should().Be(2);
            viewer.ContinuousPart.ContinuousEffectiveRenderDpi.Should().NotBe(dpiAtStart, "fixture");
            viewer.ContinuousPart.ContinuousCacheEntriesForTests().Should().NotContain(e => e.Key.Dpi == dpiAtStart && e.Key.Page == 5,
                "a render-ahead cancelled by zoom caches nothing at the old zoom");

            // Close: the detach cancels whatever is in flight. (Page 3 is cached
            // at this zoom already — page 4 rendered it ahead — so jump to page 1
            // and hold page 2, which was only ever rendered at zoom 1.)
            var holdPage2Again = holds.Hold(2);
            holdPage2Again.Reset();
            viewer.CurrentPage = 1;
            await WaitUntilAsync(window, () => viewer.ContinuousPart.ContinuousLookAheadInFlight, "page 2 to be rendered ahead at zoom 1.5");
            window.Close();
            viewer.ContinuousPart.ContinuousLookAheadCancellationRequested.Should().BeTrue("closing the window cancels render-ahead");
            holdPage2Again.Set();
            await WaitUntilAsync(window, () => viewer.ContinuousPart.ContinuousLookAheadCancellationCount == 3,
                "the cancelled render to report in");
        }
        finally
        {
            holds.ReleaseAll();
            viewer.ContinuousPart.ContinuousBandRenderStartingForTests = null;
            Close(window, viewer);
        }
    }

    [FixedAvaloniaFact]
    public async Task Continuous_TurningOntoThePageBeingRenderedAhead_KeepsThatRender()
    {
        var (window, viewer, items) = ContinuousTileEvictionCompositeTests.ShowContinuousViewer(pageCount: 3);
        using var holds = new RenderHolds();
        var hold = holds.Hold(2);
        viewer.ContinuousPart.ContinuousBandRenderStartingForTests = holds.Wait;
        try
        {
            await WaitUntilAsync(window, () => viewer.ContinuousPart.ContinuousLookAheadInFlight, "page 2 to be rendered ahead");
            int visibleStarts = viewer.ContinuousPart.ContinuousRenderStartCount;

            viewer.CurrentPage = 2;
            await PumpAsync(window, TimeSpan.FromMilliseconds(300));
            viewer.ContinuousPart.ContinuousLookAheadCancellationRequested.Should().BeFalse(
                "the page turned to is the page being rendered: throwing that render away would make the turn slower");
            viewer.ContinuousPart.ContinuousRenderCoalescedRequestCount.Should().BeGreaterThan(0,
                "the visible pass waits on the render-ahead cells instead of rendering them again");

            hold.Set();
            await ContinuousTileEvictionCompositeTests.WaitForSettledCompositeAsync(window, viewer, items, pageNumber: 2);
            viewer.ContinuousPart.ContinuousRenderStartCount.Should().Be(visibleStarts, "page 2 came from the render-ahead");
        }
        finally
        {
            holds.ReleaseAll();
            viewer.ContinuousPart.ContinuousBandRenderStartingForTests = null;
            Close(window, viewer);
        }
    }

    [FixedAvaloniaFact]
    public async Task Continuous_NothingCached_IsRenderedAgain_AndAnIdleViewerStaysIdle()
    {
        var (window, viewer, items) = ContinuousTileEvictionCompositeTests.ShowContinuousViewer(pageCount: 4);
        try
        {
            await ContinuousTileEvictionCompositeTests.WaitForSettledCompositeAsync(window, viewer, items, pageNumber: 1);
            await WaitLookAheadIdleAsync(window, viewer);
            viewer.ContinuousPart.ContinuousLookAheadStartCount.Should().Be(1, "page 2 only");

            viewer.CurrentPage = 2;
            await ContinuousTileEvictionCompositeTests.WaitForSettledCompositeAsync(window, viewer, items, pageNumber: 2);
            await WaitLookAheadIdleAsync(window, viewer);
            viewer.ContinuousPart.ContinuousLookAheadStartCount.Should().Be(2,
                "from page 2 only page 3 is rendered ahead: page 1 is still cached from when it was read");

            // An IDLE viewer starts nothing: no scroll, no zoom, no mutation.
            // Stated as a delta rather than a pinned count (#617): the property
            // is "idle starts nothing", which survives any legal change to how
            // much is rendered ahead, while a hard 2 has to be rewritten every
            // time that budget moves — and a rewritten expectation is exactly
            // what makes a perf change able to redefine "correct".
            int lookAheadStarts = viewer.ContinuousPart.ContinuousLookAheadStartCount;
            int visibleStarts = viewer.ContinuousPart.ContinuousRenderStartCount;
            await PumpAsync(window, TimeSpan.FromMilliseconds(500));
            viewer.ContinuousPart.ContinuousLookAheadStartCount.Should().Be(2, "no render-ahead for cells already cached");
            viewer.ContinuousPart.ContinuousLookAheadStartCount.Should().Be(lookAheadStarts,
                "an idle viewer renders nothing ahead — everything in reach is cached");
            viewer.ContinuousPart.ContinuousRenderStartCount.Should().Be(visibleStarts, "an idle viewer stays idle");

            // #1651: a structural refresh DROPS the page-number-keyed tiles, so
            // it re-renders. That cost is the fix, not a regression: keeping
            // those tiles left the old pixels under the new page numbers and
            // the reader's edit looked lost when they scrolled back. The cost
            // is scoped — RefreshContinuousLayout has exactly one production
            // caller, DocumentStructureChanged, so it never runs without a
            // mutation behind it.
            viewer.RefreshContinuousLayout();
            await ContinuousTileEvictionCompositeTests.WaitForSettledCompositeAsync(window, viewer, items, pageNumber: 2);
            await WaitLookAheadIdleAsync(window, viewer);
            viewer.ContinuousPart.ContinuousRenderStartCount.Should().BeGreaterThan(visibleStarts,
                "a structural refresh drops the page-number-keyed tiles and renders the new order");
        }
        finally
        {
            Close(window, viewer);
        }
    }

    [FixedAvaloniaFact]
    public async Task Continuous_TrimsAndBudgetCutsDropLookAheadFirst_AndDoNotRestartIt()
    {
        var (window, viewer, items) = ContinuousTileEvictionCompositeTests.ShowContinuousViewer(pageCount: 6);
        try
        {
            foreach (var level in new[] { PdfViewerCacheTrimLevel.Background, PdfViewerCacheTrimLevel.Warn })
            {
                int page = level == PdfViewerCacheTrimLevel.Background ? 1 : 4;
                viewer.CurrentPage = page;
                await ContinuousTileEvictionCompositeTests.WaitForSettledCompositeAsync(window, viewer, items, page);
                await WaitLookAheadIdleAsync(window, viewer);
                int lookAheadTiles = viewer.ContinuousPart.ContinuousLookAheadTilesForTests.Count;
                lookAheadTiles.Should().BeGreaterThan(0, "fixture: a neighbour was rendered ahead");
                var required = viewer.ContinuousPart.ContinuousRequiredKeysForTests;
                int starts = viewer.ContinuousPart.ContinuousLookAheadStartCount;

                viewer.TrimCaches(level);

                viewer.LastCacheTrim.LookAheadTiles.Should().Be(lookAheadTiles, $"{level} drops every render-ahead tile");
                viewer.ContinuousPart.ContinuousLookAheadTilesForTests.Should().BeEmpty();
                viewer.ContinuousPart.ContinuousCacheEntriesForTests().Select(e => e.Key).Should().OnlyContain(k => required.Contains(k),
                    $"{level} keeps the current bands");
                await PumpAsync(window, TimeSpan.FromMilliseconds(500));
                viewer.ContinuousPart.ContinuousLookAheadStartCount.Should().Be(starts,
                    $"a {level} trim must not re-render what it just released (#1478)");
            }

            // Budget cut: with scroll-back AND look-ahead tiles cached, a budget
            // just under the resident size evicts look-ahead tiles first.
            viewer.CurrentPage = 1;
            await ContinuousTileEvictionCompositeTests.WaitForSettledCompositeAsync(window, viewer, items, pageNumber: 1);
            await WaitLookAheadIdleAsync(window, viewer);
            var lookAheadKeys = viewer.ContinuousPart.ContinuousLookAheadTilesForTests.ToHashSet();
            lookAheadKeys.Should().NotBeEmpty("fixture");
            var entries = viewer.ContinuousPart.ContinuousCacheEntriesForTests();
            var scrollBack = entries.Where(e => !lookAheadKeys.Contains(e.Key)
                && !viewer.ContinuousPart.ContinuousRequiredKeysForTests.Contains(e.Key)).Select(e => e.Key).ToList();
            scrollBack.Should().NotBeEmpty("fixture: page 4's tiles are scroll-back now");
            var oneLookAhead = entries.First(e => lookAheadKeys.Contains(e.Key)).Bitmap;
            long resident = viewer.ContinuousTileCacheResidentBytes;

            viewer.ContinuousTileCacheByteBudget = resident -
                PdfViewerControl.ContinuousTileByteSize(oneLookAhead.PixelSize.Width, oneLookAhead.PixelSize.Height) + 1;

            var after = viewer.ContinuousPart.ContinuousCacheEntriesForTests().Select(e => e.Key).ToHashSet();
            after.Should().Contain(scrollBack, "the least-recently-used scroll-back tiles outlive render-ahead tiles");
            lookAheadKeys.Count(k => !after.Contains(k)).Should().BeGreaterThan(0, "a render-ahead tile went first");
        }
        finally
        {
            Close(window, viewer);
        }
    }

    [FixedAvaloniaFact]
    public async Task Continuous_APageRenderedAheadKeepsItsDecodedSamples_UntilTheReaderMovesOrATrim()
    {
        const int pageCount = 6;
        var (window, viewer, items) = ContinuousTileEvictionCompositeTests.ShowContinuousViewer(
            ContinuousImageSampleReleaseTests.ImageDocument(pageCount));
        try
        {
            await ContinuousTileEvictionCompositeTests.WaitForSettledCompositeAsync(window, viewer, items, pageNumber: 1);
            await WaitLookAheadIdleAsync(window, viewer);
            var doc = viewer.Document!;
            var own2 = ContinuousImageSampleReleaseTests.XObject(doc, 2, "Own");
            ContinuousImageSampleReleaseTests.RealizedPages(items).Should().NotContain(2, "fixture: page 2 is below the viewport");
            viewer.ContinuousPart.ContinuousLookAheadSamplePagesForTests.Should().Equal(new[] { 2 });
            own2.IsDecoded.Should().BeTrue(
                "the page a turn lands on keeps its samples, or the first scroll past its pre-rendered band decodes again (#1492)");

            // The turn is served from the tiles; the page is realized from then on.
            int visibleStarts = viewer.ContinuousPart.ContinuousRenderStartCount;
            viewer.CurrentPage = 2;
            await ContinuousTileEvictionCompositeTests.WaitForSettledCompositeAsync(window, viewer, items, pageNumber: 2);
            await WaitLookAheadIdleAsync(window, viewer);
            viewer.ContinuousPart.ContinuousRenderStartCount.Should().Be(visibleStarts);
            own2.IsDecoded.Should().BeTrue("page 2 is realized and never re-rendered");
            viewer.ContinuousPart.ContinuousLookAheadSamplePagesForTests.Should().Equal(new[] { 3 }, "the plan moved on to page 3");
            var own3 = ContinuousImageSampleReleaseTests.XObject(doc, 3, "Own");
            own3.IsDecoded.Should().BeTrue();

            // A far jump drops the old neighbours' samples.
            viewer.CurrentPage = 5;
            await ContinuousTileEvictionCompositeTests.WaitForSettledCompositeAsync(window, viewer, items, pageNumber: 5);
            await WaitLookAheadIdleAsync(window, viewer);
            viewer.ContinuousPart.ContinuousLookAheadSamplePagesForTests.Should().BeEquivalentTo(new[] { 6, 4 });
            own3.IsDecoded.Should().BeFalse("page 3 is neither realized nor a neighbour of page 5");

            // A trim drops the neighbours' samples too.
            var own6 = ContinuousImageSampleReleaseTests.XObject(doc, 6, "Own");
            own6.IsDecoded.Should().BeTrue("fixture");
            viewer.TrimCaches(PdfViewerCacheTrimLevel.Background);
            viewer.ContinuousPart.ContinuousLookAheadSamplePagesForTests.Should().BeEmpty();
            own6.IsDecoded.Should().BeFalse("a trim releases what render-ahead kept");
        }
        finally
        {
            Close(window, viewer);
        }
    }

    /// <summary>
    /// A closed document must be collectable whatever render-ahead did before
    /// the close. The trim case is the one the #1543 bench caught on develop
    /// beed1e8b: the idle trim ran 3 s before Close Document, and Altona's
    /// footprint stayed at 705 MB after close instead of ~326 MB, because
    /// <c>TrimCaches</c> stored the open document in the single-page
    /// look-ahead anchor (in either view) and nothing cleared it on close.
    /// </summary>
    [FixedAvaloniaTheory]
    [InlineData(PdfViewMode.Continuous, false)]
    [InlineData(PdfViewMode.Continuous, true)]
    [InlineData(PdfViewMode.SinglePage, false)]
    [InlineData(PdfViewMode.SinglePage, true)]
    public async Task ClosingTheDocument_LeavesNothingThatKeepsItAlive(PdfViewMode mode, bool trimBeforeClose)
    {
        Window window;
        PdfViewerControl viewer;
        if (mode == PdfViewMode.Continuous)
        {
            ItemsControl items;
            (window, viewer, items) = ContinuousTileEvictionCompositeTests.ShowContinuousViewer(pageCount: 4);
            await ContinuousTileEvictionCompositeTests.WaitForSettledCompositeAsync(window, viewer, items, pageNumber: 1);
            await WaitLookAheadIdleAsync(window, viewer);
            viewer.CurrentPage = 2;
            await ContinuousTileEvictionCompositeTests.WaitForSettledCompositeAsync(window, viewer, items, pageNumber: 2);
            await WaitLookAheadIdleAsync(window, viewer);
            viewer.ContinuousPart.ContinuousLookAheadStartCount.Should().BeGreaterThan(0, "fixture");
        }
        else
        {
            Image image;
            (window, viewer, image) = ShowSinglePageViewer(MultiPagePdf(4));
            viewer.CurrentPage = 2;
            await WaitUntilAsync(window, () => !viewer.IsLoading && image.Source is WriteableBitmap, "page 2 rendered");
            await WaitSinglePageLookAheadIdleAsync(window, viewer, expectedStarts: 2);
        }

        try
        {
            if (trimBeforeClose)
                viewer.TrimCaches(PdfViewerCacheTrimLevel.Background);

            var weak = DetachDocument(viewer);
            await PumpAsync(window, TimeSpan.FromMilliseconds(500));
            for (int i = 0; i < 5 && weak.IsAlive; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                await PumpAsync(window, TimeSpan.FromMilliseconds(100));
            }
            weak.IsAlive.Should().BeFalse("a closed document must be collectable; render-ahead state must not hold it");
        }
        finally
        {
            Close(window, viewer);
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference DetachDocument(PdfViewerControl viewer)
    {
        var doc = viewer.Document!;
        viewer.Document = null;
        doc.Dispose();
        return new WeakReference(doc);
    }

    // ---- Single-page view -------------------------------------------------

    [FixedAvaloniaFact]
    public async Task SinglePage_RendersNeighboursIntoTheLru_AndTheTurnIsAPixelIdenticalCacheHit()
    {
        var bytes = MultiPagePdf(4);
        var (window, viewer, image) = ShowSinglePageViewer(bytes);
        var (coldWindow, coldViewer, coldImage) = ShowSinglePageViewer(bytes, renderAhead: false);
        try
        {
            viewer.CurrentPage = 2;
            await WaitUntilAsync(window, () => !viewer.IsLoading && image.Source is WriteableBitmap, "page 2 rendered");
            await WaitSinglePageLookAheadIdleAsync(window, viewer, expectedStarts: 2);
            viewer.SinglePagePart.SinglePageCacheContainsForTests(3).Should().BeTrue("the next page is rendered ahead");
            viewer.SinglePagePart.SinglePageCacheContainsForTests(1).Should().BeTrue("then the previous one");
            viewer.SinglePagePart.SinglePageCacheContainsForTests(4).Should().BeFalse("only N±1");

            var diag = viewer.GetRenderDiagnostics();
            viewer.CurrentPage = 3;
            Dispatcher.UIThread.RunJobs();
            viewer.GetRenderDiagnostics().SinglePageHits.Should().Be(diag.SinglePageHits + 1, "the turn is a cache hit");
            viewer.GetRenderDiagnostics().SinglePageMisses.Should().Be(diag.SinglePageMisses);
            var warm = (WriteableBitmap)image.Source!;

            coldViewer.CurrentPage = 3;
            await WaitUntilAsync(coldWindow, () => !coldViewer.IsLoading && coldImage.Source is WriteableBitmap, "cold page 3 rendered");
            coldViewer.SinglePagePart.SinglePageLookAheadStartCount.Should().Be(0, "fixture: render-ahead is off on the cold viewer");
            var a = PixelCopy.Of(warm);
            var b = PixelCopy.Of((WriteableBitmap)coldImage.Source!);
            b.InkFraction().Should().BeGreaterThan(0.0005, "fixture: page 3 must show content");
            a.Width.Should().Be(b.Width);
            a.Height.Should().Be(b.Height);
            image.Width.Should().Be(coldImage.Width, "same layout size");
            image.Height.Should().Be(coldImage.Height);
            a.MismatchFraction(b, channelTolerance: 0).Should().Be(0, "render-ahead never changes a page's pixels");

            // From page 3, page 4 is rendered ahead; page 2 is still cached.
            await WaitSinglePageLookAheadIdleAsync(window, viewer, expectedStarts: 3);
            viewer.SinglePagePart.SinglePageCacheContainsForTests(4).Should().BeTrue();

            // A trim drops the neighbours and does not render them again.
            viewer.TrimCaches(PdfViewerCacheTrimLevel.Background);
            viewer.SinglePagePart.SinglePageCacheContainsForTests(2).Should().BeFalse();
            viewer.SinglePagePart.SinglePageCacheContainsForTests(4).Should().BeFalse();
            viewer.SinglePagePart.SinglePageCacheContainsForTests(3).Should().BeTrue("the page on screen stays");
            await PumpAsync(window, TimeSpan.FromMilliseconds(500));
            viewer.SinglePagePart.SinglePageLookAheadStartCount.Should().Be(3, "a trim must not re-render what it released (#1478)");
        }
        finally
        {
            Close(window, viewer);
            Close(coldWindow, coldViewer);
        }
    }

    /// <summary>
    /// #1614: when the single-page byte budget holds only two and a half pages (zoom 2 or
    /// more on a dpr-2 display), reading forward still finds the next page rendered ahead.
    /// The next page may displace the previous one; the previous one is then not rendered
    /// back over it, so nothing renders in a loop and the cache stays inside its budget.
    /// </summary>
    [FixedAvaloniaFact]
    public async Task SinglePage_UnderATightByteBudget_TheNextPageStillRendersAhead_AndDisplacesThePrevious()
    {
        var (window, viewer, image) = ShowSinglePageViewer(MultiPagePdf(6));
        try
        {
            await WaitUntilAsync(window, () => !viewer.IsLoading && image.Source is WriteableBitmap, "page 1 rendered");
            await WaitSinglePageLookAheadIdleAsync(window, viewer, expectedStarts: 1);
            var shown = (WriteableBitmap)image.Source!;
            long pageBytes = (long)shown.PixelSize.Width * shown.PixelSize.Height * 4;
            long budget = pageBytes * 5 / 2;
            viewer.SinglePageCacheByteBudget = budget;

            for (int page = 2; page <= 4; page++)
            {
                viewer.CurrentPage = page;
                await WaitUntilAsync(window, () => !viewer.IsLoading && image.Source is WriteableBitmap, $"page {page} shown");
                await WaitSinglePageLookAheadIdleAsync(window, viewer, expectedStarts: page);

                viewer.SinglePagePart.SinglePageCacheContainsForTests(page + 1).Should().BeTrue(
                    $"on page {page} the next page is rendered ahead");
                viewer.SinglePagePart.SinglePageCacheContainsForTests(page).Should().BeTrue("the page on screen stays");
                viewer.SinglePagePart.SinglePageCacheContainsForTests(page - 1).Should().BeFalse(
                    "the next page displaced the previous one, which is not rendered back");
                viewer.GetRenderDiagnostics().SinglePageCacheResidentBytes.Should().BeLessThanOrEqualTo(budget);
            }
        }
        finally
        {
            Close(window, viewer);
        }
    }

    [FixedAvaloniaFact]
    public async Task SinglePage_NavigatingElsewhereCancels_NavigatingOntoItJoins_AndCloseCancels()
    {
        var (window, viewer, image) = ShowSinglePageViewer(MultiPagePdf(5));
        using var holds = new RenderHolds();
        var hold2 = holds.Hold(2);
        var hold5 = holds.Hold(5);
        var hold3 = holds.Hold(3);
        viewer.SinglePagePart.SinglePageLookAheadStartingForTests = holds.Wait;
        try
        {
            // Page 1 renders, then page 2 is rendered ahead and held.
            await WaitUntilAsync(window, () => viewer.SinglePagePart.SinglePageLookAheadInFlight, "page 2 to be rendered ahead");
            viewer.CurrentPage = 4;
            hold2.Set();
            await WaitUntilAsync(window, () => viewer.SinglePagePart.SinglePageLookAheadCancellationCount == 1,
                "the jump to page 4 to cancel page 2's render-ahead");
            viewer.SinglePagePart.SinglePageCacheContainsForTests(2).Should().BeFalse("the cancelled render cached nothing");

            // From page 4, page 5 is rendered ahead (held); turn onto it.
            await WaitUntilAsync(window, () => !viewer.IsLoading && viewer.SinglePagePart.SinglePageLookAheadInFlight,
                "page 4 shown and page 5 rendering ahead");
            var misses = viewer.GetRenderDiagnostics().SinglePageMisses;
            viewer.CurrentPage = 5;
            viewer.IsLoading.Should().BeTrue("the turn waits for the render already under way");
            hold5.Set();
            await WaitUntilAsync(window, () => !viewer.IsLoading && viewer.SinglePagePart.SinglePageCacheContainsForTests(5)
                && image.Source is WriteableBitmap, "page 5 shown");
            viewer.SinglePagePart.SinglePageLookAheadJoinCount.Should().Be(1);
            viewer.SinglePagePart.SinglePageLookAheadCancellationCount.Should().Be(1, "joining is not cancelling");
            viewer.GetRenderDiagnostics().SinglePageMisses.Should().Be(misses, "page 5 was served from the cache");

            // Page 2 (not cached) renders, page 3 is rendered ahead (held); close.
            viewer.CurrentPage = 2;
            await WaitUntilAsync(window, () => !viewer.IsLoading && viewer.SinglePagePart.SinglePageLookAheadInFlight,
                "page 2 shown and page 3 rendering ahead");
            window.Close();
            hold3.Set();
            await WaitUntilAsync(window, () => !viewer.SinglePagePart.SinglePageLookAheadInFlight, "the render-ahead to finish");
            viewer.SinglePagePart.SinglePageLookAheadCancellationCount.Should().Be(2, "closing the window cancels render-ahead");
            viewer.SinglePagePart.SinglePageCacheContainsForTests(3).Should().BeFalse();
        }
        finally
        {
            holds.ReleaseAll();
            viewer.SinglePagePart.SinglePageLookAheadStartingForTests = null;
            Close(window, viewer);
        }
    }

    // ---- Turning render-ahead off (#1842 step 8) ------------------------------
    //
    // The switch forwards to both views, and each cancels its own look-ahead when
    // it is turned off. Without the cancel, a render-ahead already under way keeps
    // running (and caching) after the viewer was told to stop.

    [FixedAvaloniaFact]
    public async Task SinglePage_TurningRenderAheadOff_CancelsTheLookAheadInFlight()
    {
        var (window, viewer, _) = ShowSinglePageViewer(MultiPagePdf(3));
        using var holds = new RenderHolds();
        var hold2 = holds.Hold(2);
        viewer.SinglePagePart.SinglePageLookAheadStartingForTests = holds.Wait;
        try
        {
            await WaitUntilAsync(window, () => viewer.SinglePagePart.SinglePageLookAheadInFlight, "page 2 to be rendered ahead");

            viewer.RenderAheadEnabled = false;
            hold2.Set();
            await WaitUntilAsync(window, () => !viewer.SinglePagePart.SinglePageLookAheadInFlight, "the render-ahead to finish");

            viewer.SinglePagePart.SinglePageLookAheadCancellationCount.Should().Be(1, "turning render-ahead off cancels it");
            viewer.SinglePagePart.SinglePageCacheContainsForTests(2).Should().BeFalse("the cancelled render cached nothing");
        }
        finally
        {
            holds.ReleaseAll();
            viewer.SinglePagePart.SinglePageLookAheadStartingForTests = null;
            Close(window, viewer);
        }
    }

    [FixedAvaloniaFact]
    public async Task Continuous_TurningRenderAheadOff_CancelsTheLookAheadInFlight()
    {
        var (window, viewer, _) = ContinuousTileEvictionCompositeTests.ShowContinuousViewer(pageCount: 3);
        using var holds = new RenderHolds();
        var holdPage2 = holds.Hold(2);
        viewer.ContinuousPart.ContinuousBandRenderStartingForTests = holds.Wait;
        try
        {
            await WaitUntilAsync(window, () => viewer.ContinuousPart.ContinuousLookAheadInFlight, "page 2 to be rendered ahead");
            viewer.ContinuousPart.ContinuousLookAheadCancellationRequested.Should().BeFalse();

            viewer.RenderAheadEnabled = false;
            viewer.ContinuousPart.ContinuousLookAheadCancellationRequested.Should().BeTrue("turning render-ahead off cancels it");
            holdPage2.Set();
            await WaitLookAheadIdleAsync(window, viewer);

            viewer.ContinuousPart.ContinuousLookAheadCancellationCount.Should().Be(1);
            viewer.ContinuousPart.ContinuousCacheEntriesForTests().Should().NotContain(e => e.Key.Page == 2,
                "the cancelled render cached nothing");
        }
        finally
        {
            holds.ReleaseAll();
            viewer.ContinuousPart.ContinuousBandRenderStartingForTests = null;
            Close(window, viewer);
        }
    }

    // ---- Detach (#1842 step 0 (e)) ------------------------------------------
    //
    // The look-ahead halves of "detach cancels" are pinned above (closing the
    // window in each view). These pin the VISIBLE renders: the split gives each
    // view its own Detach(), and forgetting one lets a closed viewer publish into
    // controls that are no longer attached, or cache tiles for a document nobody
    // shows.

    [FixedAvaloniaFact]
    public async Task Detach_CancelsTheInFlightSinglePageRender_SoItNeverPublishes()
    {
        var (window, viewer, image) = ShowSinglePageViewer(MultiPagePdf(3), renderAhead: false);
        try
        {
            await WaitUntilAsync(window, () => !viewer.IsLoading && image.Source is WriteableBitmap, "page 1 rendered");
            var published = viewer.SinglePagePart.SinglePagePublishCount;
            var shown = image.Source;
            int turnsFinished = 0;
            viewer.PageChanged += (_, _) => turnsFinished++;

            // Same UI-thread turn, no await between: the page-3 render is on the
            // thread pool when the window closes (render-ahead is off, so nothing
            // can make the turn complete synchronously from the cache).
            viewer.CurrentPage = 3;
            viewer.IsLoading.Should().BeTrue("fixture: the page-3 render is in flight");
            window.Close();
            viewer.IsLoading.Should().BeFalse("detach clears the loading state");

            await WaitUntilAsync(window, () => turnsFinished > 0, "the page-3 turn to finish");
            await PumpAsync(window, TimeSpan.FromMilliseconds(200));
            viewer.SinglePagePart.SinglePagePublishCount.Should().Be(published, "a render cancelled by detach publishes nothing");
            image.Source.Should().BeSameAs(shown, "the detached Image keeps what it showed");
            viewer.IsLoading.Should().BeFalse();
        }
        finally
        {
            Close(window, viewer);
        }
    }

    [FixedAvaloniaFact]
    public async Task Detach_CancelsTheInFlightContinuousBandRender_SoItCachesNothing()
    {
        var (window, viewer, items) = ContinuousTileEvictionCompositeTests.ShowContinuousViewer(pageCount: 3);
        viewer.RenderAheadEnabled = false;
        using var holds = new RenderHolds();
        var hold1 = holds.Hold(1);
        var started = new ConcurrentQueue<int>();
        viewer.ContinuousPart.ContinuousBandRenderStartingForTests = page =>
        {
            started.Enqueue(page);
            holds.Wait(page);
        };
        try
        {
            await WaitUntilAsync(window, () => started.Contains(1), "page 1's band render to start");
            int ended = RenderEndedCount(viewer);
            window.Close();
            hold1.Set();
            // #2384: the band holds the document token, so detach abandons it mid-page
            // (counted as cancelled) rather than letting it finish.
            await WaitUntilAsync(window, () => RenderEndedCount(viewer) > ended,
                "the held band render to return");
            await PumpAsync(window, TimeSpan.FromMilliseconds(200));

            viewer.ContinuousPart.ContinuousCacheEntriesForTests().Should().NotContain(e => e.Key.Page == 1,
                "a band render cancelled by detach caches nothing");
            items.ItemsSource!.Cast<PdfPageSlot>().Single(s => s.PageNumber == 1).Bitmap.Should().BeNull(
                "nor composites into a detached slot");
        }
        finally
        {
            holds.ReleaseAll();
            viewer.ContinuousPart.ContinuousBandRenderStartingForTests = null;
            Close(window, viewer);
        }
    }

    private static int RenderEndedCount(PdfViewerControl viewer) =>
        viewer.ContinuousPart.ContinuousRenderCompletedCount + viewer.ContinuousPart.ContinuousRenderCancellationCount;

    /// <summary>
    /// #1842 step 6: re-attaching the viewer re-arms the continuous view (the viewer's
    /// attach handler clears the view's "detached" hard-stop), so a render it is asked
    /// for afterwards runs. Pinned through <c>RefreshContinuousLayout</c>, which calls the
    /// render pass directly, so this holds the hard-stop reset on its own; the scroll and
    /// container hooks a re-attach restores are pinned in
    /// <c>Excise.Avalonia.Tests/ViewerReattachTests</c> (#1929).
    /// </summary>
    [FixedAvaloniaFact]
    public async Task Reattached_TheContinuousViewRendersWhenAsked()
    {
        var (window, viewer, items) = ContinuousTileEvictionCompositeTests.ShowContinuousViewer(pageCount: 2);
        try
        {
            await ContinuousTileEvictionCompositeTests.WaitForSettledCompositeAsync(window, viewer, items, pageNumber: 1);

            window.Content = null;
            await PumpAsync(window, TimeSpan.FromMilliseconds(100));
            window.Content = viewer;
            await PumpAsync(window, TimeSpan.FromMilliseconds(100));
            int starts = viewer.ContinuousPart.ContinuousRenderStartCount;

            viewer.RefreshContinuousLayout();
            var page1 = () => items.ItemsSource?.Cast<PdfPageSlot>().FirstOrDefault(s => s.PageNumber == 1);
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < TimeSpan.FromSeconds(10)
                   && !(viewer.ContinuousPart.ContinuousRenderStartCount > starts && page1()?.Bitmap != null))
                await PumpAsync(window, TimeSpan.FromMilliseconds(50));

            viewer.ContinuousPart.ContinuousRenderStartCount.Should().BeGreaterThan(starts,
                "a structural refresh drops the tiles, so the re-attached view must render again");
            page1()?.Bitmap.Should().NotBeNull("and page 1 shows its new composite");
        }
        finally
        {
            Close(window, viewer);
        }
    }

    // ---- helpers ----------------------------------------------------------

    private static byte[] MultiPagePdf(int pageCount)
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-render-ahead-{Guid.NewGuid():N}.pdf");
        TestPdfGenerator.CreateMultiPagePdf(path, pageCount);
        var bytes = File.ReadAllBytes(path);
        File.Delete(path);
        return bytes;
    }

    private static (Window, PdfViewerControl, Image) ShowSinglePageViewer(byte[] bytes, bool renderAhead = true)
    {
        var viewer = new PdfViewerControl { RenderAheadEnabled = renderAhead };
        var window = new Window { Content = viewer, Width = 900, Height = 700 };
        window.Show();
        viewer.Document = PdfCoreDocument.Open(bytes);
        return (window, viewer, viewer.SinglePagePart.PdfImage!);
    }

    /// <summary>Per-page gates a render-thread hook waits on, so a test can hold one render in flight.</summary>
    private sealed class RenderHolds : IDisposable
    {
        private readonly ConcurrentDictionary<int, ManualResetEventSlim> _holds = new();

        public ManualResetEventSlim Hold(int page) => _holds.GetOrAdd(page, _ => new ManualResetEventSlim(false));

        public void Release(int page)
        {
            if (_holds.TryGetValue(page, out var hold)) hold.Set();
        }

        public void Wait(int page)
        {
            if (_holds.TryGetValue(page, out var hold)) hold.Wait(TimeSpan.FromSeconds(30));
        }

        public void ReleaseAll()
        {
            foreach (var hold in _holds.Values) hold.Set();
        }

        public void Dispose()
        {
            ReleaseAll();
            foreach (var hold in _holds.Values) hold.Dispose();
        }
    }

    private static void Close(Window window, PdfViewerControl viewer)
    {
        if (window.IsVisible)
            window.Close();
        Dispatcher.UIThread.RunJobs();
        viewer.Document?.Dispose();
    }

    private static async Task WaitLookAheadIdleAsync(Window window, PdfViewerControl viewer)
    {
        int quiet = 0;
        var sw = Stopwatch.StartNew();
        while (quiet < 6)
        {
            await Dispatcher.UIThread.InvokeAsync(() => { if (window.IsVisible) window.UpdateLayout(); }, DispatcherPriority.Background);
            Dispatcher.UIThread.RunJobs();
            quiet = !viewer.ContinuousPart.ContinuousLookAheadInFlight && viewer.ContinuousPart.ContinuousInFlightCount == 0 ? quiet + 1 : 0;
            if (sw.Elapsed > TimeSpan.FromSeconds(60))
                throw new TimeoutException("render-ahead did not go idle. " + viewer.ContinuousPart.ContinuousDiagnostics());
            await Task.Delay(25);
        }
    }

    private static async Task WaitSinglePageLookAheadIdleAsync(Window window, PdfViewerControl viewer, int expectedStarts)
    {
        await WaitUntilAsync(window, () => viewer.SinglePagePart.SinglePageLookAheadStartCount >= expectedStarts
            && !viewer.SinglePagePart.SinglePageLookAheadInFlight && !viewer.IsLoading,
            $"{expectedStarts} single-page render-aheads (started {viewer.SinglePagePart.SinglePageLookAheadStartCount})");
        await PumpAsync(window, TimeSpan.FromMilliseconds(200));
        viewer.SinglePagePart.SinglePageLookAheadStartCount.Should().Be(expectedStarts);
        viewer.SinglePagePart.SinglePageLookAheadInFlight.Should().BeFalse();
    }

    private static async Task PumpAsync(Window window, TimeSpan duration)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < duration)
        {
            await Dispatcher.UIThread.InvokeAsync(() => { if (window.IsVisible) window.UpdateLayout(); }, DispatcherPriority.Background);
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(25);
        }
    }

    private static async Task WaitUntilAsync(Window window, Func<bool> condition, string what)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.Elapsed > TimeSpan.FromSeconds(60))
                throw new TimeoutException($"timed out waiting for {what}");
            await Dispatcher.UIThread.InvokeAsync(() => { if (window.IsVisible) window.UpdateLayout(); }, DispatcherPriority.Background);
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(25);
        }
    }
}
