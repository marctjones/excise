using System;
using System.Reactive;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// View ▸ Rotate View (#2324): every page is shown turned, for reading a sideways scan. Nothing is written
/// to the document, so there is nothing to save or undo; opening a document starts the right way up. The
/// Document menu's Rotate Page is the command that changes the file.
/// </summary>
internal sealed class ViewRotationActions : ViewModelBase
{
    private readonly OpenDocument _document;
    private readonly PageTool _tool;
    private readonly PlacementActions _placing;
    private readonly PageNavigationViewModel _navigation;
    private int _viewRotation;

    internal ViewRotationActions(
        OpenDocument document,
        PageTool tool,
        PlacementActions placing,
        PageNavigationViewModel navigation)
    {
        _document = document;
        _tool = tool;
        _placing = placing;
        _navigation = navigation;
        RotateViewLeftCommand = ReactiveCommand.Create(() => RotateView(-90));
        RotateViewRightCommand = ReactiveCommand.Create(() => RotateView(90));
        ResetViewRotationCommand = ReactiveCommand.Create(() => { ViewRotation = 0; });
    }

    public ReactiveCommand<Unit, Unit> RotateViewLeftCommand { get; }

    public ReactiveCommand<Unit, Unit> RotateViewRightCommand { get; }

    public ReactiveCommand<Unit, Unit> ResetViewRotationCommand { get; }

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
            this.RaisePropertyChanged(nameof(ViewRotation));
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

    internal void RefreshShownViewRotation()
    {
        var shown = _placing.Placement != null || _tool.Active is ActiveTool.Redaction or ActiveTool.FormAuthoring or ActiveTool.Typewriter
            ? 0
            : _viewRotation;
        if (ShownViewRotation == shown)
            return;
        ShownViewRotation = shown;
        this.RaisePropertyChanged(nameof(ShownViewRotation));
        _navigation.ReapplyFitModeIfNeeded();
    }

    internal void RotateView(int degrees)
    {
        if (_document.IsLoaded)
            ViewRotation += degrees;
    }
}
