using System.ComponentModel;
using System.Reactive;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// View ▸ Rotate View (#2324). The job lives on <see cref="ViewRotationActions"/>.
/// </summary>
internal partial class MainWindowViewModel
{
    internal ViewRotationActions ViewTurn { get; private set; } = null!;

    public ReactiveCommand<Unit, Unit> RotateViewLeftCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> RotateViewRightCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ResetViewRotationCommand { get; private set; } = null!;

    /// <summary>The reader's choice, in degrees clockwise.</summary>
    public int ViewRotation
    {
        get => ViewTurn.ViewRotation;
        internal set => ViewTurn.ViewRotation = value;
    }

    public bool IsViewRotated => ViewTurn.IsViewRotated;

    /// <summary>
    /// What the viewer shows. Marking redactions, designing a form, typing on the page and placing a
    /// signature show the page the way up it is saved, because what they place is saved that way up.
    /// </summary>
    public int ShownViewRotation => ViewTurn.ShownViewRotation;

    internal void RefreshShownViewRotation() => ViewTurn.RefreshShownViewRotation();

    /// <summary>Re-raises the rotation's property changes under the same names.</summary>
    private void OnViewTurnPropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        this.RaisePropertyChanged(e.PropertyName);

    private void RotateView(int degrees) => ViewTurn.RotateView(degrees);
}
