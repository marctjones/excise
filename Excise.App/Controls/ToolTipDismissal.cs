using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Excise.App.Controls;

/// <summary>
/// Hides an open tooltip once it is no longer wanted (#2555). Avalonia hides one only when the
/// pointer next moves or clicks in one of the app's windows, so a tooltip stayed over the page while
/// the reader typed, ran menu commands or used another app. As the systems' own tooltips do, one now
/// also hides on a key press, when its window stops being the active one, when another opens, and
/// after <see cref="ShowDuration"/>. It comes back when the pointer leaves the control and returns.
/// </summary>
internal static class ToolTipDismissal
{
    /// <summary>How long a tooltip stays without any input: AppKit's ten seconds, long enough to read a field's notes.</summary>
    internal static readonly TimeSpan ShowDuration = TimeSpan.FromSeconds(10);

    private static bool _installed;
    private static Control? _owner;
    private static DispatcherTimer? _timer;

    /// <summary>Watch every window's tooltips. Later calls do nothing.</summary>
    internal static void Install()
    {
        if (_installed)
            return;
        _installed = true;

        ToolTip.ToolTipOpeningEvent.AddClassHandler<Control>((control, _) => Opened(control));
        ToolTip.ToolTipClosingEvent.AddClassHandler(typeof(Control), (sender, _) => Closed(sender));
        InputElement.KeyDownEvent.AddClassHandler<TopLevel>(
            (_, _) => Hide(), RoutingStrategies.Tunnel, handledEventsToo: true);
        InputElement.PointerPressedEvent.AddClassHandler<TopLevel>(
            (_, _) => Hide(), RoutingStrategies.Tunnel, handledEventsToo: true);
        WindowBase.IsActiveProperty.Changed.AddClassHandler<Window, bool>((window, e) =>
        {
            if (!e.NewValue.Value && _owner is { } owner && TopLevel.GetTopLevel(owner) == window)
                Hide();
        });
    }

    private static void Opened(Control control)
    {
        if (!ReferenceEquals(_owner, control))
            Hide();
        _owner = control;
        _timer ??= new DispatcherTimer(ShowDuration, DispatcherPriority.Background, (_, _) => Hide());
        _timer.Stop();
        _timer.Start();
    }

    private static void Closed(object? control)
    {
        if (!ReferenceEquals(_owner, control))
            return;
        _owner = null;
        _timer?.Stop();
    }

    private static void Hide()
    {
        _timer?.Stop();
        var owner = _owner;
        _owner = null;
        owner?.ClearValue(ToolTip.IsOpenProperty);
    }
}
