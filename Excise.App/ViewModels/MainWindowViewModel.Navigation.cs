using System.ComponentModel;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// Navigation and zoom on the main view-model: the state and commands live in
/// <see cref="PageNavigationViewModel"/> (#2381); the main view-model re-raises its property
/// changes so existing bindings keep working, and is its <see cref="IPageNavigationHost"/>.
/// </summary>
internal partial class MainWindowViewModel : IPageNavigationHost
{
    public PageNavigationViewModel Navigation { get; }

    private void OnNavigationPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            // Raised through IPageNavigationHost, in the order the page-change
            // refresh needs; re-raising here would notify twice.
            case nameof(PageNavigationViewModel.CurrentPageIndex):
            case nameof(PageNavigationViewModel.ZoomLevel):
                return;
            default:
                this.RaisePropertyChanged(e.PropertyName);
                return;
        }
    }
}
