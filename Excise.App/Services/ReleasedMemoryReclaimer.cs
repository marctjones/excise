using Avalonia.Threading;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace Excise.App.Services;

/// <summary>What asked for a managed-heap reclaim (#1481); the <c>trigger</c> tag on <c>excise.app.heap_reclaim.*</c>.</summary>
internal enum HeapReclaimTrigger
{
    DocumentClosed,
    DocumentReplaced,
    OsPressure,
    GcMemoryLoad,
    /// <summary>
    /// The idle soft trim, once per idle period (#1496). Unconditional since
    /// #1713: gating it on reported heap fragmentation missed most of what a
    /// reclaim actually freed and made identical sessions land in two very
    /// different memory states depending on run-to-run measurement noise.
    /// </summary>
    Idle,
}

/// <summary>
/// Runs ONE compacting, blocking gen2 collection after the app has released a
/// large amount of managed memory (#1481): a document closed or replaced, an
/// OS-pressure cache trim at Warn or Critical, or an idle trim, once per idle
/// period (#1496, #1713).
/// </summary>
/// <remarks>
/// <para>Why: the .NET GC does not run while the app is idle, so a replaced
/// document's garbage stays resident. Measured live on 2026-09-14: Altona
/// scrolled 17 pages, replaced by irs-w9 and left idle for 2 minutes held
/// 1756 MB RSS / 1552 MB footprint; one forced GC took it to 719 / 515 MB with an
/// 18 MB live heap.</para>
/// <para>Why <see cref="GCCollectionMode.Aggressive"/>: it compacts the large
/// object heap (where a document's file bytes live) and decommits the freed
/// segments. A <see cref="GCCollectionMode.Forced"/> compacting collection does
/// not compact the LOH unless <c>GCSettings.LargeObjectHeapCompactionMode</c> is
/// set. Measured in a scratch probe (400 x 1 MB LOH arrays, half freed):
/// Forced+compacting left 187 MB of LOH fragmentation and 512 MB committed;
/// Aggressive left 0 MB and 322 MB, identical to Forced+CompactOnce.</para>
/// <para>Requests are POSTED to the dispatcher at
/// <see cref="DispatcherPriority.Background"/> so the collection runs after the
/// synchronous close/replace code has dropped the view model's, viewer's,
/// thumbnail session's and text index's references. Back-to-back requests
/// (a replace straight after an open, Warn then Critical) coalesce into the one
/// collection already queued. There is no timer and nothing periodic: each
/// collection answers exactly one burst of requests, so the #1462 idle
/// quiescence is untouched.</para>
/// <para>A released document can still be in use: a page render, a thumbnail or the index
/// build that was running when it was replaced keeps it reachable until it ends, and a
/// collection before then cannot return its memory (#2384). That work reports here through
/// <see cref="IDocumentWorkTracker"/>, and <see cref="RequestAfterWork"/> queues the collection
/// when the last of it on the released document ends. Still no timer: the end of the work is
/// the event that queues it.</para>
/// </remarks>
internal sealed class ReleasedMemoryReclaimer : IDocumentWorkTracker
{
    private readonly Action<HeapReclaimTrigger> _collect;
    private readonly Action<Action> _post;
    private int _pending;
    private HeapReclaimTrigger _pendingTrigger;

    // Work in flight per document (#2384), and the released documents whose collection waits
    // for it. Guarded by _workLock; an entry leaves when its count reaches zero.
    private readonly object _workLock = new();
    private readonly Dictionary<PdfDocument, int> _work = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<PdfDocument, HeapReclaimTrigger> _awaitingWork = new(ReferenceEqualityComparer.Instance);

    /// <param name="collect">The collection; defaults to <see cref="CollectReleasedMemory"/>. Tests record here.</param>
    /// <param name="post">How the collection is deferred; defaults to a Background-priority UI post.</param>
    /// <remarks>
    /// No native-allocator relief follows the collection. <c>malloc_zone_pressure_relief(NULL, 0)</c>
    /// was measured on Darwin 25.6 on 2026-09-14: it returned 0 bytes after 512 MB was freed, and the
    /// footprint did not move. So it was not kept.
    /// </remarks>
    internal ReleasedMemoryReclaimer(
        Action<HeapReclaimTrigger>? collect = null,
        Action<Action>? post = null)
    {
        _collect = collect ?? CollectReleasedMemory;
        _post = post ?? PostAtBackgroundPriority;
    }

    /// <summary>
    /// Any thread. Queue a collection unless one is already queued; the queued
    /// one keeps the trigger that queued it.
    /// </summary>
    internal void Request(HeapReclaimTrigger trigger)
    {
        if (Interlocked.CompareExchange(ref _pending, 1, 0) != 0)
            return;
        _pendingTrigger = trigger;
        _post(Run);
    }

    /// <summary>
    /// Any thread. Queue a collection for <paramref name="released"/>'s memory once the work
    /// still running on it has ended (#2384), or now when none is.
    /// </summary>
    internal void RequestAfterWork(HeapReclaimTrigger trigger, PdfDocument released)
    {
        lock (_workLock)
        {
            if (_work.ContainsKey(released))
            {
                _awaitingWork[released] = trigger;
                return;
            }
        }
        Request(trigger);
    }

    /// <summary>Any thread. Work on <paramref name="document"/> starts; disposing the result ends it.</summary>
    public IDisposable BeginWork(PdfDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        lock (_workLock)
            _work[document] = _work.TryGetValue(document, out var count) ? count + 1 : 1;
        return new WorkScope(this, document);
    }

    /// <summary>Documents with work in flight; for tests.</summary>
    internal int DocumentsInUseForTests
    {
        get { lock (_workLock) return _work.Count; }
    }

    private void EndWork(PdfDocument document)
    {
        HeapReclaimTrigger trigger;
        lock (_workLock)
        {
            if (!_work.TryGetValue(document, out var count))
                return;
            if (count > 1)
            {
                _work[document] = count - 1;
                return;
            }
            _work.Remove(document);
            if (!_awaitingWork.Remove(document, out trigger))
                return;
        }
        Request(trigger);
    }

    private sealed class WorkScope(ReleasedMemoryReclaimer owner, PdfDocument document) : IDisposable
    {
        private int _ended;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _ended, 1) == 0)
                owner.EndWork(document);
        }
    }

    private void Run()
    {
        var trigger = _pendingTrigger;
        // Cleared first: memory released by a request that arrives after this
        // point is not covered by the collection below, so it may queue another.
        Volatile.Write(ref _pending, 0);

        bool record = AppMetrics.HeapReclaimDuration.Enabled || AppMetrics.HeapReclaimHeapSize.Enabled;
        long before = record ? GC.GetTotalMemory(forceFullCollection: false) : 0;
        long started = Stopwatch.GetTimestamp();
        _collect(trigger);
        long collectMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        long after = record ? GC.GetTotalMemory(forceFullCollection: false) : 0;

        if (record)
            AppMetrics.RecordHeapReclaim(trigger, collectMs, before, after);
    }

    /// <summary>The production collection: compacting, blocking, gen2, LOH included.</summary>
    internal static void CollectReleasedMemory(HeapReclaimTrigger trigger) =>
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);

    private static void PostAtBackgroundPriority(Action action) =>
        Dispatcher.UIThread.Post(action, DispatcherPriority.Background);
}
