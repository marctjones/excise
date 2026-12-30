using System.ComponentModel;
using System.Reactive;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>View ▸ Full Screen. The job lives on <see cref="FullScreenMode"/>.</summary>
internal partial class MainWindowViewModel
{
    public FullScreenMode FullScreen { get; private set; } = null!;

    private void OnFullScreenPropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        Sidebar.RaiseSidebarChanged();
}
