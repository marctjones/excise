using Excise.Core.Document;

namespace Excise.App.ViewModels;

/// <summary>The status bar's mode word, view-mode tooltip and armed-tool key.</summary>
internal sealed class WindowModeActions
{
    private readonly MainWindowViewModel _vm;

    internal WindowModeActions(MainWindowViewModel vm) => _vm = vm;

    internal string CurrentModeText
    {
        get
        {
            if (_vm.Placement is { } placement) return placement.Instructions;
            if (_vm.IsRedactionMode) return "Redaction Mode";
            if (_vm.IsTypewriterMode) return "✎ Add Text Mode";
            if (_vm.IsStickyNoteToolActive) return "\U0001F4CC Note Mode — click to place a note";
            if (_vm.IsFormAuthoringMode) return "Form Mode — drag to add a field";
            if (_vm.IsCropMode) return "Crop Mode";
            if (_vm.IsCopyAreaMode) return "Copy Area Mode";
            if (_vm.IsShapeAnnotationMode)
            {
                return _vm.ShapeAnnotationKind == ShapeAnnotationKind.ImageStamp && _vm.Annotations.StagedImageStampName is { } image
                    ? $"Image Stamp Mode — drag a box to place “{image}”, Esc to stop"
                    : "Shape Mode";
            }
            if (_vm.IsMarkupAnnotationMode)
            {
                var tool = _vm.AnnotationTools.MarkupAnnotationKind == MarkupAnnotationKind.StrikeOut
                    ? "Strikethrough"
                    : _vm.AnnotationTools.MarkupAnnotationKind.ToString();
                return $"{tool} Mode — select text to mark it";
            }
            if (_vm.IsPathAnnotationMode)
            {
                return _vm.PathAnnotationKind switch
                {
                    PathAnnotationKind.Line => "╱ Line Mode",
                    PathAnnotationKind.Arrow => "➤ Arrow Mode",
                    PathAnnotationKind.Polygon => "⬠ Polygon Mode",
                    PathAnnotationKind.PolyLine => "⌇ Polyline Mode",
                    _ => "✒ Draw Mode",
                };
            }
            if (!_vm.IsContinuousView) return "Single Page";
            return _vm.IsTwoPageView ? "Two Pages" : "Continuous";
        }
    }

    internal bool IsViewModeShown =>
        !(_vm.Placement != null || _vm.IsRedactionMode || _vm.IsTypewriterMode || _vm.IsStickyNoteToolActive || _vm.IsFormAuthoringMode
          || _vm.IsCropMode || _vm.IsCopyAreaMode || _vm.IsShapeAnnotationMode || _vm.IsMarkupAnnotationMode || _vm.IsPathAnnotationMode);

    internal string ViewModeToolTip => _vm.IsContinuousView
        ? "Continuous scrolling is on. Click to show one page at a time (View > Page Layout > Continuous Scroll)."
        : "One page at a time. Click to scroll through all pages (View > Page Layout > Continuous Scroll).";

    internal string? ArmedAnnotationTool =>
        _vm.Placement is { Request.Repeats: true } ? "Shape.Stamp"
        : _vm.IsStickyNoteToolActive ? "StickyNote"
        : _vm.IsPathAnnotationMode ? $"Path.{_vm.PathAnnotationKind}"
        : _vm.IsShapeAnnotationMode ? $"Shape.{_vm.ShapeAnnotationKind}"
        : _vm.IsMarkupAnnotationMode ? $"Markup.{_vm.MarkupAnnotationKind}"
        : null;
}
