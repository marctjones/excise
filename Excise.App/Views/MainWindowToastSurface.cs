using System;
using Avalonia.Controls;
using Avalonia.Threading;
using Excise.App.ViewModels;
using Excise.App.Controls;

namespace Excise.App.Views;

/// <summary>
/// Toast notices on the window (#2385, #2598, #2840). XAML keeps the handler names.
/// </summary>
internal sealed class MainWindowToastSurface
{
    private readonly MainWindow _window;
    private DispatcherTimer? _toastTimer;
    private Excise.App.Services.ToastService.ToastEventArgs? _shownToast;

    internal MainWindowToastSurface(MainWindow window) => _window = window;

    /// <summary>
    /// Handle toast notifications from the ViewModel.
    /// Shows a notice for 5 seconds, or 8 when it has a button to press, then auto-dismisses.
    /// </summary>
    internal void OnToastRequested(object? sender, Excise.App.Services.ToastService.ToastEventArgs e)
    {
        try
        {
            var notice = _window.FindControl<Excise.App.Controls.NoticeBar>("ToastInfoBar");
            if (notice == null)
                return;

            notice.Severity = e.Severity switch
            {
                Excise.App.Services.ToastService.ToastSeverity.Error => Excise.App.Models.NoticeSeverity.Error,
                Excise.App.Services.ToastService.ToastSeverity.Warning => Excise.App.Models.NoticeSeverity.Warning,
                Excise.App.Services.ToastService.ToastSeverity.Success => Excise.App.Models.NoticeSeverity.Success,
                _ => Excise.App.Models.NoticeSeverity.Informational
            };
            notice.Title = e.Message;
            notice.Message = e.Details;
            notice.ActionLabel = e.Action?.Label;
            notice.IsOpen = true;
            _shownToast = e;

            // Auto-dismiss using a single reusable UI-thread
            // timer. Restarting an existing timer (rather than spawning a new
            // System.Timers.Timer per toast) means at most one pending dismiss
            // exists, it runs on the dispatcher, and it cannot leak a callback
            // past the dispatcher's lifetime — which is what made headless GUI
            // tests flaky.
            _toastTimer ??= CreateToastTimer(notice);
            _toastTimer.Stop();
            _toastTimer.Interval = TimeSpan.FromSeconds(e.Action == null ? 5 : 8);
            _toastTimer.Start();
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            System.Console.WriteLine($"Error displaying toast: {ex.Message}");
        }
#pragma warning restore CA1031
    }

    /// <summary>What a toast says or offers is out of date: close it, unless another has replaced it.</summary>
    internal void OnToastDismissed(object? sender, Excise.App.Services.ToastService.ToastEventArgs e)
    {
        if (ReferenceEquals(e, _shownToast))
            CloseToast();
    }

    internal void OnUnsavedWorkNoticeAction(object? sender, EventArgs e) =>
        _ = (_window.DataContext as MainWindowViewModel)?.RecoveryActions.ActOnUnsavedWorkNoticeAsync();

    /// <summary>The toast's button (#2598): the toast goes first, so its button works once.</summary>
    internal void OnToastActionRequested(object? sender, EventArgs e)
    {
        var action = _shownToast?.Action;
        CloseToast();
        _ = action?.RunAsync();
    }

    /// <summary>Close the toast now.</summary>
    internal void CloseToast()
    {
        _toastTimer?.Stop();
        _shownToast = null;
        if (_window.FindControl<Excise.App.Controls.NoticeBar>("ToastInfoBar") is { } notice)
            notice.IsOpen = false;
    }

    /// <summary>Cancel any pending toast auto-dismiss so nothing is left queued on the dispatcher.</summary>
    internal void Stop() => _toastTimer?.Stop();

    /// <summary>
    /// Build the reusable toast auto-dismiss timer. It runs on the UI thread, so it is inherently
    /// bound to the dispatcher's lifetime — no cross-thread marshaling, nothing left to drain at
    /// teardown. A toast with a button waits while the pointer or the keyboard focus is on it.
    /// </summary>
    private DispatcherTimer CreateToastTimer(Excise.App.Controls.NoticeBar notice)
    {
        var timer = new DispatcherTimer();
        timer.Tick += (_, _) =>
        {
            if (_shownToast?.Action == null || !(notice.IsPointerOver || notice.IsKeyboardFocusWithin))
                CloseToast();
        };
        return timer;
    }
}
