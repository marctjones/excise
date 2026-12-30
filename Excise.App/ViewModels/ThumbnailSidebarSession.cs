using Excise.Avalonia.Controls;
using Excise.App.Models;
using Excise.App.Services;
using Excise.Core.Document;
using Microsoft.Extensions.Logging;
using Excise.App.Services.Host;
using Avalonia.Media;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Excise.App.ViewModels;

/// <summary>
/// Owns the thumbnail sidebar's document-derived cache, background work,
/// generation guards, viewport window, and binding-ready items.
/// </summary>
internal sealed class ThumbnailSidebarSession : IDisposable
{
    internal const int PrefetchMargin = 12;
    internal const int KeepMargin = 48;

    /// <summary>
    /// How long the document must be left alone before the background
    /// pre-render of every thumbnail starts (#1565). The running value comes
    /// from the <c>IdleTrimSeconds</c> preference — see
    /// <see cref="PrewarmIdleDelay"/>; this is only the value a session has
    /// before any preferences have been applied to it, and it equals
    /// <see cref="Models.PerformanceSettings.Balanced"/>'s.
    /// </summary>
    /// <remarks>
    /// Pre-warm used to start with the document. On irs-1040-instructions.pdf
    /// (126 pages) it then held a CPU busy for 5.0 s — measured from the
    /// release-baseline run's own log, document open complete at +0.107 s, text
    /// index at +2.0 s, "pre-warm complete" at +5.0 s — which is what #1544 saw
    /// as a window that keeps changing for 5.6 s after launch while Preview
    /// settles in 1.4 s.
    /// </remarks>
    internal static readonly TimeSpan DefaultPrewarmIdleDelay = TimeSpan.FromSeconds(30);

    private readonly ILogger _logger;
    private readonly IUiThread _uiThread;
    private readonly IThumbnailImageFactory _images;
    private long _lastActivityTicks = Environment.TickCount64;
    private TimeSpan _prewarmIdleDelay = DefaultPrewarmIdleDelay;
    private readonly Dictionary<int, Task> _loadTasks = new();
    private readonly object _loadLock = new();
    private readonly HashSet<int> _visibleIndices = new();
    private readonly object _viewportLock = new();

    private ThumbnailCacheService? _cache;
    private long _generation;
    private bool _windowPassScheduled;
    private CancellationTokenSource? _redrawCancellation;
    private readonly HashSet<int> _pagesToRedraw = [];
    private CancellationTokenSource? _prefetchCancellation;
    private CancellationTokenSource? _prewarmCancellation;
    private bool _disposed;

    internal ThumbnailSidebarSession(
        ILogger logger,
        IUiThread? uiThread = null,
        IThumbnailImageFactory? images = null)
    {
        _uiThread = uiThread ?? AvaloniaUiThread.Instance;
        _images = images ?? AvaloniaThumbnailImageFactory.Instance;
        _logger = logger;
    }

    /// <summary>
    /// The quiet period the pre-warm waits for before it starts (#1565).
    /// </summary>
    /// <remarks>
    /// <para>This is the <c>IdleTrimSeconds</c> preference, pushed in by
    /// <see cref="MainWindowViewModel.ApplyPerformanceSettings"/>. There is
    /// deliberately ONE definition of idle in the app rather than a second
    /// number nobody can find: lowering "Trim caches after (seconds)" also
    /// makes thumbnails warm sooner, and raising it holds them back longer.
    /// It is a duration, so it applies whether or not soft cache trims are on
    /// — a user who turned trimming off did not ask for the pre-warm to run
    /// during their first page.</para>
    /// <para>Changing it re-queues a pending pre-warm, so the new period is in
    /// force at once rather than after the old one expires. Tests that must
    /// observe the pre-warm running set a short one.</para>
    /// </remarks>
    internal TimeSpan PrewarmIdleDelay
    {
        get => _prewarmIdleDelay;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value.Ticks, nameof(value));
            if (_prewarmIdleDelay == value)
                return;
            _prewarmIdleDelay = value;
            if (_cache is { } cache && PrewarmEnabled)
                QueuePrewarm(cache);
        }
    }

    internal ObservableCollection<PageThumbnail> Items { get; } = new();
    internal Task? PrefetchTask { get; private set; }
    internal Task? PrewarmTask { get; private set; }
    internal Task? RedrawTask { get; private set; }

    // #1565: matches the shipped preference default (PerformanceSettings.Balanced),
    // so a session nobody has applied preferences to behaves like the product.
    private bool _prewarmEnabled;
    private int _keepMarginPages = KeepMargin;

    /// <summary>
    /// Background pre-render of every thumbnail. Applies to the open document
    /// at once: turning it off cancels a running pre-render, turning it on
    /// starts one when a document is open.
    /// </summary>
    internal bool PrewarmEnabled
    {
        get => _prewarmEnabled;
        set
        {
            if (_prewarmEnabled == value)
                return;
            _prewarmEnabled = value;
            if (!value)
            {
                CancelAndDispose(ref _prewarmCancellation);
                PrewarmTask = null;
            }
            else if (_cache != null)
            {
                QueuePrewarm(_cache);
            }
        }
    }

    /// <summary>
    /// Thumbnails kept in memory either side of the visible ones (default
    /// <see cref="KeepMargin"/>). Lowering it evicts on the next window pass,
    /// which this setter schedules.
    /// </summary>
    internal int KeepMarginPages
    {
        get => _keepMarginPages;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, PrefetchMargin);
            if (_keepMarginPages == value)
                return;
            _keepMarginPages = value;
            lock (_viewportLock)
            {
                if (_visibleIndices.Count == 0 || _windowPassScheduled)
                    return;
                _windowPassScheduled = true;
            }
            _uiThread.PostBackground(RunWindowPass);
        }
    }
    internal long GenerationForTests => Volatile.Read(ref _generation);

    /// <summary>
    /// Renderer invocations this document's thumbnail cache has made (#1565);
    /// 0 while the pre-warm is still waiting for a quiet period.
    /// </summary>
    internal int ThumbnailRenderCountForTests => _cache?.RenderCount ?? 0;

    /// <summary>Where this document's thumbnail WebPs are written (#1565 tests).</summary>
    internal string? ThumbnailCacheDirForTests => _cache?.CacheDir;

    /// <summary>
    /// Told about each thumbnail render while it runs (#2384), so a replaced document's
    /// memory is reclaimed once its thumbnails have let go of it. Optional.
    /// </summary>
    internal Excise.Avalonia.Controls.IDocumentWorkTracker? WorkTracker { get; set; }

    private PdfDocument? _document;

    private IDisposable? BeginWork(PdfDocument? document) =>
        document is null ? null : WorkTracker?.BeginWork(document);

    internal static (int PrefetchFrom, int PrefetchTo, int KeepFrom, int KeepTo) ComputeWindow(
        int visibleMin,
        int visibleMax,
        int pageCount,
        int prefetchMargin = PrefetchMargin,
        int keepMargin = KeepMargin)
    {
        if (pageCount <= 0 || visibleMin > visibleMax)
            return (0, -1, 0, -1);

        var prefetchFrom = Math.Max(0, visibleMin - prefetchMargin);
        var prefetchTo = Math.Min(pageCount - 1, visibleMax + prefetchMargin);
        var keepFrom = Math.Max(0, visibleMin - keepMargin);
        var keepTo = Math.Min(pageCount - 1, visibleMax + keepMargin);
        return (prefetchFrom, prefetchTo, keepFrom, keepTo);
    }

    internal void Start(
        string filePath,
        PdfDocument document,
        int pageCount,
        Action<PageThumbnail>? configureItem = null,
        string? cacheSalt = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(document);
        ArgumentOutOfRangeException.ThrowIfNegative(pageCount);

        Reset();
        NotifyActivity();
        _document = document;
        _cache = new ThumbnailCacheService(
            filePath,
            document,
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
            cacheSalt: cacheSalt);
        AppMetrics.RegisterThumbnailCache(_cache);

        for (var index = 0; index < pageCount; index++)
        {
            var item = new PageThumbnail
            {
                PageNumber = index + 1,
                PageIndex = index,
            };
            configureItem?.Invoke(item);
            Items.Add(item);
        }

        _logger.LogInformation(
            "Created {Count} thumbnail placeholders; loads happen on demand",
            pageCount);
        QueuePrewarm(_cache);
    }

    /// <summary>
    /// Drop everything derived from the current document. Closing a document
    /// goes through here (<c>MainWindowViewModel.ResetClosedDocumentWorkspaceState</c>).
    /// </summary>
    /// <remarks>
    /// #1565: a pre-warm in flight stops here, and FOUR independent things
    /// stop it — the cancellation token, the generation guard the loop checks
    /// each page, the disposed <see cref="ThumbnailCacheService"/> refusing a
    /// warm, and its disposed render gate. That was measured, not assumed: a
    /// test asserting "a closed document warms no more thumbnails" still
    /// passed with the first three removed, so it was deleted rather than
    /// shipped as a gate that cannot fail. The consequence for #1543 is that
    /// the closed-document footprint rising after a pre-warm is NOT a pre-warm
    /// still running; it is the per-page retention in #1613.
    /// </remarks>
    internal void Reset()
    {
        Interlocked.Increment(ref _generation);
        lock (_loadLock)
        {
            _loadTasks.Clear();
        }

        CancelAndDispose(ref _prefetchCancellation);
        CancelAndDispose(ref _prewarmCancellation);
        CancelAndDispose(ref _redrawCancellation);
        _pagesToRedraw.Clear();
        PrefetchTask = null;
        PrewarmTask = null;
        RedrawTask = null;

        lock (_viewportLock)
        {
            _visibleIndices.Clear();
            _windowPassScheduled = false;
        }

        if (_cache != null)
            AppMetrics.RetireThumbnailCache(_cache);
        _cache?.Dispose();
        _cache = null;
        _document = null;
        ClearItems();
    }

    /// <summary>The thumbnails are of <paramref name="document"/> with the pages it has now.</summary>
    internal bool Shows(PdfDocument document) => ReferenceEquals(_document, document) && Items.Count == document.PageCount;

    /// <summary>How long after an edit its page is drawn again: typing from field to field does not draw it each time.</summary>
    internal static readonly TimeSpan RedrawDelay = TimeSpan.FromMilliseconds(300);

    /// <summary>
    /// An edit changed <paramref name="pageNumbers"/> (from 1; null for any page). Their thumbnails keep the old picture
    /// until the new one is there; pages without a picture are drawn when they come into view, as always.
    /// </summary>
    internal void PagesChanged(IReadOnlyCollection<int>? pageNumbers)
    {
        if (_cache is not { } cache)
            return;
        NotifyActivity();
        foreach (var number in pageNumbers ?? Enumerable.Range(1, Items.Count))
        {
            if (number < 1 || number > Items.Count)
                continue;
            cache.PageChanged(number - 1);
            if (Items[number - 1].ThumbnailImage is not null)
                _pagesToRedraw.Add(number - 1);
        }
        if (_pagesToRedraw.Count == 0)
            return;

        CancelAndDispose(ref _redrawCancellation);
        _redrawCancellation = new CancellationTokenSource();
        RedrawTask = RedrawAsync(cache, _redrawCancellation.Token);
    }

    private async Task RedrawAsync(ThumbnailCacheService cache, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(RedrawDelay, cancellationToken);
            while (!cancellationToken.IsCancellationRequested && _pagesToRedraw.Count > 0)
            {
                int from, to;
                lock (_viewportLock)
                {
                    from = _visibleIndices.Count == 0 ? 0 : _visibleIndices.Min();
                    to = _visibleIndices.Count == 0 ? 0 : _visibleIndices.Max();
                }
                var next = _pagesToRedraw.MinBy(index => Math.Abs(index - ((from + to) / 2)));
                await LoadCoreAsync(next, Volatile.Read(ref _generation), cache, _document, cancellationToken, replace: true);
                if (!cancellationToken.IsCancellationRequested)
                    _pagesToRedraw.Remove(next);
            }
        }
        catch (OperationCanceledException)
        {
            // Another edit, which draws what is left as well, or the document changed or closed.
        }
    }

    internal void NotifyViewport(int pageIndex, bool isVisible)
    {
        NotifyActivity();
        lock (_viewportLock)
        {
            var changed = isVisible
                ? _visibleIndices.Add(pageIndex)
                : _visibleIndices.Remove(pageIndex);
            if (!changed || _windowPassScheduled)
                return;
            _windowPassScheduled = true;
        }

        _uiThread.PostBackground(RunWindowPass);
    }

    /// <summary>
    /// #1478: the thumbnail in-memory tier under OS memory pressure. Warn keeps
    /// the visible pages plus the prefetch margin, so a small sidebar scroll
    /// does not flash; Critical keeps only the visible pages. Background
    /// releases nothing here: sidebar thumbnails are small and reload from disk.
    /// </summary>
    internal void Trim(PdfViewerCacheTrimLevel level)
    {
        switch (level)
        {
            case PdfViewerCacheTrimLevel.Warn:
                TrimToVisible(PrefetchMargin);
                break;
            case PdfViewerCacheTrimLevel.Critical:
                TrimToVisible(0);
                break;
        }
    }

    /// <summary>
    /// #1478 memory pressure: release the sidebar's thumbnail bitmaps outside
    /// the visible pages plus <paramref name="margin"/>. The disk cache stays,
    /// so a released thumbnail comes back from a WebP decode, not a render.
    /// With nothing visible (the sidebar is collapsed) every bitmap goes.
    /// UI thread: <see cref="EvictOutside"/> moves each binding before it posts
    /// the dispose (#1466).
    /// </summary>
    internal void TrimToVisible(int margin)
    {
        int visibleMin, visibleMax;
        lock (_viewportLock)
        {
            if (_visibleIndices.Count == 0)
            {
                EvictOutside(0, -1);
                return;
            }
            visibleMin = _visibleIndices.Min();
            visibleMax = _visibleIndices.Max();
        }

        var (_, _, keepFrom, keepTo) = ComputeWindow(
            visibleMin, visibleMax, Items.Count, prefetchMargin: margin, keepMargin: margin);
        EvictOutside(keepFrom, keepTo);
    }

    internal async Task EnsureLoadedAsync(int pageIndex, CancellationToken cancellationToken = default)
    {
        if (pageIndex < 0 || pageIndex >= Items.Count)
            return;

        var cache = _cache;
        if (cache is null || Items[pageIndex].ThumbnailImage is not null)
            return;

        var generation = Volatile.Read(ref _generation);
        Task loadTask;
        lock (_loadLock)
        {
            if (Items[pageIndex].ThumbnailImage is not null)
                return;

            if (!_loadTasks.TryGetValue(pageIndex, out loadTask!))
            {
                // A demand load is the sidebar filling in for the reader: the
                // pre-warm's quiet period starts again (#1565).
                NotifyActivity();
                loadTask = LoadCoreAsync(pageIndex, generation, cache, _document, cancellationToken);
                _loadTasks[pageIndex] = loadTask;
                _ = loadTask.ContinueWith(
                    _ => RemoveCompletedLoad(pageIndex, loadTask),
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }

        try
        {
            await loadTask.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Expected when a viewport item or document session is replaced.
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        Reset();
        _disposed = true;
    }

    private void RunWindowPass()
    {
        int visibleMin;
        int visibleMax;
        lock (_viewportLock)
        {
            _windowPassScheduled = false;
            if (_visibleIndices.Count == 0)
                return;
            visibleMin = _visibleIndices.Min();
            visibleMax = _visibleIndices.Max();
        }

        var (prefetchFrom, prefetchTo, keepFrom, keepTo) =
            ComputeWindow(visibleMin, visibleMax, Items.Count, keepMargin: _keepMarginPages);
        if (prefetchTo < prefetchFrom)
            return;

        EvictOutside(keepFrom, keepTo);

        var toLoad = Enumerable.Range(prefetchFrom, prefetchTo - prefetchFrom + 1)
            .Where(index => Items[index].ThumbnailImage is null)
            .ToList();
        if (toLoad.Count == 0)
            return;

        var center = (visibleMin + visibleMax) / 2;
        toLoad.Sort((left, right) =>
            Math.Abs(left - center).CompareTo(Math.Abs(right - center)));

        CancelAndDispose(ref _prefetchCancellation);
        var cancellation = new CancellationTokenSource();
        _prefetchCancellation = cancellation;
        PrefetchTask = PrefetchAsync(toLoad, cancellation.Token);
    }

    private void EvictOutside(int keepFrom, int keepTo)
    {
        List<IImage>? evicted = null;
        for (var index = 0; index < Items.Count; index++)
        {
            if (index >= keepFrom && index <= keepTo)
                continue;

            var item = Items[index];
            if (item.ThumbnailImage is not { } bitmap)
                continue;
            item.ThumbnailImage = null;
            (evicted ??= []).Add(bitmap);
        }

        if (evicted is null)
            return;

        _logger.LogDebug(
            "Thumbnail eviction released {Count} bitmaps outside keep window [{From},{To}]",
            evicted.Count,
            keepFrom,
            keepTo);
        _uiThread.PostBackground(() => DisposeBitmaps(evicted));
    }

    private async Task PrefetchAsync(IReadOnlyList<int> indices, CancellationToken cancellationToken)
    {
        try
        {
            foreach (var index in indices)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await EnsureLoadedAsync(index, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // The viewport moved or the document session changed.
        }
#pragma warning disable CA1031 // fire-and-forget thumbnail work: a cancel or failure leaves the placeholder
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Thumbnail prefetch chain stopped");
        }
#pragma warning restore CA1031
    }

    private void QueuePrewarm(ThumbnailCacheService cache)
    {
        CancelAndDispose(ref _prewarmCancellation);
        if (!PrewarmEnabled)
            return;

        var cancellation = new CancellationTokenSource();
        _prewarmCancellation = cancellation;
        var cancellationToken = cancellation.Token;
        var pageCount = Items.Count;
        var generation = Volatile.Read(ref _generation);
        var document = _document;
        PrewarmTask = Task.Run(async () =>
        {
            try
            {
                await WaitForQuietAsync(cancellationToken);
                _logger.LogInformation(
                    "Thumbnail pre-warm starting for {Pages} pages", pageCount);

                for (var index = 0; index < pageCount; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (generation != Volatile.Read(ref _generation))
                        return;

                    while (HasDemandLoads())
                        await Task.Delay(50, cancellationToken);

                    if (index < Items.Count && Items[index].ThumbnailImage is not null)
                        continue;

                    // Warm, not load: the pixels were disposed immediately and
                    // producing them cost three native bitmaps per page (#1565).
                    using (BeginWork(document))
                        await cache.WarmAsync(index, cancellationToken);
                    await Task.Delay(25, cancellationToken);
                }

                _logger.LogInformation(
                    "Thumbnail pre-warm complete: {Pages} pages cached",
                    pageCount);
            }
            catch (OperationCanceledException)
            {
                // The document session changed or closed.
            }
#pragma warning disable CA1031 // fire-and-forget thumbnail work: a cancel or failure leaves the placeholder
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Thumbnail pre-warm stopped");
            }
#pragma warning restore CA1031
        }, CancellationToken.None);
    }

    /// <summary>
    /// Wait until nothing has touched this document for
    /// <see cref="DefaultPrewarmIdleDelay"/> (#1565).
    /// </summary>
    /// <remarks>
    /// One wake-up per activity burst, not a poll: each <c>Task.Delay</c> is
    /// exactly the time still owed, and the loop ends as soon as that time has
    /// passed with no further activity. Nothing is armed once it returns, so an
    /// idle app is doing no work here (the #1462 guarantee).
    /// </remarks>
    private async Task WaitForQuietAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var owed = _prewarmIdleDelay
                       - TimeSpan.FromMilliseconds(
                           Environment.TickCount64 - Volatile.Read(ref _lastActivityTicks));
            if (owed <= TimeSpan.Zero)
                return;
            await Task.Delay(owed, cancellationToken);
        }
    }

    /// <summary>
    /// Something is using this document, so the pre-warm's quiet period starts
    /// again (#1565). Cheap and thread-safe: the view model calls it from page
    /// changes, zoom changes and search-index progress.
    /// </summary>
    internal void NotifyActivity() =>
        Volatile.Write(ref _lastActivityTicks, Environment.TickCount64);

    private async Task LoadCoreAsync(
        int pageIndex,
        long generation,
        ThumbnailCacheService cache,
        PdfDocument? document,
        CancellationToken cancellationToken,
        bool replace = false)
    {
        // #2384: the load keeps the document reachable until it ends.
        using var work = BeginWork(document);
        try
        {
            if (pageIndex < 0 || pageIndex >= Items.Count)
                return;
            var item = Items[pageIndex];
            // A redraw takes the place of a picture; one that scrolled out of reach meanwhile is not brought back.
            if (item.ThumbnailImage is null == replace)
                return;

            var isOld = true;
            while (isOld)
            {
                var changes = cache.ChangesOf(pageIndex);
                using var skBitmap = await cache.GetThumbnailAsync(pageIndex, cancellationToken);
                if (skBitmap is null)
                    return;

                await _uiThread.InvokeBackgroundAsync(() =>
                {
                    isOld = false;
                    if (cancellationToken.IsCancellationRequested
                        || generation != Volatile.Read(ref _generation)
                        || pageIndex < 0
                        || pageIndex >= Items.Count
                        || !ReferenceEquals(item, Items[pageIndex])
                        || item.ThumbnailImage is null == replace)
                    {
                        return;
                    }

                    // An edit changed the page while it was drawn.
                    isOld = changes != cache.ChangesOf(pageIndex);
                    if (isOld)
                        return;

                    var old = item.ThumbnailImage;
                    item.ThumbnailImage = _images.Create(skBitmap);
                    if (old is not null)
                        _uiThread.PostBackground(() => DisposeBitmaps([old]));
                }, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected when the item scrolls away or the document changes.
        }
#pragma warning disable CA1031 // fire-and-forget thumbnail work: a cancel or failure leaves the placeholder
        catch (Exception ex)
        {
            _logger.LogError(ex, "Thumbnail load failed for page {Page}", pageIndex);
        }
#pragma warning restore CA1031
    }

    private void RemoveCompletedLoad(int pageIndex, Task completedTask)
    {
        lock (_loadLock)
        {
            if (_loadTasks.TryGetValue(pageIndex, out var current)
                && ReferenceEquals(current, completedTask))
            {
                _loadTasks.Remove(pageIndex);
            }
        }
    }

    private bool HasDemandLoads()
    {
        lock (_loadLock)
        {
            return _loadTasks.Count > 0;
        }
    }

    private void ClearItems()
    {
        List<IImage>? bitmaps = null;
        foreach (var item in Items)
        {
            if (item.ThumbnailImage is not { } bitmap)
                continue;
            item.ThumbnailImage = null;
            (bitmaps ??= []).Add(bitmap);
        }
        Items.Clear();

        if (bitmaps is not null)
        {
            _uiThread.PostBackground(() => DisposeBitmaps(bitmaps));
        }
    }

    private void DisposeBitmaps(IEnumerable<IImage> bitmaps)
    {
        foreach (var bitmap in bitmaps)
        {
            try
            {
                _images.Release(bitmap);
            }
            catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
            {
                // Best-effort cleanup after the binding has released the bitmap.
            }
        }
    }

    private static void CancelAndDispose(ref CancellationTokenSource? cancellation)
    {
        var owned = cancellation;
        cancellation = null;
        if (owned is null)
            return;
        owned.Cancel();
        owned.Dispose();
    }
}
