using System;
using Avalonia;
using Avalonia.Controls;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.App.ViewModels;
using Excise.Avalonia.Controls;

namespace Excise.App.Views;

/// <summary>
/// Apply this window's persisted preferences and Preferences → Performance
/// to the viewer: tile budget, single-page cache, render concurrency, and the
/// cache-trim policy App wires.
/// </summary>
internal sealed class MainWindowPreferences
{
    private readonly MainWindow _window;
    private readonly ISettingsStore _settingsStore;
    private WindowSettings _windowSettings = null!;
    private PerformanceSettings _performanceSettings = PerformanceSettings.Balanced;

    public MainWindowPreferences(MainWindow window, ISettingsStore settingsStore)
    {
        _window = window;
        _settingsStore = settingsStore;
    }

    /// <summary>
    /// Raised on the UI thread when Preferences → Performance changes the soft
    /// cache-trim policy; App forwards it to the live trim coordinator.
    /// </summary>
    internal event Action<CacheTrimPolicy>? CacheTrimPolicyChanged;

    internal void LoadAndApplyWindowSettings()
    {
        _windowSettings = _settingsStore.Load();
        _windowSettings.ApplyTo(_window);
        _performanceSettings = PerformanceSettings.FromWindowSettings(_windowSettings);
    }

    /// <summary>
    /// The viewer and the #1478 cache-trim policy from this window's settings.
    /// App wires the trim coordinator; the window only reports what to wire.
    /// </summary>
    internal (PdfViewerControl? Viewer, CacheTrimPolicy Policy) CacheTrimTarget() =>
        (_window.Viewer, CacheTrimPolicyFor(_performanceSettings));

    /// <summary>
    /// Join (or, with null, leave) the app-wide tile budget every document
    /// window shares (#1551 follow-up). Set by App when the window is created
    /// and cleared when it closes. The shared budget takes this window's
    /// Preferences → Performance tile budget, like every later apply does, so
    /// the most recently applied value is the app-wide one.
    /// </summary>
    internal void UseSharedTileBudget(PdfViewerTileBudget? budget)
    {
        var viewer = _window.Viewer;
        if (viewer == null)
            return;
        if (budget != null)
            budget.ByteBudget = _performanceSettings.TileCacheBudgetBytes;
        viewer.SharedTileBudget = budget;
    }

    internal CacheTrimPolicy CacheTrimPolicyFor(PerformanceSettings settings) =>
        CacheTrimPolicy.For(_windowSettings.CacheTrimOnMemoryPressure, settings);

    /// <summary>
    /// Push performance settings into the viewer (UI thread): tile budget,
    /// single-page cache, render concurrency; then the trim policy to App.
    /// </summary>
    internal void OnPerformanceSettingsApplied(object? sender, PerformanceSettings settings)
    {
        _performanceSettings = settings;
        if (_window.Viewer is { } viewer)
        {
            viewer.ContinuousTileCacheByteBudget = settings.TileCacheBudgetBytes;
            if (viewer.SharedTileBudget is { } shared)
                shared.ByteBudget = settings.TileCacheBudgetBytes;
            viewer.SinglePageCacheCapacity = settings.SinglePageCachedPages;
            viewer.ContinuousRenderConcurrency = settings.RenderThreads;
        }
        CacheTrimPolicyChanged?.Invoke(CacheTrimPolicyFor(settings));
    }

    internal void ApplyPersistedPreferences(MainWindowViewModel viewModel, WindowSettings settings, Action subscribe)
    {
        viewModel.ApplyPersistedPreferences(settings);
        // Preferences → Performance: subscribe first so the restore below
        // reaches the viewer through the same path a Save does.
        subscribe();
        viewModel.ApplyPersistedPerformanceSettings(settings);
    }

    internal WindowSettings SettingsForBind(bool rebinding) =>
        rebinding ? _settingsStore.Load() : _windowSettings;

    internal void SubscribePerformance(MainWindowViewModel viewModel, Action<Action> remember)
    {
        viewModel.PerformanceSettingsApplied += OnPerformanceSettingsApplied;
        remember(() => viewModel.PerformanceSettingsApplied -= OnPerformanceSettingsApplied);
    }

    /// <summary>#2002: the Appearance preference applies app-wide, now and on change.</summary>
    internal void SubscribeAppearance(MainWindowViewModel viewModel, Action<Action> remember)
    {
        AppearanceService.Apply(Application.Current, viewModel.Appearance);
        System.ComponentModel.PropertyChangedEventHandler appearanceChanged = (_, e) =>
        {
            if (e.PropertyName == nameof(MainWindowViewModel.Appearance))
                AppearanceService.Apply(Application.Current, viewModel.Appearance);
            else if (e.PropertyName == nameof(MainWindowViewModel.TranslucentSidebar))
                AppearanceService.RequestTranslucency(_window, viewModel.TranslucentSidebar);
        };
        AppearanceService.RequestTranslucency(_window, viewModel.TranslucentSidebar);
        viewModel.PropertyChanged += appearanceChanged;
        remember(() => viewModel.PropertyChanged -= appearanceChanged);
    }
}
