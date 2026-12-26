using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Threading;
using Excise.App.ViewModels;

namespace Excise.App.Views;

/// <summary>
/// Attach the one native menu this window keeps for its life (#1584, #2473).
/// Avalonia.Native throws if a window is given a second NativeMenu instance.
/// The menu mirrors MainMenuBar, whose bindings follow a tab switch.
/// </summary>
internal sealed class MainWindowNativeMenu
{
    private readonly MainWindow _window;
    private NativeMenu? _nativeMenu;
    private bool _isNativeWindowOpened;
    private bool _attachScheduled;
    private int _attachAttempts;
    private const int MaxAttachAttempts = 40;
    private static readonly TimeSpan AttachRetryDelay = TimeSpan.FromMilliseconds(50);

    public MainWindowNativeMenu(MainWindow window) => _window = window;

    /// <summary>
    /// #1584: the headless platform has no native-menu exporter, so the window
    /// never attaches its menu there. Tests set this to run the attach path
    /// anyway (NativeMenu.SetMenu is a no-op without an exporter) and observe
    /// the menu a tab switch leaves on the window.
    /// </summary>
    internal bool AttachesWithoutExporterForTesting { get; set; }

    internal bool IsNativeWindowOpened => _isNativeWindowOpened;

    internal void NoteOpened()
    {
        _isNativeWindowOpened = true;
        ScheduleConfigure();
    }

    internal void ScheduleConfigure(TimeSpan? delay = null)
    {
        if ((!OperatingSystem.IsMacOS() && !AttachesWithoutExporterForTesting)
            || _attachScheduled)
            return;

        _attachScheduled = true;

        void Configure()
        {
            _attachScheduled = false;
            if (_window.DataContext is MainWindowViewModel)
                ConfigureMenu();
        }

        if (delay is { } retryDelay)
            DispatcherTimer.RunOnce(Configure, retryDelay, DispatcherPriority.Background);
        else
            Dispatcher.UIThread.Post(Configure, DispatcherPriority.ApplicationIdle);
    }

    private void ConfigureMenu()
    {
        // NativeMenu caches the platform exporter lookup. Attaching before the
        // native window/exporter exists can cache a null exporter and leave
        // macOS with only its default app menu, so wait until the exporter is
        // actually available before setting the attached menu property.
        if (!AttachesWithoutExporterForTesting)
        {
            if (!OperatingSystem.IsMacOS() || !_isNativeWindowOpened)
            {
                return;
            }

            if (_window.PlatformImpl?.TryGetFeature<ITopLevelNativeMenuExporter>() is null)
            {
                if (_attachAttempts++ < MaxAttachAttempts)
                    ScheduleConfigure(AttachRetryDelay);
                return;
            }
        }

        _attachAttempts = 0;
        var menuBar = _window.FindControl<Menu>("MainMenuBar");
        if (menuBar == null)
            return;
        _nativeMenu ??= MacNativeMenuBuilder.Create(menuBar);

        // The application (app-name) menu is owned by App and set on the
        // Application before the first window exists (#834) — it must precede
        // Avalonia's one-shot app-menu exporter, which a window-side set cannot.
        // Here we only attach the window (menu-bar) menu; the TopLevel exporter
        // does subscribe to changes, so setting it after the window opens works.
        // Always the same instance, so after the first call this is a no-op
        // for the exporter; the mirrored items' changes are what it re-exports.
        NativeMenu.SetMenu(_window, _nativeMenu);
    }
}
