using System.Collections.Generic;
using System.Linq;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Views;
using Excise.Avalonia.Controls;
using Microsoft.Extensions.Logging;

namespace Excise.App.Workspace;

/// <summary>
/// Keeps the memory of all document windows within one limit: one tile budget
/// and one idle reclaim for the whole app, however many windows are open
/// (#1551 follow-up). Created by the real application only: headless tests build
/// their windows under TestApp, so no test installs a live OS pressure source.
/// </summary>
internal sealed class WindowMemory
{
    private readonly DocumentWorkspace _workspace;
    private readonly ReleasedMemoryReclaimer _reclaimer;
    private readonly ILogger _logger;
    private readonly PdfViewerTileBudget _tileBudget =
        new(PerformanceSettings.Balanced.TileCacheBudgetMb * 1024L * 1024L);
    private readonly IdleReclaimGate _idleReclaimGate = new();
    private readonly Dictionary<MainWindow, ViewerCacheTrimCoordinator> _cacheTrims = [];

    internal WindowMemory(DocumentWorkspace workspace, ReleasedMemoryReclaimer reclaimer, ILogger logger)
    {
        _workspace = workspace;
        _reclaimer = reclaimer;
        _logger = logger;
        workspace.WindowCreated += window =>
        {
            ShareTileBudget(window);
            AttachCacheTrim(window);
        };
    }

    internal ViewerCacheTrimCoordinator? CacheTrimOf(MainWindow window) => _cacheTrims.GetValueOrDefault(window);

    /// <summary>The app is closing: end the memory pressure sources and idle timers of all windows.</summary>
    internal void StopTrimming()
    {
        foreach (var cacheTrim in _cacheTrims.Values.ToArray())
            cacheTrim.Dispose();
        _cacheTrims.Clear();
    }

    /// <summary>
    /// #1478: release a document window's viewer and thumbnail caches under OS
    /// memory pressure, and (opt-in) in the background or idle. One coordinator
    /// per window, because each window has its own viewer (#1551).
    /// </summary>
    private void AttachCacheTrim(MainWindow window)
    {
        var (viewer, policy) = window.CacheTrimTarget();
        if (viewer == null)
            return;

        // #1481: the reclaimer every session uses for close/replace, so a trim
        // and a close coalesce into one GC. The thumbnail tier trimmed is that
        // of every session this window hosts.
        var cacheTrim = ViewerCacheTrimCoordinator.Attach(
            window, viewer, policy, _logger,
            level => TrimThumbnails(window, level),
            _reclaimer,
            _idleReclaimGate);
        // Preferences → Performance changes soft trims live (#1478).
        window.CacheTrimPolicyChanged += cacheTrim.UpdatePolicy;
        _cacheTrims[window] = cacheTrim;
        window.Closed += (_, _) =>
        {
            cacheTrim.Dispose();
            _cacheTrims.Remove(window);
        };
    }

    /// <summary>
    /// #1554: a tab nobody is looking at gives up its thumbnails entirely; the
    /// shown one keeps what the level allows.
    /// </summary>
    private void TrimThumbnails(MainWindow window, PdfViewerCacheTrimLevel level)
    {
        var shown = _workspace.SessionShownIn(window);
        foreach (var session in _workspace.SessionsIn(window))
        {
            session.ViewModel.ThumbnailSession.Trim(
                ReferenceEquals(session, shown) || level == PdfViewerCacheTrimLevel.Background
                    ? level
                    : PdfViewerCacheTrimLevel.Critical);
        }
    }

    /// <summary>
    /// #1551 follow-up: every document window's viewer draws on ONE tile
    /// budget, so N windows hold one Preferences → Performance budget rather
    /// than N. The focused window is the budget's foreground: its tiles are
    /// the last to go, and background windows give way first.
    /// </summary>
    private void ShareTileBudget(MainWindow window)
    {
        window.UseSharedTileBudget(_tileBudget);
        var (viewer, _) = window.CacheTrimTarget();
        if (viewer == null)
            return;
        window.Activated += (_, _) => _tileBudget.Foreground = viewer;
        window.Deactivated += (_, _) =>
        {
            if (ReferenceEquals(_tileBudget.Foreground, viewer))
                _tileBudget.Foreground = null;
        };
        window.Closed += (_, _) => window.UseSharedTileBudget(null);
        if (window.IsActive)
            _tileBudget.Foreground = viewer;
    }
}
