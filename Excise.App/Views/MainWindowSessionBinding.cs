using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Threading;
using Excise.App.ViewModels;
using Excise.Avalonia.Controls;

namespace Excise.App.Views;

/// <summary>
/// Bind this window to the session it shows, let go of the previous one, and
/// switch tabs. Each subscription made while binding is undone on unbind, so a
/// closed session is not kept alive by the window's handlers (#1551, #1554).
/// </summary>
internal sealed class MainWindowSessionBinding
{
    private readonly MainWindow _window;
    private MainWindowViewModel? _boundViewModel;
    private readonly List<Action> _viewModelUnsubscribers = new();
    private bool _hasBoundViewModel;
    private DocumentTabsViewModel? _documentTabs;
    private readonly ConditionalWeakTable<MainWindowViewModel, StrongBox<double>> _scrollFractions = new();
    private bool _switchingSession;
    private int _switchGeneration;

    public MainWindowSessionBinding(MainWindow window) => _window = window;

    internal bool SwitchingSession => _switchingSession;

    internal void Remember(Action unsubscribe) => _viewModelUnsubscribers.Add(unsubscribe);

    internal DocumentTabsViewModel? DocumentTabs
    {
        get => _documentTabs;
        set
        {
            if (ReferenceEquals(value, _documentTabs))
                return;
            if (_documentTabs != null)
                _documentTabs.PropertyChanged -= OnDocumentTabsPropertyChanged;

            _documentTabs = value;
            var host = _window.FindControl<Control>("DocumentTabStripHost");
            if (host != null)
            {
                host.DataContext = value;
                host.IsVisible = value != null;
            }
            if (value != null)
            {
                value.PropertyChanged += OnDocumentTabsPropertyChanged;
                ShowSelectedTab();
            }
        }
    }

    internal bool HasUnsavedChanges => _documentTabs is { } tabs
        ? tabs.HasUnsavedChanges
        : _window.DataContext is MainWindowViewModel { HasUnsavedDocumentChanges: true };

    internal void OnDataContextChanged()
    {
        var next = _window.DataContext as MainWindowViewModel;
        if (ReferenceEquals(next, _boundViewModel))
            return;

        UnbindViewModel();
        if (next != null)
            BindViewModel(next);
    }

    private void BindViewModel(MainWindowViewModel viewModel)
    {
        var rebinding = _hasBoundViewModel;
        _hasBoundViewModel = true;
        _boundViewModel = viewModel;

        if (!viewModel.WindowPreferencesApplied)
        {
            // The first session shown by this window takes the settings loaded
            // when the window was built, exactly as before #1551. A session
            // shown later reads them again, because a Preferences save since
            // then changed them.
            _window.Preferences.ApplyPersistedPreferences(
                viewModel,
                _window.Preferences.SettingsForBind(rebinding),
                () => _window.Subscribe(viewModel));
        }
        else
        {
            _window.Subscribe(viewModel);
            _window.Preferences.OnPerformanceSettingsApplied(viewModel, viewModel.PerformanceSettings);
        }

        // #2316: full screen and dark pages are the window's, so the session it shows next takes them over.
        viewModel.IsFullScreen = _window.IsFullScreen;
        if (_window.DarkPages is { } darkPages)
            viewModel.IsDarkPages = darkPages;
        _window.DarkPages = viewModel.IsDarkPages;
        viewModel.PropertyChanged += _window.OnViewingModeChanged;
        _viewModelUnsubscribers.Add(() => viewModel.PropertyChanged -= _window.OnViewingModeChanged);

        // #1650: the page a "current page" command acts on, which is the page
        // filling the viewport rather than the one owning its top edge.
        viewModel.ViewerMostVisiblePageProvider = _window.MostVisibleViewerPage;
        _window.NativeMenu.ScheduleConfigure();

        // Push the viewer's *visible* viewport (inside-the-scrollbars)
        // into the VM so Fit Width / Fit Page fit against what the user
        // actually sees, not the outer control bounds. Using outer
        // bounds gave a result ~16-20 DIPs too big — exactly the strip
        // a vertical scrollbar reserves — which made Fit Width pop a
        // horizontal scrollbar that then stole more space and broke
        // the fit recursively.
        if (_window.Viewer is { } viewer)
        {
            var initial = viewer.GetVisibleViewportSize();
            viewModel.ViewportWidth = initial.Width;
            viewModel.ViewportHeight = initial.Height;
        }

        if (rebinding)
        {
            // The overlays and the toast belonged to the session shown before.
            _window.CloseToast();
            _window.ViewerConnection.UpdateContinuousSearchHighlights();
            _window.ViewerConnection.UpdateSearchHighlightsCanvas();
            _window.ViewerConnection.UpdateRedactionOverlays();
        }
    }

    internal void UnbindViewModel()
    {
        var viewModel = _boundViewModel;
        if (viewModel == null)
            return;

        _boundViewModel = null;
        foreach (var unsubscribe in _viewModelUnsubscribers)
            unsubscribe();
        _viewModelUnsubscribers.Clear();

        // Only clear the provider if it is still this window's.
        if (viewModel.ViewerMostVisiblePageProvider == (Func<int?>)_window.MostVisibleViewerPage)
            viewModel.ViewerMostVisiblePageProvider = null;
    }

    private void OnDocumentTabsPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DocumentTabsViewModel.SelectedTab))
            ShowSelectedTab();
    }

    private void ShowSelectedTab()
    {
        var next = _documentTabs?.SelectedTab?.Session.ViewModel;
        // No selection means the last tab is leaving and the window is about
        // to close: keep what is shown.
        if (next == null || ReferenceEquals(next, _window.DataContext))
            return;

        SwitchSession(next);
    }

    /// <summary>
    /// Show <paramref name="next"/> in this window. The outgoing session's
    /// scroll position is remembered and the incoming one's restored once the
    /// viewer has laid the document out again.
    /// </summary>
    private void SwitchSession(MainWindowViewModel next)
    {
        if (_window.DataContext is MainWindowViewModel current && _window.Viewer is { } viewer)
        {
            var viewport = viewer.GetViewportDiagnostics();
            if (viewport.IsAvailable)
                _scrollFractions.AddOrUpdate(current, new StrongBox<double>(VerticalFraction(viewport)));
        }
        // Its invoice window would lie over another document's page.
        (_window.DataContext as MainWindowViewModel)?.AttachedInvoice.CloseWindow();

        var generation = ++_switchGeneration;
        _switchingSession = true;
        _window.DataContext = next;

        double? saved = _scrollFractions.TryGetValue(next, out var box) ? box.Value : null;
        Dispatcher.UIThread.Post(() =>
        {
            if (generation != _switchGeneration)
                return;
            try
            {
                if (ReferenceEquals(_window.DataContext, next))
                    // #1974: a new tab has no saved viewport, but the shared
                    // scroller can still hold the outgoing tab's late offset.
                    // Restore its initial top explicitly, just as we restore an
                    // existing tab's saved fraction, before enabling feedback.
                    _window.Viewer?.TrySetViewportVerticalFraction(saved ?? 0);
            }
            finally
            {
                _switchingSession = false;
            }
        }, DispatcherPriority.ContextIdle);
    }

    internal static double VerticalFraction(PdfViewerViewportDiagnostics viewport)
    {
        var range = viewport.Extent.Height - viewport.Viewport.Height;
        if (!(range > 0))
            return 0;
        return Math.Clamp(viewport.Offset.Y / range, 0, 1);
    }
}
