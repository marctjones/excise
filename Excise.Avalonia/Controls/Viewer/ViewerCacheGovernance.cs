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
        get => _viewer.ContinuousPart.RenderAheadEnabled;
        set => _viewer.ContinuousPart.SetRenderAheadEnabled(value);
    }

    internal void TrimCaches(PdfViewerCacheTrimLevel level)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!Enum.IsDefined(level))
            throw new ArgumentOutOfRangeException(nameof(level), level, "unknown cache trim level");

        _viewer.ContinuousPart.SuppressContinuousLookAheadAfterTrim();

        var (tiles, tileBytes, lookAheadTiles) = _viewer.ContinuousPart.TrimContinuousTiles(
            level == PdfViewerCacheTrimLevel.Critical
                ? _viewer.ContinuousPart.ContinuousBandKeysWithRenderInFlight()
                : _viewer.ContinuousPart.ContinuousRequiredKeysForTests);

        int composites = 0;
        long compositeBytes = 0;
        if (level == PdfViewerCacheTrimLevel.Critical)
            (composites, compositeBytes) = _viewer.ContinuousPart.ClearCompositesOutsideViewport();

        var bandPages = _viewer.ContinuousPart.ContinuousBandPagesAwaitingTiles();
        var (sampleStreams, sampleBytes) = _viewer.ContinuousPart.ReleaseContinuousImageSamples(
            bandPages, ViewerMetrics.DecodedSampleReleaseTrim);

        _viewer.ContinuousPart.Pipeline.ReleaseDecodedContent(bandPages);

        _viewer.ContinuousPart.RefreshContinuousByteMirrors();

        var result = new PdfViewerControl.CacheTrimResult(level, tiles, tileBytes, composites, compositeBytes,
            sampleStreams, sampleBytes, lookAheadTiles);
        LastCacheTrim = result;
        CacheTrimCount++;
        ViewerMetrics.RecordCacheTrim(level, tileBytes, compositeBytes);
        if (PdfViewerControl.TraceEnabled)
            PdfViewerControl.Trace($"TrimCaches {result}");
    }

    internal PdfViewerRenderDiagnostics GetRenderDiagnostics() => new(
        _viewer.ViewMode,
        _viewer.ContinuousPart.ContinuousCacheCount,
        _viewer.ContinuousPart.ContinuousCacheResidentBytes(),
        _viewer.ContinuousPart.ContinuousCacheByteBudgetSetting,
        _viewer.ContinuousPart.ContinuousRenderCacheHitCount,
        _viewer.ContinuousPart.ContinuousInFlightCount);
}
