using System;
using System.Collections.Generic;
using System.Threading;
using static Excise.Avalonia.Controls.PdfViewerControl;

namespace Excise.Avalonia.Controls;

/// <summary>
/// The continuous view's render schedule and cancellation (#848, #2305): one
/// document-wide token, the in-flight cell claims that coalesce duplicate
/// requests, the required-key set a queued render checks after it clears the
/// gate, and the render-gate width. Look-ahead keeps its own token, linked to
/// this document token; the tile store asks this schedule which keys the
/// current bands still need.
/// </summary>
internal sealed class ContinuousRenderSchedule : IDisposable
{
    // #848 grid render state. One document-wide CTS cancels every in-flight cell
    // render on a document/cache invalidation. In-flight keys coalesce duplicate
    // requests for the same cell; the required-key set (rebuilt each pass) lets a
    // queued render notice it has been scrolled past and bail before rendering.
    private CancellationTokenSource _documentCts = new();
    private readonly HashSet<ContinuousTileKey> _inFlight = new();
    private IReadOnlySet<ContinuousTileKey> _requiredKeys = new HashSet<ContinuousTileKey>();

    // Cap concurrent cell renders: a grid multiplies the old per-page fan-out by
    // the visible cell count, and SkiaRenderer serializes typeface acquisition
    // process-wide (FontManagerLock) — unbounded Task.Run just thrashes.
    //
    // Not readonly: ContinuousRenderConcurrency replaces the gate for renders
    // that start after the change. A render captures the gate it waited on and
    // releases that same instance, so in-flight renders finish on the old gate.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213:Disposable fields should be disposed",
        Justification = "Renders still waiting on the gate release it themselves; SemaphoreSlim owns no handle until AvailableWaitHandle is read, which nothing does.")]
    private SemaphoreSlim _gate = new(DefaultContinuousRenderConcurrency);
    private int _concurrency = DefaultContinuousRenderConcurrency;
    private bool _disposed;

    // The renders of what shows, each with its own token (look-ahead keeps its own).
    private readonly List<(int Page, CancellationTokenSource Source)> _running = new();

    internal CancellationToken DocumentToken => _documentCts.Token;

    internal bool DocumentCancelled => _documentCts.IsCancellationRequested;

    internal HashSet<ContinuousTileKey> InFlight => _inFlight;

    internal IReadOnlySet<ContinuousTileKey> RequiredKeys => _requiredKeys;

    internal SemaphoreSlim Gate => _gate;

    internal int GateAvailable => _gate.CurrentCount;

    internal int Concurrency
    {
        get => _concurrency;
        set
        {
            if (value == _concurrency)
                return;
            // The old semaphore is not disposed: renders still waiting on it or
            // holding a slot release it themselves (see the capture in the band
            // render), and SemaphoreSlim owns no handle until AvailableWaitHandle
            // is read, which nothing here does.
            _gate = new SemaphoreSlim(value);
            _concurrency = value;
        }
    }

    internal int StartCount { get; set; }
    internal int CancellationCount { get; set; }
    internal int CacheHitCount { get; set; }
    internal int CoalescedRequestCount { get; set; }
    internal int CompletedCount { get; set; }
    internal long WallMs { get; set; }

    internal int RequiredCount => _requiredKeys.Count;
    internal int InFlightCount => _inFlight.Count;

    internal void SetRequired(IReadOnlySet<ContinuousTileKey> required) =>
        _requiredKeys = required;

    /// <summary>
    /// Cancel every in-flight grid-cell render and start a fresh generation.
    /// Safe to call repeatedly (detach, document change, cache invalidation).
    /// </summary>
    internal void BeginNewGeneration()
    {
        try { _documentCts.Cancel(); } catch (ObjectDisposedException) { /* already torn down */ }
        try { _documentCts.Dispose(); } catch (ObjectDisposedException) { /* already torn down */ }
        _documentCts = new CancellationTokenSource();
        _inFlight.Clear();
        _requiredKeys = new HashSet<ContinuousTileKey>();
    }

    /// <summary>The token source of one render of a page that shows, until <see cref="EndRender"/>.</summary>
    internal CancellationTokenSource BeginRender(int pageNumber)
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(DocumentToken);
        _running.Add((pageNumber, source));
        return source;
    }

    internal void EndRender(CancellationTokenSource source)
    {
        _running.RemoveAll(render => ReferenceEquals(render.Source, source));
        source.Dispose();
    }

    /// <summary>
    /// Stop drawing every page but these. Turning pages faster than they can be drawn otherwise draws several
    /// at once that nobody will see, each with its content in memory.
    /// </summary>
    internal void CancelRendersOfOtherPages(int shown, int? awaited)
    {
        // A copy: stopping one can end it, and so remove it, at once.
        foreach (var (page, source) in _running.ToArray())
        {
            if (page != shown && page != awaited)
                source.Cancel();
        }
    }

    /// <summary>
    /// Claim cells that are not already cached or in flight. A look-ahead
    /// claim peeks so planning does not promote the LRU; a visible claim
    /// promotes a hit.
    /// </summary>
    internal void Claim(
        List<(GridCell Cell, ContinuousTileKey Key)> batch, bool lookAhead,
        ContinuousTileStore tiles, List<(GridCell Cell, ContinuousTileKey Key)> claimed)
    {
        foreach (var entry in batch)
        {
            if (lookAhead)
            {
                // The planner already skipped cached and in-flight cells on
                // this dispatcher turn; peek so nothing is promoted.
                if (tiles.Peek(entry.Key) != null || !_inFlight.Add(entry.Key))
                    continue;
                claimed.Add(entry);
                continue;
            }
            if (tiles.TryGet(entry.Key, out var cached) && cached != null)
            {
                CacheHitCount++;
                continue;
            }
            if (!_inFlight.Add(entry.Key))
            {
                CoalescedRequestCount++;
                continue;
            }
            claimed.Add(entry);
        }
    }

    /// <summary>
    /// After waiting for the gate, drop claimed cells no band still needs.
    /// A dropped cell's claim ends here: a claim left behind makes every later
    /// pass coalesce onto a render that never comes.
    /// </summary>
    internal int DropStale(List<(GridCell Cell, ContinuousTileKey Key)> claimed)
    {
        int stale = claimed.RemoveAll(e =>
        {
            if (_requiredKeys.Contains(e.Key)) return false;
            _inFlight.Remove(e.Key);
            return true;
        });
        CancellationCount += stale;
        return stale;
    }

    /// <summary>
    /// End the claims still held for <paramref name="claimed"/>. A cancelled
    /// document token means <see cref="BeginNewGeneration"/> already cleared
    /// the set, which may have claimed these same keys since (#2305).
    /// </summary>
    internal void EndClaims(CancellationToken documentToken, IReadOnlyList<(GridCell Cell, ContinuousTileKey Key)> claimed)
    {
        if (documentToken.IsCancellationRequested)
            return;
        foreach (var (_, key) in claimed)
            _inFlight.Remove(key);
    }

    internal void ReleaseClaims(IReadOnlyList<(GridCell Cell, ContinuousTileKey Key)> claimed)
    {
        foreach (var (_, key) in claimed)
            _inFlight.Remove(key);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        try { _documentCts.Cancel(); } catch (ObjectDisposedException) { /* already torn down */ }
        _documentCts.Dispose();
    }
}
