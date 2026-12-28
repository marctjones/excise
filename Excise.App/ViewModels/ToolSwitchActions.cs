using Excise.Avalonia.Controls;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>The one tool that owns the page's pointer gestures (#2149).</summary>
internal sealed class ToolSwitchActions
{
    private readonly MainWindowViewModel _vm;
    private readonly OpenDocument _document;

    internal ToolSwitchActions(MainWindowViewModel vm, OpenDocument document)
    {
        _vm = vm;
        _document = document;
    }

    internal void ToggleCopyAreaMode()
    {
        if (_vm.IsCopyAreaMode)
            _vm.SetTool(ActiveTool.CopyArea, on: false);
        else if (_document.IsLoaded && _vm.PageImageCopy.EnsureAllowed())
            SetActiveTool(ActiveTool.CopyArea);
    }

    internal void ToggleCropMode()
    {
        if (_vm.IsCropMode)
            _vm.SetTool(ActiveTool.Crop, on: false);
        else if (_document.IsLoaded && _vm.PageCrop.EnsureAllowed())
            SetActiveTool(ActiveTool.Crop);
    }

    internal async System.Threading.Tasks.Task OnCropRectDrawnAsync(
        Excise.Core.Primitives.PdfRectangle keep, int pageNumber)
    {
        if (_vm.IsCopyAreaMode)
        {
            _vm.SetTool(ActiveTool.CopyArea, on: false);
            await _vm.PageImageCopy.CopyAreaAsync(keep, pageNumber);
            return;
        }
        if (await _vm.PageCrop.CropAsync(keep, pageNumber))
            _vm.SetTool(ActiveTool.Crop, on: false);
    }

    /// <summary>The <c>Is…Mode</c> setters: <c>true</c> activates <paramref name="tool"/>; <c>false</c> deactivates it only if it is the active one.</summary>
    internal void SetTool(ActiveTool tool, bool on)
    {
        if (on)
            SetActiveTool(tool);
        else if (_vm._activeTool == tool)
            SetActiveTool(ActiveTool.None);
    }

    /// <summary>
    /// The only place a tool changes. Switching tools needs no cleanup of the old one by the new one:
    /// there is one value, so the old tool is simply no longer active.
    /// </summary>
    internal void SetActiveTool(ActiveTool next)
    {
        // What the user was in the middle of ends with the tool that was doing it, and is kept: a
        // polyline not yet finished, and the click-to-place frame, which takes every click on the
        // page while it is open and so would go on stamping under the next tool.
        _vm.FinishDrawing();
        _vm.Placing.Finish();

        var previous = _vm._activeTool;
        if (previous == next)
            return;

        _vm._activeTool = next;

        // Markup is a kind armed on text selection; any other tool drops it.
        if (next != ActiveTool.TextSelection)
            _vm.AnnotationTools.DropMarkupArming();

        if (MainWindowViewModel.IsEditingTool(next))
            _vm.ViewMode = PdfViewMode.SinglePage;
        else if (MainWindowViewModel.IsEditingTool(previous))
            _vm.RestoreViewModeFromPreference();

        if (previous == ActiveTool.Typewriter)
            _vm.TypewriterStyle.ClearActiveTypewriterOperation(); // #781: hide the style inspector on exit

        RaiseToolChanged(previous);
        RaiseToolChanged(next);
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.ActiveTool));
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.InteractionMode));
        _vm.RefreshShownViewRotation(); // #2324
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.CurrentModeText));
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.ArmedAnnotationTool));
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.IsTypewriterStyleInspectorVisible));
        // The right sidebar's panel selector depends on redaction mode, and so does whether the
        // host shows at all (#1654).
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.ShowPendingRedactionsPanel));
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.ShowRightModePanel));
        _vm.RaisePropertyChanged(nameof(MainWindowViewModel.IsRightSidebarVisible));
        _vm.RaiseToolSelection(); // #1988
    }

    private void RaiseToolChanged(ActiveTool tool)
    {
        switch (tool)
        {
            case ActiveTool.TextSelection: _vm.RaisePropertyChanged(nameof(MainWindowViewModel.IsTextSelectionMode)); break;
            case ActiveTool.Redaction:
                _vm.RaisePropertyChanged(nameof(MainWindowViewModel.IsRedactionMode));
                _vm.RaisePropertyChanged(nameof(MainWindowViewModel.ShowsExtendedOptionalContent)); // #2088
                _vm.RaisePropertyChanged(nameof(MainWindowViewModel.ShowsDarkPages)); // #2316
                break;
            case ActiveTool.FormAuthoring: _vm.RaisePropertyChanged(nameof(MainWindowViewModel.IsFormAuthoringMode)); break;
            case ActiveTool.Typewriter: _vm.RaisePropertyChanged(nameof(MainWindowViewModel.IsTypewriterMode)); break;
            case ActiveTool.PathAnnotation: _vm.RaisePropertyChanged(nameof(MainWindowViewModel.IsPathAnnotationMode)); break;
            case ActiveTool.StickyNote: _vm.RaisePropertyChanged(nameof(MainWindowViewModel.IsStickyNoteToolActive)); break;
            case ActiveTool.ShapeAnnotation: _vm.RaisePropertyChanged(nameof(MainWindowViewModel.IsShapeAnnotationMode)); break;
            case ActiveTool.Crop: _vm.RaisePropertyChanged(nameof(MainWindowViewModel.IsCropMode)); break;
            case ActiveTool.CopyArea: _vm.RaisePropertyChanged(nameof(MainWindowViewModel.IsCopyAreaMode)); break;
        }
    }
}
