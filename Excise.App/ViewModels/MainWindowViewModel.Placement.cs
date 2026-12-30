using ReactiveUI;
using System.ComponentModel;

namespace Excise.App.ViewModels;

internal partial class MainWindowViewModel
{
    /// <summary>The click-to-place frame (#2586).</summary>
    internal PlacementActions Placing { get; private set; }

    /// <inheritdoc cref="PlacementActions.Placement"/>
    public PagePlacementViewModel? Placement => Placing.Placement;

    /// <summary>Finish anything being typed on the page, then open the frame on the page shown.</summary>
    internal async System.Threading.Tasks.Task BeginPlacementAsync(PlacementRequest request, int? pageNumber = null)
    {
        await PageTyping.CommitOpenEditorsAsync();
        // The frame takes every click on the page, so no other tool is armed while it is open.
        PageTool.Activate(ActiveTool.None);
        Placing.Begin(request, pageNumber ?? CommandTargetPageIndex + 1);
    }

    /// <summary>Open the frame on text that has been typed (#2693).</summary>
    internal System.Threading.Tasks.Task PlaceTextAsync(string text) =>
        string.IsNullOrWhiteSpace(text)
        || !Permissions.EnsureDocumentPermission(Excise.Objects.Encryption.DocumentAction.Annotate, Strings.AddingText)
            ? System.Threading.Tasks.Task.CompletedTask
            : BeginPlacementAsync(Annotations.PlacementForText(text));

    private PagePlacementViewModel? _watchedPlacement;

    private void OnPlacingPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_watchedPlacement != null)
            _watchedPlacement.PropertyChanged -= OnPlacementPropertyChanged;
        _watchedPlacement = Placing.Placement;
        if (_watchedPlacement != null)
            _watchedPlacement.PropertyChanged += OnPlacementPropertyChanged;

        ViewTurn.RefreshShownViewRotation(); // #2324: before the frame is laid over the page
        this.RaisePropertyChanged(e.PropertyName);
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
