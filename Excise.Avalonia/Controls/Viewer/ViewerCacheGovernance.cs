using System;
using Avalonia.Threading;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Cache limits, trims and render diagnostics for the viewer.
/// </summary>
internal sealed class ViewerCacheGovernance
{
    private readonly PdfViewerControl _viewer;
    private PdfViewerTileBudget? _sharedTileBudget;

    internal ViewerCacheGovernance(PdfViewerControl viewer) => _viewer = viewer;

    internal int CacheTrimCount { get; private set; }

    internal PdfViewerControl.CacheTrimResult LastCacheTrim { get; private set; }

    internal long ContinuousTileCacheByteBudget
    {
        get => _viewer.ContinuousPart.ContinuousCacheByteBudgetSetting;
        set
        {
            Dispatcher.UIThread.VerifyAccess();
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _viewer.ContinuousPart.ContinuousCacheByteBudgetSetting = value;
            _viewer.ContinuousPart.EnforceContinuousCacheBudget();
        }
    }

    internal PdfViewerTileBudget? SharedTileBudget
    {
        get => _sharedTileBudget;
        set
        {
            Dispatcher.UIThread.VerifyAccess();
            if (ReferenceEquals(value, _sharedTileBudget))
                return;
            _sharedTileBudget?.Detach(_viewer);
            _sharedTileBudget = value;
            value?.Attach(_viewer);
            _viewer.ContinuousPart.EnforceContinuousCacheBudget();
        }
    }

    internal long ContinuousTileCacheResidentBytes
    {
        get
        {
            Dispatcher.UIThread.VerifyAccess();
            return _viewer.ContinuousPart.ContinuousCacheResidentBytes();
        }
    }

    internal int SinglePageCacheCapacity
    {
        get => _viewer.SinglePagePart.CacheCapacity;
        set
        {
            Dispatcher.UIThread.VerifyAccess();
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _viewer.SinglePagePart.CacheCapacity = value;
        }
    }

    internal long SinglePageCacheByteBudget
    {
        get => _viewer.SinglePagePart.CacheByteBudget;
        set
        {
            Dispatcher.UIThread.VerifyAccess();
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _viewer.SinglePagePart.CacheByteBudget = value;
        }
    }

    internal int ContinuousRenderConcurrency
    {
        get => _viewer.ContinuousPart.ContinuousRenderConcurrency;
        set
        {
            Dispatcher.UIThread.VerifyAccess();
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _viewer.ContinuousPart.ContinuousRenderConcurrency = value;
        }
    }

    internal bool RenderAheadEnabled
    {
        get => _viewer.SinglePagePart.RenderAheadEnabled;
        set
        {
            _viewer.ContinuousPart.SetRenderAheadEnabled(value);
            _viewer.SinglePagePart.SetRenderAheadEnabled(value);
        }
    }

    internal void TrimCaches(PdfViewerCacheTrimLevel level)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!Enum.IsDefined(level))
            throw new ArgumentOutOfRangeException(nameof(level), level, "unknown cache trim level");

        _viewer.ContinuousPart.SuppressContinuousLookAheadAfterTrim();
        _viewer.SinglePagePart.SuppressSinglePageLookAheadAfterTrim();

        var (tiles, tileBytes, lookAheadTiles) = _viewer.ContinuousPart.TrimContinuousTiles(
            level == PdfViewerCacheTrimLevel.Critical
                ? _viewer.ContinuousPart.ContinuousBandKeysWithRenderInFlight()
                : _viewer.ContinuousPart.ContinuousRequiredKeysForTests);

        int composites = 0;
        long compositeBytes = 0;
        if (level == PdfViewerCacheTrimLevel.Critical)
            (composites, compositeBytes) = _viewer.ContinuousPart.ClearCompositesOutsideViewport();

        var (singlePage, singlePageBytes) = _viewer.SinglePagePart.TrimCache();

        var bandPages = _viewer.ContinuousPart.ContinuousBandPagesAwaitingTiles();
        var (sampleStreams, sampleBytes) = _viewer.ContinuousPart.ReleaseContinuousImageSamples(
            bandPages, ViewerMetrics.DecodedSampleReleaseTrim);

        _viewer.ContinuousPart.RefreshContinuousByteMirrors();

        var result = new PdfViewerControl.CacheTrimResult(level, tiles, tileBytes, composites, compositeBytes, singlePage, singlePageBytes,
            sampleStreams, sampleBytes, lookAheadTiles);
        LastCacheTrim = result;
        CacheTrimCount++;
        ViewerMetrics.RecordCacheTrim(level, tileBytes, compositeBytes, singlePageBytes);
        if (PdfViewerControl.TraceEnabled)
            PdfViewerControl.Trace($"TrimCaches {result}");
    }

    internal PdfViewerRenderDiagnostics GetRenderDiagnostics()
    {
        var single = _viewer.SinglePagePart.CacheDiagnostics();
        return new PdfViewerRenderDiagnostics(
            _viewer.ViewMode,
            single.EntryCount,
            single.Capacity,
            single.Hits,
            single.Misses,
            _viewer.SinglePagePart.SinglePageCacheResidentBytes(),
            single.ByteBudget,
            _viewer.ContinuousPart.ContinuousCacheCount,
            _viewer.ContinuousPart.ContinuousCacheResidentBytes(),
            _viewer.ContinuousPart.ContinuousCacheByteBudgetSetting,
            _viewer.ContinuousPart.ContinuousRenderCacheHitCount,
            _viewer.ContinuousPart.ContinuousInFlightCount);
    }
}
