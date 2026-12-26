using System.Reactive;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// View ▸ Rotate View (#2324): every page is shown turned, for reading a sideways scan. Nothing is written
/// to the document, so there is nothing to save or undo; opening a document starts the right way up. The
/// Document menu's Rotate Page is the command that changes the file.
/// </summary>
internal partial class MainWindowViewModel
{
    private int _viewRotation;

    public ReactiveCommand<Unit, Unit> RotateViewLeftCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> RotateViewRightCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ResetViewRotationCommand { get; private set; } = null!;

    /// <summary>The reader's choice, in degrees clockwise.</summary>
    public int ViewRotation
    {
        get => _viewRotation;
        internal set
        {
            value = ((value % 360) + 360) % 360;
            if (_viewRotation == value)
                return;
            _viewRotation = value;
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(IsViewRotated));
            RefreshShownViewRotation();
        }
    }

    public bool IsViewRotated => _viewRotation != 0;

    /// <summary>
    /// What the viewer shows. Marking redactions, designing a form, typing on the page and placing a
    /// signature show the page the way up it is saved, because what they place is saved that way up.
    /// </summary>
    public int ShownViewRotation { get; private set; }

    private void RefreshShownViewRotation()
    {
        var shown = Placement != null || _activeTool is ActiveTool.Redaction or ActiveTool.FormAuthoring or ActiveTool.Typewriter
            ? 0
            : _viewRotation;
        if (ShownViewRotation == shown)
            return;
        ShownViewRotation = shown;
        this.RaisePropertyChanged(nameof(ShownViewRotation));
        Navigation?.ReapplyFitModeIfNeeded();
    }

    private void RotateView(int degrees)
    {
        if (IsDocumentLoaded)
            ViewRotation += degrees;
    }
}
