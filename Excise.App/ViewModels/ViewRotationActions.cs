using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// View ▸ Rotate View (#2324): every page is shown turned, for reading a sideways scan. Nothing is written
/// to the document, so there is nothing to save or undo; opening a document starts the right way up. The
/// Document menu's Rotate Page is the command that changes the file.
/// </summary>
internal sealed class ViewRotationActions
{
    private readonly MainWindowViewModel _vm;
    private int _viewRotation;

    internal ViewRotationActions(MainWindowViewModel vm) => _vm = vm;

    /// <summary>The reader's choice, in degrees clockwise.</summary>
    internal int ViewRotation
    {
        get => _viewRotation;
        set
        {
            value = ((value % 360) + 360) % 360;
            if (_viewRotation == value)
                return;
            _viewRotation = value;
            _vm.RaisePropertyChanged(nameof(MainWindowViewModel.ViewRotation));
            _vm.RaisePropertyChanged(nameof(MainWindowViewModel.IsViewRotated));
            RefreshShownViewRotation();
        }
    }

    internal bool IsViewRotated => _viewRotation != 0;

    /// <summary>
    /// What the viewer shows. Marking redactions, designing a form, typing on the page and placing a
    /// signature show the page the way up it is saved, because what they place is saved that way up.
    /// </summary>
    internal int ShownViewRotation { get; private set; }

    internal void RefreshShownViewRotation()
    {
        var shown = _vm.Placement != null || _vm.ActiveTool is ActiveTool.Redaction or ActiveTool.FormAuthoring or ActiveTool.Typewriter
            ? 0
            : _viewRotation;
        if (ShownViewRotation == shown)
            return;
        ShownViewRotation = shown;
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.ShownViewRotation));
        _vm.Navigation?.ReapplyFitModeIfNeeded();
    }

    internal void RotateView(int degrees)
    {
        if (_vm.IsDocumentLoaded)
            ViewRotation += degrees;
    }
}
