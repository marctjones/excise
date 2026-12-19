using System;
using AwesomeAssertions;
using Avalonia;
using Excise.Avalonia.Controls;
using Xunit;

namespace Excise.Avalonia.Tests;

public sealed class SinglePageRenderLifetimeTests
{
    [Fact]
    public void BeginRender_CancelsPriorGeneration_AndRejectsStaleCompletion()
    {
        using var lifetime = new SinglePageRenderLifetime<TrackedBitmap>(cacheCapacity: 2);
        using var first = lifetime.BeginRender();

        first.IsCurrent.Should().BeTrue();
        first.Token.IsCancellationRequested.Should().BeFalse();

        using var second = lifetime.BeginRender();

        first.Token.IsCancellationRequested.Should().BeTrue();
        first.IsCurrent.Should().BeFalse("a superseded render must not publish its bitmap or error");
        second.Token.IsCancellationRequested.Should().BeFalse();
        second.IsCurrent.Should().BeTrue();

        first.Dispose();
        second.IsCurrent.Should().BeTrue("completing a stale generation must not release the active one");
    }

    /// <summary>
    /// #1983: a page rotated in place keeps its number and usually its DPI. A cache keyed
    /// only by (page, dpi) returned the unrotated bitmap under overlays placed for the new
    /// rotation. Rotation is part of the key; the other rotation's entry is left alone (it
    /// may be the bitmap still on screen until the new one is published).
    /// </summary>
    [Fact]
    public void TryGet_MissesTheSamePageAndDpi_AtAnotherRotation()
    {
        using var lifetime = new SinglePageRenderLifetime<TrackedBitmap>(cacheCapacity: 4);
        var upright = new TrackedBitmap();
        lifetime.Add(pageNumber: 1, dpi: 120, upright, new Size(10, 20), rotation: 0);

        lifetime.TryGet(1, 120, out _, out _, rotation: 90).Should().BeFalse("the cached bitmap is the unrotated page");
        lifetime.Contains(1, 120, rotation: 180).Should().BeFalse();

        var turned = new TrackedBitmap();
        lifetime.Add(pageNumber: 1, dpi: 120, turned, new Size(20, 10), rotation: 90);
        upright.IsDisposed.Should().BeFalse("adding another rotation must not dispose the bitmap that may be on screen");
        lifetime.TryGet(1, 120, out var hit, out var size, rotation: 90).Should().BeTrue();
        hit.Should().BeSameAs(turned);
        size.Should().Be(new Size(20, 10));
        lifetime.TryGet(1, 120, out var back, out _, rotation: 0).Should().BeTrue();
        back.Should().BeSameAs(upright);
    }

    [Fact]
    public void CancelRender_SupersedesGenerationWithoutReplacement()
    {
        using var lifetime = new SinglePageRenderLifetime<TrackedBitmap>(cacheCapacity: 1);
        using var render = lifetime.BeginRender();

        lifetime.CancelRender();

        render.Token.IsCancellationRequested.Should().BeTrue();
        render.IsCurrent.Should().BeFalse("detach, invalidation, and cache hits make prior work stale");
    }

    [Fact]
    public void Trim_DisposesEveryRejectedEntry_KeepsTheKeptOneCached_AndReportsBytes()
    {
        using var lifetime = new SinglePageRenderLifetime<TrackedBitmap>(cacheCapacity: 4);
        var kept = new TrackedBitmap();
        var dropA = new TrackedBitmap();
        var dropB = new TrackedBitmap();
        lifetime.Add(pageNumber: 1, dpi: 96, dropA, new Size(10, 10));
        lifetime.Add(pageNumber: 2, dpi: 192, kept, new Size(10, 10));
        lifetime.Add(pageNumber: 3, dpi: 96, dropB, new Size(10, 10));

        var (count, bytes) = lifetime.Trim(b => ReferenceEquals(b, kept), _ => 1000);

        count.Should().Be(2);
        bytes.Should().Be(2000, "each rejected entry is sized before it is disposed");
        dropA.IsDisposed.Should().BeTrue("#1478: a trimmed bitmap's native pixels must be released, not left to GC");
        dropB.IsDisposed.Should().BeTrue();
        kept.IsDisposed.Should().BeFalse("the kept bitmap is the one on screen");
        lifetime.GetCacheDiagnostics().EntryCount.Should().Be(1);
        lifetime.TryGet(pageNumber: 2, dpi: 192, out var found, out _).Should().BeTrue();
        found.Should().BeSameAs(kept);
        lifetime.TryGet(pageNumber: 1, dpi: 96, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void Cache_TouchUpdatesLru_AndEvictionDisposesOwnedBitmap()
    {
        using var lifetime = new SinglePageRenderLifetime<TrackedBitmap>(cacheCapacity: 2);
        var first = new TrackedBitmap();
        var second = new TrackedBitmap();
        var third = new TrackedBitmap();
        var firstSize = new Size(100, 200);

        lifetime.Add(pageNumber: 1, dpi: 120, first, firstSize);
        lifetime.Add(pageNumber: 2, dpi: 120, second, new Size(200, 300));
        lifetime.TryGet(pageNumber: 1, dpi: 120, out var found, out var foundSize).Should().BeTrue();
        lifetime.Add(pageNumber: 3, dpi: 120, third, new Size(300, 400));

        found.Should().BeSameAs(first);
        foundSize.Should().Be(firstSize);
        first.IsDisposed.Should().BeFalse("the LRU touch made page 1 most recent");
        second.IsDisposed.Should().BeTrue("page 2 became the least-recent entry");
        third.IsDisposed.Should().BeFalse();
        lifetime.TryGet(pageNumber: 2, dpi: 120, out _, out _).Should().BeFalse();

        var diagnostics = lifetime.GetCacheDiagnostics();
        diagnostics.EntryCount.Should().Be(2);
        diagnostics.Capacity.Should().Be(2);
        diagnostics.Hits.Should().Be(1);
        diagnostics.Misses.Should().Be(1);
        diagnostics.IsDisposed.Should().BeFalse();
    }

    [Fact]
    public void Cache_ReplacementAndInvalidationDisposeEveryOwnedBitmap()
    {
        using var lifetime = new SinglePageRenderLifetime<TrackedBitmap>(cacheCapacity: 2);
        var original = new TrackedBitmap();
        var replacement = new TrackedBitmap();
        var other = new TrackedBitmap();

        lifetime.Add(pageNumber: 1, dpi: 120, original, new Size(100, 100));
        lifetime.Add(pageNumber: 1, dpi: 120, replacement, new Size(110, 110));
        lifetime.Add(pageNumber: 2, dpi: 120, other, new Size(200, 200));

        original.IsDisposed.Should().BeTrue("replacing a cache key transfers ownership to the new bitmap");
        replacement.IsDisposed.Should().BeFalse();
        other.IsDisposed.Should().BeFalse();

        lifetime.InvalidateCache();

        replacement.IsDisposed.Should().BeTrue();
        other.IsDisposed.Should().BeTrue();
        lifetime.TryGet(pageNumber: 1, dpi: 120, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void Dispose_CancelsActiveRender_DisposesCache_AndRejectsReuse()
    {
        var lifetime = new SinglePageRenderLifetime<TrackedBitmap>(cacheCapacity: 1);
        var bitmap = new TrackedBitmap();
        var render = lifetime.BeginRender();
        lifetime.Add(pageNumber: 1, dpi: 120, bitmap, new Size(100, 100));

        lifetime.Dispose();

        render.Token.IsCancellationRequested.Should().BeTrue();
        render.IsCurrent.Should().BeFalse();
        bitmap.IsDisposed.Should().BeTrue();
        lifetime.Invoking(subject => subject.BeginRender()).Should().Throw<ObjectDisposedException>();
        lifetime.Invoking(subject => subject.TryGet(1, 120, out _, out _)).Should().Throw<ObjectDisposedException>();

        render.Dispose();
        lifetime.Dispose();
    }

    [Fact]
    public void SetCapacity_Lowering_DisposesLeastRecentFirst_ButNeverTheKeptEntry()
    {
        using var lifetime = new SinglePageRenderLifetime<TrackedBitmap>(cacheCapacity: 4);
        var shown = new TrackedBitmap();
        var b = new TrackedBitmap();
        var c = new TrackedBitmap();
        var newest = new TrackedBitmap();
        lifetime.Add(pageNumber: 1, dpi: 96, shown, new Size(10, 10));
        lifetime.Add(pageNumber: 2, dpi: 96, b, new Size(10, 10));
        lifetime.Add(pageNumber: 3, dpi: 96, c, new Size(10, 10));
        lifetime.Add(pageNumber: 4, dpi: 96, newest, new Size(10, 10));

        // The kept entry is the LRU tail, so a plain tail-first trim would take it.
        int disposed = lifetime.SetCapacity(2, bitmap => ReferenceEquals(bitmap, shown));

        disposed.Should().Be(2);
        shown.IsDisposed.Should().BeFalse("the bitmap bound to the page Image is never disposed by a capacity change");
        b.IsDisposed.Should().BeTrue();
        c.IsDisposed.Should().BeTrue();
        newest.IsDisposed.Should().BeFalse();
        var diagnostics = lifetime.GetCacheDiagnostics();
        diagnostics.Capacity.Should().Be(2);
        diagnostics.EntryCount.Should().Be(2);
        lifetime.TryGet(1, 96, out var stillCached, out _).Should().BeTrue();
        stillCached.Should().BeSameAs(shown);
    }

    [Fact]
    public void SetCapacity_ToOne_LeavesOnlyTheBitmapOnScreen_EvenWhenANeighbourWasCachedLast()
    {
        using var lifetime = new SinglePageRenderLifetime<TrackedBitmap>(cacheCapacity: 3);
        var shown = new TrackedBitmap();
        var older = new TrackedBitmap();
        var prefetched = new TrackedBitmap();
        lifetime.Add(pageNumber: 6, dpi: 96, older, new Size(10, 10));
        lifetime.Add(pageNumber: 7, dpi: 96, shown, new Size(10, 10));
        // A render-ahead result lands after the visible page and heads the LRU list.
        lifetime.Add(pageNumber: 8, dpi: 96, prefetched, new Size(10, 10), keep: bitmap => ReferenceEquals(bitmap, shown));

        int disposed = lifetime.SetCapacity(1, bitmap => ReferenceEquals(bitmap, shown));

        disposed.Should().Be(2);
        shown.IsDisposed.Should().BeFalse();
        older.IsDisposed.Should().BeTrue();
        prefetched.IsDisposed.Should().BeTrue("no insert is being protected: a lowered capacity spares only the bitmap on screen");
        lifetime.GetCacheDiagnostics().EntryCount.Should().Be(1);
    }

    [Fact]
    public void Add_WithKeep_DoesNotEvictTheBitmapStillOnScreen_AndCatchesUpOnTheNextInsert()
    {
        using var lifetime = new SinglePageRenderLifetime<TrackedBitmap>(cacheCapacity: 1);
        var page1 = new TrackedBitmap();
        var page2 = new TrackedBitmap();
        var page3 = new TrackedBitmap();
        lifetime.Add(pageNumber: 1, dpi: 96, page1, new Size(10, 10));

        lifetime.Add(pageNumber: 2, dpi: 96, page2, new Size(10, 10), keep: bitmap => ReferenceEquals(bitmap, page1));
        page1.IsDisposed.Should().BeFalse("page 1 is still the Image's source while page 2 is published");
        lifetime.GetCacheDiagnostics().EntryCount.Should().Be(2);

        lifetime.Add(pageNumber: 3, dpi: 96, page3, new Size(10, 10), keep: bitmap => ReferenceEquals(bitmap, page2));
        page1.IsDisposed.Should().BeTrue("once nothing shows page 1 it is evicted");
        page2.IsDisposed.Should().BeFalse();
        lifetime.GetCacheDiagnostics().EntryCount.Should().Be(2);
    }

    [Fact]
    public void SetCapacity_RejectsNonPositive()
    {
        using var lifetime = new SinglePageRenderLifetime<TrackedBitmap>(cacheCapacity: 2);
        Action zero = () => lifetime.SetCapacity(0, keep: null);
        zero.Should().Throw<ArgumentOutOfRangeException>();
    }

    /// <summary>
    /// #1614: the count alone let six device-pixel pages hold 316 MiB at zoom 2 on a
    /// dpr-2 display. The byte budget evicts least-recently-used entries on insert,
    /// never the one being added or the one on screen.
    /// </summary>
    [Fact]
    public void Add_OverTheByteBudget_EvictsLeastRecentFirst_ButNeverTheNewOrTheShownEntry()
    {
        using var lifetime = new SinglePageRenderLifetime<TrackedBitmap>(
            cacheCapacity: 6, byteBudget: 250, bytesOf: b => b.Bytes);
        var shown = new TrackedBitmap(100);
        var older = new TrackedBitmap(100);
        lifetime.Add(pageNumber: 1, dpi: 96, shown, new Size(10, 10));
        lifetime.Add(pageNumber: 2, dpi: 96, older, new Size(10, 10));
        lifetime.ResidentBytes().Should().Be(200);

        // Page 1 is now the LRU tail, but it is the bitmap on screen.
        var incoming = new TrackedBitmap(100);
        lifetime.Add(pageNumber: 3, dpi: 96, incoming, new Size(10, 10), keep: b => ReferenceEquals(b, shown));

        shown.IsDisposed.Should().BeFalse("the bitmap on screen is never evicted");
        older.IsDisposed.Should().BeTrue("the least-recently-used entry that is not on screen goes first");
        incoming.IsDisposed.Should().BeFalse("an insert never evicts itself");
        lifetime.ResidentBytes().Should().Be(200);
        lifetime.GetCacheDiagnostics().EntryCount.Should().Be(2);

        // One entry bigger than the whole budget is still cached, alone with the page on screen.
        var huge = new TrackedBitmap(1000);
        lifetime.Add(pageNumber: 4, dpi: 96, huge, new Size(10, 10), keep: b => ReferenceEquals(b, shown));
        incoming.IsDisposed.Should().BeTrue();
        huge.IsDisposed.Should().BeFalse();
        shown.IsDisposed.Should().BeFalse();
        lifetime.ResidentBytes().Should().Be(1100);
    }

    [Fact]
    public void EnforceBounds_AfterTheShownPageMoves_DropsThePageTheInsertHadToSpare()
    {
        using var lifetime = new SinglePageRenderLifetime<TrackedBitmap>(
            cacheCapacity: 6, byteBudget: 150, bytesOf: b => b.Bytes);
        var previous = new TrackedBitmap(100);
        var next = new TrackedBitmap(100);
        lifetime.Add(pageNumber: 1, dpi: 96, previous, new Size(10, 10));
        lifetime.Add(pageNumber: 2, dpi: 96, next, new Size(10, 10), keep: b => ReferenceEquals(b, previous));
        previous.IsDisposed.Should().BeFalse("fixture: page 1 was on screen during the insert");

        lifetime.EnforceBounds(b => ReferenceEquals(b, next)).Should().Be(1);

        previous.IsDisposed.Should().BeTrue();
        next.IsDisposed.Should().BeFalse();
        lifetime.ResidentBytes().Should().Be(100);
    }

    [Fact]
    public void SetByteBudget_Lowering_EvictsAtOnce_KeepsTheShownEntry_AndDisposesWhatItDrops()
    {
        using var lifetime = new SinglePageRenderLifetime<TrackedBitmap>(
            cacheCapacity: 6, byteBudget: 1000, bytesOf: b => b.Bytes);
        var a = new TrackedBitmap(100);
        var shown = new TrackedBitmap(100);
        var c = new TrackedBitmap(100);
        lifetime.Add(pageNumber: 1, dpi: 96, a, new Size(10, 10));
        lifetime.Add(pageNumber: 2, dpi: 96, shown, new Size(10, 10));
        lifetime.Add(pageNumber: 3, dpi: 96, c, new Size(10, 10));

        int disposed = lifetime.SetByteBudget(150, keep: b => ReferenceEquals(b, shown));

        disposed.Should().Be(2);
        a.IsDisposed.Should().BeTrue();
        c.IsDisposed.Should().BeTrue("no insert is being protected: only the bitmap on screen is spared");
        shown.IsDisposed.Should().BeFalse();
        lifetime.ResidentBytes().Should().Be(100);
        lifetime.GetCacheDiagnostics().ByteBudget.Should().Be(150);

        Action zero = () => lifetime.SetByteBudget(0, keep: null);
        zero.Should().Throw<ArgumentOutOfRangeException>();
    }

    /// <summary>
    /// #2289: a content change invalidates the cache while the page Image still shows a cached
    /// bitmap, and a layout pass before the new render lands measures it. The shown entry is
    /// spared: never served again (it is the page before the change), still counted against the
    /// budget, and disposed by the first eviction pass that no longer spares it.
    /// </summary>
    [Fact]
    public void InvalidateCache_SparesTheShownBitmap_UntilTheNewOneIsOnScreen()
    {
        using var lifetime = new SinglePageRenderLifetime<TrackedBitmap>(
            cacheCapacity: 6, byteBudget: 10_000, bytesOf: b => b.Bytes);
        var shown = new TrackedBitmap(100);
        var other = new TrackedBitmap(50);
        lifetime.Add(pageNumber: 1, dpi: 120, shown, new Size(100, 100));
        lifetime.Add(pageNumber: 2, dpi: 120, other, new Size(100, 100));

        lifetime.InvalidateCache(b => ReferenceEquals(b, shown));

        shown.IsDisposed.Should().BeFalse("the page Image still shows it until the new render lands");
        other.IsDisposed.Should().BeTrue();
        lifetime.ResidentBytes().Should().Be(100, "a spared bitmap still holds its memory (#1614)");
        lifetime.TryGet(pageNumber: 1, dpi: 120, out _, out _).Should().BeFalse(
            "the spared bitmap is the page before the change: serving it would undo the redraw");
        lifetime.Contains(pageNumber: 1, dpi: 120).Should().BeFalse();

        // The redraw lands for the same key while the old bitmap is still on screen.
        var redrawn = new TrackedBitmap(100);
        lifetime.Add(pageNumber: 1, dpi: 120, redrawn, new Size(100, 100), keep: b => ReferenceEquals(b, shown));
        shown.IsDisposed.Should().BeFalse("adding the same key must not replace the stale entry still on screen");
        lifetime.ResidentBytes().Should().Be(200);

        // The Image moves to the new bitmap; the viewer enforces bounds sparing only that one.
        lifetime.EnforceBounds(b => ReferenceEquals(b, redrawn)).Should().Be(1);
        shown.IsDisposed.Should().BeTrue("once off screen the stale bitmap goes, within bounds or not");
        redrawn.IsDisposed.Should().BeFalse();
        lifetime.ResidentBytes().Should().Be(100);
        lifetime.TryGet(pageNumber: 1, dpi: 120, out var hit, out _).Should().BeTrue();
        hit.Should().BeSameAs(redrawn);
    }

    [Fact]
    public void InvalidateCache_SparesEveryEntryKeepAccepts_AndEndsWithinTheLoop()
    {
        using var lifetime = new SinglePageRenderLifetime<TrackedBitmap>(cacheCapacity: 4);
        var a = new TrackedBitmap();
        var b = new TrackedBitmap();
        lifetime.Add(pageNumber: 1, dpi: 120, a, new Size(100, 100));
        lifetime.Add(pageNumber: 2, dpi: 120, b, new Size(100, 100));

        lifetime.InvalidateCache(_ => true);

        a.IsDisposed.Should().BeFalse();
        b.IsDisposed.Should().BeFalse();
        lifetime.GetCacheDiagnostics().EntryCount.Should().Be(2);
        lifetime.Contains(pageNumber: 2, dpi: 120).Should().BeFalse();
    }

    [Fact]
    public void Dispose_DisposesASparedStaleBitmap()
    {
        var lifetime = new SinglePageRenderLifetime<TrackedBitmap>(cacheCapacity: 2);
        var shown = new TrackedBitmap();
        lifetime.Add(pageNumber: 1, dpi: 120, shown, new Size(100, 100));
        lifetime.InvalidateCache(b => ReferenceEquals(b, shown));

        lifetime.Dispose();

        shown.IsDisposed.Should().BeTrue("the cache still owns a spared bitmap and releases it at end of life");
    }

    [Fact]
    public void ResidentBytes_FollowsReplacementTrimAndInvalidation()
    {
        using var lifetime = new SinglePageRenderLifetime<TrackedBitmap>(
            cacheCapacity: 6, byteBudget: 10_000, bytesOf: b => b.Bytes);
        lifetime.Add(pageNumber: 1, dpi: 96, new TrackedBitmap(100), new Size(10, 10));
        lifetime.Add(pageNumber: 1, dpi: 96, new TrackedBitmap(300), new Size(10, 10));
        lifetime.ResidentBytes().Should().Be(300, "a replaced entry's bytes leave with it");

        var kept = new TrackedBitmap(50);
        lifetime.Add(pageNumber: 2, dpi: 96, kept, new Size(10, 10));
        lifetime.Trim(b => ReferenceEquals(b, kept), b => b.Bytes).Should().Be((1, 300L));
        lifetime.ResidentBytes().Should().Be(50);

        lifetime.InvalidateCache();
        lifetime.ResidentBytes().Should().Be(0);
    }

    /// <summary>
    /// Render-ahead asks before rendering a neighbour whether it fits next to the page on
    /// screen and the other neighbour; at high zoom it does not, and rendering it would
    /// only evict one of them.
    /// </summary>
    [Fact]
    public void FitsAlongside_CountsOnlyTheProtectedEntries()
    {
        using var lifetime = new SinglePageRenderLifetime<TrackedBitmap>(
            cacheCapacity: 6, byteBudget: 300, bytesOf: b => b.Bytes);
        lifetime.Add(pageNumber: 1, dpi: 96, new TrackedBitmap(100), new Size(10, 10));
        lifetime.Add(pageNumber: 5, dpi: 96, new TrackedBitmap(100), new Size(10, 10));
        lifetime.Add(pageNumber: 6, dpi: 96, new TrackedBitmap(100), new Size(10, 10));

        lifetime.FitsAlongside(100, (page, _, _) => page >= 5).Should().BeTrue("page 1 is evictable");
        lifetime.FitsAlongside(101, (page, _, _) => page >= 5).Should().BeFalse();
        lifetime.FitsAlongside(300, (_, _, _) => false).Should().BeTrue();
    }

    private sealed class TrackedBitmap(long bytes = 0) : IDisposable
    {
        internal long Bytes { get; } = bytes;
        internal bool IsDisposed { get; private set; }

        public void Dispose() => IsDisposed = true;
    }
}
