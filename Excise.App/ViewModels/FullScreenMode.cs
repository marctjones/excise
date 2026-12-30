using System.Reactive;
using System;
using Excise.App.Services;
using Excise.App.Services.Input;
using Excise.Commands;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// View ▸ Full Screen (#2316): the page and nothing else. The window hides its menu, toolbars, tabs,
/// sidebar and status bar and fills the screen; the reader's zoom and page layout stay theirs, and a
/// Fit Width or Fit Page fits the larger area. It belongs to the window, so it is not persisted and a
/// tab switch keeps it.
/// </summary>
internal sealed class FullScreenMode : ViewModelBase
{
    private readonly OpenDocument _document;
    private readonly ToastService _toastService;
    private bool _isOn;

    internal FullScreenMode(OpenDocument document, ToastService toastService)
    {
        _document = document;
        _toastService = toastService;
        ToggleFullScreenCommand = ReactiveCommand.Create(Toggle);
    }

    /// <summary>F11, ⌃⌘F on macOS.</summary>
    public ReactiveCommand<Unit, Unit> ToggleFullScreenCommand { get; }

    /// <summary>The window shows only the page.</summary>
    public bool IsOn
    {
        get => _isOn;
        set => this.RaiseAndSetIfChanged(ref _isOn, value);
    }

    internal void Toggle()
    {
        if (!IsOn && !_document.IsLoaded)
            return;
        IsOn = !IsOn;
        if (IsOn)
            _toastService.ShowInfo(UiText.Format(Strings.PressEscOrToLeaveFull, Key));
    }

    private static string Key => CommandShortcutPolicy.GetDisplayText(
        PdfCommandRegistry.Get(PdfCommandIds.ToggleFullScreen), OperatingSystem.IsMacOS())!;
}
