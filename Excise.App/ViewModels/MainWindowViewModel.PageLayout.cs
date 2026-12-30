using System.ComponentModel;
using System.Reactive;
using Excise.Avalonia.Controls;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// View > Page Layout. The job lives on <see cref="PageLayoutActions"/>, which the views bind to directly.
/// </summary>
internal partial class MainWindowViewModel
{
    public PageLayoutActions PageLayout { get; private set; }

    int IPageNavigationHost.PagesAcross => PageLayout.PagesAcross;

    /// <summary>The status bar's mode word names the layout.</summary>
    private void OnPageLayoutPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PageLayoutActions.IsContinuousView) or nameof(PageLayoutActions.IsTwoPageView))
            this.RaisePropertyChanged(nameof(CurrentModeText));
    }
}
