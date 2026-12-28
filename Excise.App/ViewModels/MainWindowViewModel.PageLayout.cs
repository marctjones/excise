using System.ComponentModel;
using System.Reactive;
using Excise.Avalonia.Controls;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// View > Page Layout. The job lives on <see cref="PageLayoutActions"/>; these members forward under the
/// names bindings use.
/// </summary>
internal partial class MainWindowViewModel
{
    internal PageLayoutActions PageLayout { get; private set; }

    public ReactiveCommand<Unit, Unit> ToggleTwoPageViewCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ToggleCoverPageCommand { get; private set; } = null!;

    public PdfViewMode ViewMode
    {
        get => PageLayout.ViewMode;
        set => PageLayout.ViewMode = value;
    }

    public bool IsContinuousView => PageLayout.IsContinuousView;

    /// <inheritdoc cref="PageLayoutActions.ContinuousScrollPreference"/>
    public bool ContinuousScrollPreference => PageLayout.ContinuousScrollPreference;

    public void ApplyContinuousScrollPreference(bool enabled) => PageLayout.ApplyContinuousScrollPreference(enabled);

    /// <inheritdoc cref="PageLayoutActions.IsTwoPageView"/>
    public bool IsTwoPageView => PageLayout.IsTwoPageView;

    /// <inheritdoc cref="PageLayoutActions.ShowCoverPageAlone"/>
    public bool ShowCoverPageAlone => PageLayout.ShowCoverPageAlone;

    /// <inheritdoc cref="PageLayoutActions.PageSpread"/>
    public PdfPageSpread PageSpread => PageLayout.PageSpread;

    int IPageNavigationHost.PagesAcross => PageLayout.PagesAcross;

    /// <summary>Re-raises the page layout's property changes under the same names.</summary>
    private void OnPageLayoutPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        this.RaisePropertyChanged(e.PropertyName);
        if (e.PropertyName == nameof(IsContinuousView))
            this.RaisePropertyChanged(nameof(CurrentModeText));
    }
}
