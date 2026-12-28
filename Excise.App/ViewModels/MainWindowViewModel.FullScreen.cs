using System.ComponentModel;
using System.Reactive;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>View ▸ Full Screen. The job lives on <see cref="FullScreenMode"/>.</summary>
internal partial class MainWindowViewModel
{
    internal FullScreenMode FullScreen { get; private set; } = null!;

    /// <summary>F11, ⌃⌘F on macOS.</summary>
    public ReactiveCommand<Unit, Unit> ToggleFullScreenCommand { get; private set; } = null!;

    /// <inheritdoc cref="FullScreenMode.IsOn"/>
    public bool IsFullScreen
    {
        get => FullScreen.IsOn;
        internal set => FullScreen.IsOn = value;
    }

    private void OnFullScreenPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        this.RaisePropertyChanged(nameof(IsFullScreen));
        Sidebar.RaiseSidebarChanged();
    }
}
