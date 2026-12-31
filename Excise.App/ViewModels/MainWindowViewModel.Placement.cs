using ReactiveUI;
using System.ComponentModel;

namespace Excise.App.ViewModels;

internal partial class MainWindowViewModel
{
    private PagePlacementViewModel? _watchedPlacement;

    private void OnPlacingPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_watchedPlacement != null)
            _watchedPlacement.PropertyChanged -= OnPlacementPropertyChanged;
        _watchedPlacement = Placing.Placement;
        if (_watchedPlacement != null)
            _watchedPlacement.PropertyChanged += OnPlacementPropertyChanged;

        ViewTurn.RefreshShownViewRotation(); // #2324: before the frame is laid over the page
        RaisePlacementText();
    }

    private void OnPlacementPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PagePlacementViewModel.Instructions))
            RaisePlacementText();
    }

    private void RaisePlacementText()
    {
        this.RaisePropertyChanged(nameof(CurrentModeText));
        this.RaisePropertyChanged(nameof(ArmedAnnotationTool));
        RaiseToolSelection();
        this.RaisePropertyChanged(nameof(IsViewModeShown));
        this.RaisePropertyChanged(nameof(CanSaveFlattenedCopy));
    }
}
