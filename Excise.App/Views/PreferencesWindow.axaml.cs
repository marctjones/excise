using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Excise.App.ViewModels;
using System;

namespace Excise.App.Views;

internal partial class PreferencesWindow : Window
{
    /// <summary>How long a change settles before it applies (#2000).</summary>
    internal static readonly TimeSpan ApplyDelay = TimeSpan.FromMilliseconds(300);

    // #2000: changes apply as they are made. A burst (typing a number, stepping a
    // spinner) applies once, after it settles; closing applies whatever is pending
    // so the last change is never lost. Stopped on close, so it never wakes an idle app (#1462).
    private DispatcherTimer? _applyTimer;
    private PreferencesViewModel? _subscribed;

    public PreferencesWindow()
    {
        InitializeComponent();
        if (this.FindControl<ListBox>("SettingsNav") is { } nav)
            nav.SelectionChanged += OnSettingsNavSelectionChanged;

        // Wire up commands to close the window when DataContext is set
        DataContextChanged += OnDataContextChanged;
        Closing += (_, _) => FlushAndStopApplying();
    }

    /// <summary>Open at a heading, once there is a layout to scroll.</summary>
    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (_subscribed?.StartSection is not { } section || this.FindControl<ListBox>("SettingsNav") is not { } nav)
            return;
        UpdateLayout();
        foreach (var item in nav.Items)
        {
            if (item is ListBoxItem { Tag: string tag } && tag == section)
                nav.SelectedItem = item;
        }
    }

    /// <summary>
    /// #2000: choosing a category scrolls its section header to the top of the
    /// settings pane. Every section stays in the tree (no paging), so keyboard,
    /// automation and the change-apply path see every control at all times.
    /// </summary>
    private void OnSettingsNavSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is not ListBox { SelectedItem: ListBoxItem { Tag: string section } }
            || this.FindControl<Control>(section) is not { } header
            || this.FindControl<ScrollViewer>("SettingsScroller") is not { Content: Visual content } scroller)
            return;
        var top = header.TranslatePoint(new Point(0, 0), content);
        if (top is { } point)
            scroller.Offset = new Vector(scroller.Offset.X, Math.Max(0, point.Y - 8));
    }

    /// <summary>True while a change waits to apply (tests).</summary>
    internal bool HasPendingApply => _applyTimer?.IsEnabled == true;

    private void OnPreferenceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (PreferencesViewModel.IsReadout(e.PropertyName))
            return;
        _applyTimer ??= CreateApplyTimer();
        _applyTimer.Stop();
        _applyTimer.Start();
    }

    private DispatcherTimer CreateApplyTimer()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = ApplyDelay };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            _subscribed?.ApplyNow();
        };
        return timer;
    }

    /// <summary>
    /// The guarantee (#2000): whatever the window shows when it closes is what
    /// applies and persists, whether or not a control raised a change.
    /// </summary>
    private void FlushAndStopApplying()
    {
        _applyTimer?.Stop();
        _applyTimer = null;
        if (_subscribed != null)
        {
            _subscribed.PropertyChanged -= OnPreferenceChanged;
            _subscribed.Assistant?.Stop();
            _subscribed.ApplyNow();
            _subscribed = null;
        }
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_subscribed != null)
            _subscribed.PropertyChanged -= OnPreferenceChanged;
        _subscribed = DataContext as PreferencesViewModel;
        if (_subscribed != null)
        {
            _subscribed.PropertyChanged += OnPreferenceChanged;
            _subscribed.CloseRequested += (_, _) => Close();
        }
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }
}
