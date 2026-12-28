using Excise.Avalonia.Controls;
using Excise.Core.Document;

namespace Excise.App.ViewModels;

/// <summary>The status bar's mode word, view-mode tooltip and armed-tool key.</summary>
internal sealed class WindowModeActions
{
    private readonly PageTool _tool;
    private readonly AnnotationToolModes _annotationTools;
    private readonly PlacementActions _placing;
    private readonly AnnotationActions _annotations;
    private readonly PageSpreadActions _pageLayout;
    private readonly DocumentViewportSession _viewport;

    internal WindowModeActions(
        PageTool tool,
        AnnotationToolModes annotationTools,
        PlacementActions placing,
        AnnotationActions annotations,
        PageSpreadActions pageLayout,
        DocumentViewportSession viewport)
    {
        _tool = tool;
        _annotationTools = annotationTools;
        _placing = placing;
        _annotations = annotations;
        _pageLayout = pageLayout;
        _viewport = viewport;
    }

    private bool IsContinuousView => _viewport.ViewMode == PdfViewMode.Continuous;

    internal string CurrentModeText
    {
        get
        {
            if (_placing.Placement is { } placement) return placement.Instructions;
            if (_tool.Is(ActiveTool.Redaction)) return "Redaction Mode";
            if (_tool.Is(ActiveTool.Typewriter)) return "✎ Add Text Mode";
            if (_annotationTools.IsStickyNoteToolActive) return "\U0001F4CC Note Mode — click to place a note";
            if (_tool.Is(ActiveTool.FormAuthoring)) return "Form Mode — drag to add a field";
            if (_tool.Is(ActiveTool.Crop)) return "Crop Mode";
            if (_tool.Is(ActiveTool.CopyArea)) return "Copy Area Mode";
            if (_annotationTools.IsShapeAnnotationMode)
            {
                return _annotationTools.ShapeAnnotationKind == ShapeAnnotationKind.ImageStamp && _annotations.StagedImageStampName is { } image
                    ? $"Image Stamp Mode — drag a box to place “{image}”, Esc to stop"
                    : "Shape Mode";
            }
            if (_annotationTools.IsMarkupAnnotationMode)
            {
                var tool = _annotationTools.MarkupAnnotationKind == MarkupAnnotationKind.StrikeOut
                    ? "Strikethrough"
                    : _annotationTools.MarkupAnnotationKind.ToString();
                return $"{tool} Mode — select text to mark it";
            }
            if (_annotationTools.IsPathAnnotationMode)
            {
                return _annotationTools.PathAnnotationKind switch
                {
                    PathAnnotationKind.Line => "╱ Line Mode",
                    PathAnnotationKind.Arrow => "➤ Arrow Mode",
                    PathAnnotationKind.Polygon => "⬠ Polygon Mode",
                    PathAnnotationKind.PolyLine => "⌇ Polyline Mode",
                    _ => "✒ Draw Mode",
                };
            }
            if (!IsContinuousView) return "Single Page";
            return _pageLayout.IsTwoPageView ? "Two Pages" : "Continuous";
        }
    }

    internal bool IsViewModeShown =>
        !(_placing.Placement != null || _tool.Is(ActiveTool.Redaction) || _tool.Is(ActiveTool.Typewriter) || _annotationTools.IsStickyNoteToolActive || _tool.Is(ActiveTool.FormAuthoring)
          || _tool.Is(ActiveTool.Crop) || _tool.Is(ActiveTool.CopyArea) || _annotationTools.IsShapeAnnotationMode || _annotationTools.IsMarkupAnnotationMode || _annotationTools.IsPathAnnotationMode);

    internal string ViewModeToolTip => IsContinuousView
        ? "Continuous scrolling is on. Click to show one page at a time (View > Page Layout > Continuous Scroll)."
        : "One page at a time. Click to scroll through all pages (View > Page Layout > Continuous Scroll).";

    internal string? ArmedAnnotationTool =>
        _placing.Placement is { Request.Repeats: true } ? "Shape.Stamp"
        : _annotationTools.IsStickyNoteToolActive ? "StickyNote"
        : _annotationTools.IsPathAnnotationMode ? $"Path.{_annotationTools.PathAnnotationKind}"
        : _annotationTools.IsShapeAnnotationMode ? $"Shape.{_annotationTools.ShapeAnnotationKind}"
        : _annotationTools.IsMarkupAnnotationMode ? $"Markup.{_annotationTools.MarkupAnnotationKind}"
        : null;
}
