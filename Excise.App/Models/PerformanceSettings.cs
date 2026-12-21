using System;
using System.Linq;

namespace Excise.App.Models;

/// <summary>
/// The one performance choice Preferences offers (#2412): how far excise cuts memory and CPU
/// use, at the cost of responsiveness. <see cref="Custom"/> is never offered: it names values
/// set by hand in the settings file for tests and benchmarks.
/// </summary>
internal enum PerformancePreset
{
    Lean,
    Balanced,
    Responsive,
    Custom,
}

/// <summary>
/// The viewer's memory/CPU trade-offs the user can change from Preferences.
/// Deliberately excludes everything that protects redaction correctness or
/// guards against OOM (letter cache, thumbnail render gate, pixel and decode
/// limits, DPI caps, GC configuration): those are not preferences.
/// </summary>
/// <param name="TileCacheBudgetMb">Continuous-view tile cache budget, MiB.</param>
/// <param name="SinglePageCachedPages">Single-page LRU capacity, bitmaps.</param>
/// <param name="ThumbnailPrewarm">Render every thumbnail in the background once the
/// document has been idle for <paramref name="IdleTrimSeconds"/> (#1565). OFF in
/// <see cref="Balanced"/> — see the remarks on <see cref="Balanced"/>.</param>
/// <param name="ThumbnailKeepMargin">Thumbnails kept in memory either side of the visible ones.</param>
/// <param name="SoftCacheTrims">Trim on deactivate/minimize/idle (#1478).</param>
/// <param name="IdleTrimSeconds">Idle delay before a soft trim.</param>
/// <param name="RenderThreads">Concurrent continuous-view band renders.</param>
internal sealed record PerformanceSettings(
    int TileCacheBudgetMb,
    int SinglePageCachedPages,
    bool ThumbnailPrewarm,
    int ThumbnailKeepMargin,
    bool SoftCacheTrims,
    int IdleTrimSeconds,
    int RenderThreads)
{
    /// <summary>The continuous-view tile cache budget in bytes, as the viewer takes it.</summary>
    public long TileCacheBudgetBytes => TileCacheBudgetMb * 1024L * 1024L;

    public const int MinTileCacheBudgetMb = 32;
    public const int MaxTileCacheBudgetMb = 1024;
    public const int MinSinglePageCachedPages = 1;
    public const int MaxSinglePageCachedPages = 24;
    public const int MinIdleTrimSeconds = 10;
    public const int MaxIdleTrimSeconds = 600;
    public const int MinRenderThreads = 1;

    /// <summary>
    /// Below the thumbnail prefetch margin (12) the keep window would evict what
    /// the prefetch pass just loaded, and every sidebar scroll would reload it.
    /// </summary>
    public const int MinThumbnailKeepMargin = 12;
    public const int MaxThumbnailKeepMargin = 500;

    /// <summary>
    /// Render threads may go up to the CPU count, but never below 2 so the
    /// Balanced default (at least 2) is representable on a one-core machine.
    /// </summary>
    public static int MaxRenderThreads => Math.Max(2, Environment.ProcessorCount);

    /// <summary>
    /// Today's defaults, exactly as the viewer and thumbnail sidebar build them.
    /// </summary>
    /// <remarks>
    /// <see cref="ThumbnailPrewarm"/> is OFF here, changed from on by Marc's
    /// decision on 2026-09-17 after #1565 measured what it costs on a 126-page
    /// document: ~110 MB of peak footprint and ~80 MB that no compacting
    /// collect returns, plus 5 s of one CPU, for a DISK cache whose benefit
    /// lands mostly on a later re-open of the same file. Deferring it to an
    /// idle period did not pay: the #1543 re-run put the work inside the
    /// measured idle window instead, taking idle CPU from 0.10% to 5.18% and
    /// the 30 s-idle footprint from 671 MB to 775 MB. Sidebar scrolling is
    /// already covered by demand loads plus the 12-page prefetch margin.
    /// <see cref="Responsive"/> keeps it on: that preset means "spend memory for
    /// speed", and a user choosing it has asked for exactly this trade.
    /// </remarks>
    public static PerformanceSettings Balanced => new(
        TileCacheBudgetMb: 200,
        SinglePageCachedPages: 6,
        ThumbnailPrewarm: false,
        ThumbnailKeepMargin: 48,
        SoftCacheTrims: true,
        IdleTrimSeconds: 30,
        RenderThreads: Math.Clamp(Environment.ProcessorCount - 1, 2, 6));

    public static PerformanceSettings Lean => new(
        TileCacheBudgetMb: 64,
        SinglePageCachedPages: 2,
        ThumbnailPrewarm: false,
        ThumbnailKeepMargin: 16,
        SoftCacheTrims: true,
        IdleTrimSeconds: 15,
        RenderThreads: 2);

    public static PerformanceSettings Responsive => new(
        TileCacheBudgetMb: 400,
        SinglePageCachedPages: 12,
        ThumbnailPrewarm: true,
        ThumbnailKeepMargin: 48,
        SoftCacheTrims: false,
        IdleTrimSeconds: 30,
        RenderThreads: Math.Max(MinRenderThreads, Math.Min(Environment.ProcessorCount - 1, 8)));

    /// <summary>The values of a named preset; <see cref="PerformancePreset.Custom"/> has none.</summary>
    public static PerformanceSettings For(PerformancePreset preset) => preset switch
    {
        PerformancePreset.Lean => Lean,
        PerformancePreset.Balanced => Balanced,
        PerformancePreset.Responsive => Responsive,
        _ => throw new ArgumentOutOfRangeException(nameof(preset), preset, "Custom has no fixed values"),
    };

    /// <summary>Every value forced into its documented range.</summary>
    public PerformanceSettings Clamped() => new(
        Math.Clamp(TileCacheBudgetMb, MinTileCacheBudgetMb, MaxTileCacheBudgetMb),
        Math.Clamp(SinglePageCachedPages, MinSinglePageCachedPages, MaxSinglePageCachedPages),
        ThumbnailPrewarm,
        Math.Clamp(ThumbnailKeepMargin, MinThumbnailKeepMargin, MaxThumbnailKeepMargin),
        SoftCacheTrims,
        Math.Clamp(IdleTrimSeconds, MinIdleTrimSeconds, MaxIdleTrimSeconds),
        Math.Clamp(RenderThreads, MinRenderThreads, MaxRenderThreads));

    /// <summary>The choices Preferences offers, in order.</summary>
    public static PerformancePreset[] NamedPresets { get; } =
        [PerformancePreset.Lean, PerformancePreset.Balanced, PerformancePreset.Responsive];

    /// <summary>
    /// The named preset these values equal, or <see cref="PerformancePreset.Custom"/>.
    /// The idle delay is ignored while soft trims are off: it has no effect then.
    /// </summary>
    public PerformancePreset DetectPreset()
    {
        foreach (var preset in new[] { PerformancePreset.Balanced, PerformancePreset.Lean, PerformancePreset.Responsive })
        {
            if (EquivalentTo(For(preset)))
                return preset;
        }
        return PerformancePreset.Custom;
    }

    /// <summary>
    /// The named preset closest to these values: each number compared across its range, each
    /// switch counted as half a range. A tie goes to Balanced. Used to migrate the hand-tuned
    /// values the old Advanced controls could set (#2412).
    /// </summary>
    public PerformancePreset NearestPreset()
    {
        var exact = DetectPreset();
        if (exact != PerformancePreset.Custom)
            return exact;
        return new[] { PerformancePreset.Balanced, PerformancePreset.Lean, PerformancePreset.Responsive }
            .OrderBy(p => DistanceTo(For(p)))
            .First();
    }

    private double DistanceTo(PerformanceSettings other)
    {
        static double Span(int a, int b, int min, int max) => Math.Abs(a - b) / (double)(max - min);
        return Span(TileCacheBudgetMb, other.TileCacheBudgetMb, MinTileCacheBudgetMb, MaxTileCacheBudgetMb)
            + Span(SinglePageCachedPages, other.SinglePageCachedPages, MinSinglePageCachedPages, MaxSinglePageCachedPages)
            + Span(ThumbnailKeepMargin, other.ThumbnailKeepMargin, MinThumbnailKeepMargin, MaxThumbnailKeepMargin)
            + Span(RenderThreads, other.RenderThreads, MinRenderThreads, Math.Max(MinRenderThreads + 1, MaxRenderThreads))
            + (ThumbnailPrewarm == other.ThumbnailPrewarm ? 0 : 0.5)
            + (SoftCacheTrims == other.SoftCacheTrims ? 0 : 0.5);
    }

    private bool EquivalentTo(PerformanceSettings other) =>
        TileCacheBudgetMb == other.TileCacheBudgetMb
        && SinglePageCachedPages == other.SinglePageCachedPages
        && ThumbnailPrewarm == other.ThumbnailPrewarm
        && ThumbnailKeepMargin == other.ThumbnailKeepMargin
        && SoftCacheTrims == other.SoftCacheTrims
        && (!SoftCacheTrims || IdleTrimSeconds == other.IdleTrimSeconds)
        && RenderThreads == other.RenderThreads;

    /// <summary>
    /// Read the persisted values (#2412). A named preset in the file reproduces that preset on
    /// THIS machine (its render-thread count follows the CPU count); the names older builds
    /// wrote (LowMemory, Fast) read as Lean and Responsive. "Custom", which older builds wrote
    /// for values tuned in the removed Advanced controls, migrates to the nearest preset.
    /// "Manual" keeps the stored values, clamped: that is how tests and benchmarks set them.
    /// A file written before these settings existed holds only defaults and so reads as Balanced.
    /// </summary>
    public static PerformanceSettings FromWindowSettings(WindowSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var stored = new PerformanceSettings(
            settings.TileCacheBudgetMb,
            settings.SinglePageCachedPages,
            settings.ThumbnailPrewarm,
            settings.ThumbnailKeepMargin,
            settings.CacheTrimSoftTriggers,
            settings.CacheTrimIdleSeconds,
            settings.RenderThreads).Clamped();

        switch (settings.PerformancePreset)
        {
            case "LowMemory":
                return Lean;
            case "Fast":
                return Responsive;
            case ManualPresetName:
                return stored;
        }
        if (Enum.TryParse<PerformancePreset>(settings.PerformancePreset, out var preset)
            && preset != PerformancePreset.Custom)
        {
            return For(preset);
        }
        return For(stored.NearestPreset());
    }

    /// <summary>The settings-file preset name that keeps hand-set values (tests, benchmarks).</summary>
    public const string ManualPresetName = "Manual";

    /// <summary>Write these values, and the preset they match, into <paramref name="settings"/>.</summary>
    public void WriteTo(WindowSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var preset = DetectPreset();
        settings.PerformancePreset = preset == PerformancePreset.Custom ? ManualPresetName : preset.ToString();
        settings.TileCacheBudgetMb = TileCacheBudgetMb;
        settings.SinglePageCachedPages = SinglePageCachedPages;
        settings.ThumbnailPrewarm = ThumbnailPrewarm;
        settings.ThumbnailKeepMargin = ThumbnailKeepMargin;
        settings.CacheTrimSoftTriggers = SoftCacheTrims;
        settings.CacheTrimIdleSeconds = IdleTrimSeconds;
        settings.RenderThreads = RenderThreads;
    }
}
