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
    private readonly PageLayoutActions _pageLayout;

    internal WindowModeActions(
        PageTool tool,
        AnnotationToolModes annotationTools,
        PlacementActions placing,
        AnnotationActions annotations,
        PageLayoutActions pageLayout)
    {
        _tool = tool;
        _annotationTools = annotationTools;
        _placing = placing;
        _annotations = annotations;
        _pageLayout = pageLayout;
    }

    internal string CurrentModeText
    {
        get
        {
            if (_placing.Placement is { } placement) return placement.Instructions;
            if (_tool.Is(ActiveTool.Redaction)) return Strings.RedactionMode;
            if (_tool.Is(ActiveTool.Typewriter)) return Strings.AddTextMode;
            if (_annotationTools.IsStickyNoteToolActive) return Strings.NoteModeClickToPlaceA;
            if (_tool.Is(ActiveTool.FormAuthoring)) return Strings.FormModeDragToAddA;
            if (_tool.Is(ActiveTool.Crop)) return Strings.CropMode;
            if (_tool.Is(ActiveTool.CopyArea)) return Strings.CopyAreaMode;
            if (_annotationTools.IsShapeAnnotationMode)
            {
                return _annotationTools.ShapeAnnotationKind == ShapeAnnotationKind.ImageStamp && _annotations.StagedImageStampName is { } image
                    ? UiText.Format(Strings.ImageStampModeDragABox, image)
                    : Strings.ShapeMode;
            }
            if (_annotationTools.IsMarkupAnnotationMode)
            {
                var tool = _annotationTools.MarkupAnnotationKind == MarkupAnnotationKind.StrikeOut
                    ? Strings.Strikethrough
                    : _annotationTools.MarkupAnnotationKind.ToString();
                return UiText.Format(Strings.ModeSelectTextToMarkIt, tool);
            }
            if (_annotationTools.IsPathAnnotationMode)
            {
                return _annotationTools.PathAnnotationKind switch
                {
                    PathAnnotationKind.Line => Strings.LineMode,
                    PathAnnotationKind.Arrow => Strings.ArrowMode,
                    PathAnnotationKind.Polygon => Strings.PolygonMode,
                    PathAnnotationKind.PolyLine => Strings.PolylineMode,
                    _ => Strings.DrawMode,
                };
            }
            if (!_pageLayout.IsContinuousView) return Strings.SinglePage;
            return _pageLayout.IsTwoPageView ? Strings.TwoPages : Strings.Continuous;
        }
    }

    internal bool IsViewModeShown =>
        !(_placing.Placement != null || _tool.Is(ActiveTool.Redaction) || _tool.Is(ActiveTool.Typewriter) || _annotationTools.IsStickyNoteToolActive || _tool.Is(ActiveTool.FormAuthoring)
          || _tool.Is(ActiveTool.Crop) || _tool.Is(ActiveTool.CopyArea) || _annotationTools.IsShapeAnnotationMode || _annotationTools.IsMarkupAnnotationMode || _annotationTools.IsPathAnnotationMode);

    internal string ViewModeToolTip => _pageLayout.IsContinuousView
        ? Strings.ContinuousScrollingIsOnClickTo
        : Strings.OnePageAtATimeClick;

    internal string? ArmedAnnotationTool =>
        _placing.Placement is { Request.Repeats: true } ? "Shape.Stamp"
        : _annotationTools.IsStickyNoteToolActive ? "StickyNote"
        : _annotationTools.IsPathAnnotationMode ? $"Path.{_annotationTools.PathAnnotationKind}"
        : _annotationTools.IsShapeAnnotationMode ? $"Shape.{_annotationTools.ShapeAnnotationKind}"
        : _annotationTools.IsMarkupAnnotationMode ? $"Markup.{_annotationTools.MarkupAnnotationKind}"
        : null;
}
