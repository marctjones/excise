using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// #1988: the toolbar's Tools group (Select Text, Type, Highlight, Note, Redact) and the
/// context strip under the toolbar. The group is radio-like: at most one of its
/// <c>Is…ToolSelected</c> properties is true, derived from the one <see cref="ActiveTool"/>
/// value (#2149); with no tool active none is. The filled, outlined, announced "selected" state binds to it.
/// </summary>
internal partial class MainWindowViewModel
{
    /// <summary>
    /// Select is the resting tool: with no other tool active a press on text selects it
    /// (#2320), so Select Text shows as selected then too, not only in the explicit
    /// drag-anywhere mode. Highlight arms text selection as its gesture, so Select Text is
    /// selected only while no markup kind is armed; otherwise two buttons in the group would
    /// show as selected at once. With no document open the group is disabled and none is.
    /// </summary>
    public bool IsSelectTextToolSelected =>
        IsDocumentLoaded && Placing.Placement is not { Request.Repeats: true } && ActiveTool is (ActiveTool.None or ActiveTool.TextSelection) && !AnnotationTools.IsMarkupAnnotationMode;

    /// <summary>The Highlight tool: highlight markup armed on text selection.</summary>
    public bool IsHighlightToolSelected =>
        ActiveTool == ActiveTool.TextSelection && AnnotationTools.IsMarkupAnnotationMode
        && AnnotationTools.MarkupAnnotationKind == MarkupAnnotationKind.Highlight;

    /// <summary>
    /// The strip under the toolbar shows only while a tool with settings or actions of its
    /// own is active: Type (text style), Redact (Apply the selection), Form (the
    /// next field's type), Crop and Copy Area (what to drag). Nothing in the main row moves when it appears.
    /// </summary>
    public bool IsToolContextStripVisible =>
        ActiveTool is ActiveTool.Typewriter or ActiveTool.Redaction or ActiveTool.FormAuthoring or ActiveTool.Crop
            or ActiveTool.CopyArea
        || IsPathDrawnByClicks;

    /// <summary>A polygon or polyline is drawn click by click, and nothing else on the page says how it ends.</summary>
    private bool IsPathDrawnByClicks =>
        AnnotationTools.IsPathAnnotationMode && AnnotationTools.PathAnnotationKind is (PathAnnotationKind.Polygon or PathAnnotationKind.PolyLine);

    /// <summary>What the active tool does, at the start of the context strip.</summary>
    public string ToolContextHint => ActiveTool switch
    {
        ActiveTool.Typewriter => Strings.AddTextClickThePageTo,
        ActiveTool.Redaction => Strings.RedactDragOverAnAreaTo,
        ActiveTool.FormAuthoring => Strings.FormDragOnThePageTo,
        ActiveTool.Crop => Strings.CropDragOverThePartOf,
        ActiveTool.PathAnnotation when IsPathDrawnByClicks => AnnotationTools.PathAnnotationKind == PathAnnotationKind.Polygon
            ? Strings.PolygonClickEachCornerDoubleClick
            : Strings.PolylineClickEachPointDoubleClick,
        ActiveTool.CopyArea => Strings.CopyAreaDragOverThePart,
        _ => string.Empty,
    };

    internal void RaiseToolSelection()
    {
        this.RaisePropertyChanged(nameof(IsSelectTextToolSelected));
        this.RaisePropertyChanged(nameof(IsHighlightToolSelected));
        this.RaisePropertyChanged(nameof(IsToolContextStripVisible));
        this.RaisePropertyChanged(nameof(ToolContextHint));
    }
}
