using System;
using System.Reactive;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// View ▸ Full Screen (#2316): the page and nothing else. The window hides its menu, toolbars, tabs,
/// sidebar and status bar and fills the screen; the reader's zoom and page layout stay theirs, and a
/// Fit Width or Fit Page fits the larger area. It belongs to the window, so it is not persisted and a
/// tab switch keeps it.
/// </summary>
internal partial class MainWindowViewModel
{
    private bool _isFullScreen;

    /// <summary>F11, ⌃⌘F on macOS.</summary>
    public ReactiveCommand<Unit, Unit> ToggleFullScreenCommand { get; private set; } = null!;

    /// <summary>The window shows only the page.</summary>
    public bool IsFullScreen
    {
        get => _isFullScreen;
        internal set
        {
            if (_isFullScreen == value)
                return;
            this.RaiseAndSetIfChanged(ref _isFullScreen, value);
            RaiseSidebarChanged();
        }
    }

    private void ToggleFullScreen()
    {
        if (!IsFullScreen && !IsDocumentLoaded)
            return;
        IsFullScreen = !IsFullScreen;
        if (IsFullScreen)
            _toastService.ShowInfo($"Press Esc or {FullScreenKey} to leave full screen");
    }

    private static string FullScreenKey => Services.Input.CommandShortcutPolicy.GetDisplayText(
        Excise.Core.Automation.PdfCommandRegistry.Get(Excise.Core.Automation.PdfCommandIds.ToggleFullScreen),
        OperatingSystem.IsMacOS())!;
}
