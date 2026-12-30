using System.ComponentModel;
using System.Reactive;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// View ▸ Rotate View (#2324). The job lives on <see cref="ViewRotationActions"/>.
/// </summary>
internal partial class MainWindowViewModel
{
    public ViewRotationActions ViewTurn { get; private set; } = null!;

    int IPageNavigationHost.ShownViewRotation => ViewTurn.ShownViewRotation;

    int IPageImageCopyHost.ShownViewRotation => ViewTurn.ShownViewRotation;
}
