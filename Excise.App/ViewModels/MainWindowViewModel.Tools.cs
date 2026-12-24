using Excise.Avalonia.Controls;
using Excise.Core.Encryption;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The one tool that owns the page's pointer gestures. Exactly one is active at a time, so entering
/// one leaves the previous one by construction (#2149). <see cref="None"/> is plain reading: a drag
/// scrolls the page and no click selects anything. An armed markup annotation is not a tool of its
/// own; it is <see cref="TextSelection"/> with a kind armed (<c>IsMarkupAnnotationMode</c>).
/// </summary>
internal enum ActiveTool
{
    None,
    TextSelection,
    Redaction,
    FormAuthoring,
    Typewriter,
    PathAnnotation,
    StickyNote,
    ShapeAnnotation,
    Crop,
    CopyArea,
}

internal partial class MainWindowViewModel : IAnnotationToolHost
{
    private ActiveTool _activeTool;

    /// <summary>The active tool. Set it through <see cref="SetActiveTool"/> or the <c>Is…Mode</c> properties.</summary>
    public ActiveTool ActiveTool => _activeTool;

    public InteractionMode InteractionMode => _activeTool switch
    {
        ActiveTool.Redaction => InteractionMode.Redaction,
        ActiveTool.TextSelection => InteractionMode.TextSelection,
        ActiveTool.FormAuthoring => InteractionMode.FormAuthoring,
        ActiveTool.Typewriter => InteractionMode.Typewriter,
        ActiveTool.PathAnnotation => InteractionMode.PathAnnotation,
        ActiveTool.StickyNote => InteractionMode.StickyNote,
        ActiveTool.ShapeAnnotation => InteractionMode.ShapeAnnotation,
        // #2327: the same gesture, a box with the rest of the page dimmed; only what is done with it differs.
        ActiveTool.Crop or ActiveTool.CopyArea => InteractionMode.Crop,
        _ => InteractionMode.None,
    };

    /// <summary>
    /// When true, dragging on the page draws a new AcroForm field rect of
    /// type <see cref="FormAuthoringFieldType"/>.
    /// </summary>
    public bool IsFormAuthoringMode
    {
        get => _activeTool == ActiveTool.FormAuthoring;
        set => SetTool(ActiveTool.FormAuthoring, value);
    }

    /// <summary>When true, a drag on the page marks the part to keep; the rest is cropped away (#2375).</summary>
    public bool IsCropMode => _activeTool == ActiveTool.Crop;

    /// <summary>When true, a drag on the page copies the area inside it as an image (#2327).</summary>
    public bool IsCopyAreaMode => _activeTool == ActiveTool.CopyArea;

    private void ToggleCopyAreaMode()
    {
        if (IsCopyAreaMode)
            SetTool(ActiveTool.CopyArea, on: false);
        else if (IsDocumentLoaded && PageImageCopy.EnsureAllowed())
            SetActiveTool(ActiveTool.CopyArea);
    }

    private void ToggleCropMode()
    {
        if (IsCropMode)
            SetTool(ActiveTool.Crop, on: false);
        else if (IsDocumentLoaded && PageCrop.EnsureAllowed())
            SetActiveTool(ActiveTool.Crop);
    }

    /// <summary>The Crop tool is put down once pages are cropped, and stays for another try after Cancel.</summary>
    internal async System.Threading.Tasks.Task OnCropRectDrawnAsync(
        Excise.Core.Primitives.PdfRectangle keep, int pageNumber)
    {
        if (IsCopyAreaMode)
        {
            SetTool(ActiveTool.CopyArea, on: false);
            await PageImageCopy.CopyAreaAsync(keep, pageNumber);
            return;
        }
        if (await PageCrop.CropAsync(keep, pageNumber))
            SetTool(ActiveTool.Crop, on: false);
    }

    /// <summary>
    /// The draw and edit tools: each works on one page at a time, so each forces single-page view
    /// on entry. Text selection is excluded (#815): it works in the continuous reading view.
    /// </summary>
    private static bool IsEditingTool(ActiveTool tool) => tool is not (ActiveTool.None or ActiveTool.TextSelection);

    /// <summary>The <c>Is…Mode</c> setters: <c>true</c> activates <paramref name="tool"/>; <c>false</c> deactivates it only if it is the active one.</summary>
    private void SetTool(ActiveTool tool, bool on)
    {
        if (on)
            SetActiveTool(tool);
        else if (_activeTool == tool)
            SetActiveTool(ActiveTool.None);
    }

    /// <summary>
    /// The only place a tool changes. Switching tools needs no cleanup of the old one by the new one:
    /// there is one value, so the old tool is simply no longer active.
    /// </summary>
    private void SetActiveTool(ActiveTool next)
    {
        // What the user was in the middle of ends with the tool that was doing it, and is kept: a
        // polyline not yet finished, and the click-to-place frame, which takes every click on the
        // page while it is open and so would go on stamping under the next tool.
        FinishDrawing();
        Placing.Finish();

        var previous = _activeTool;
        if (previous == next)
            return;

        _activeTool = next;

        // Markup is a kind armed on text selection; any other tool drops it.
        if (next != ActiveTool.TextSelection)
            AnnotationTools.DropMarkupArming();

        if (IsEditingTool(next))
            ViewMode = PdfViewMode.SinglePage;
        else if (IsEditingTool(previous))
            RestoreViewModeFromPreference();

        if (previous == ActiveTool.Typewriter)
            TypewriterStyle.ClearActiveTypewriterOperation(); // #781: hide the style inspector on exit

        RaiseToolChanged(previous);
        RaiseToolChanged(next);
        this.RaisePropertyChanged(nameof(ActiveTool));
        this.RaisePropertyChanged(nameof(InteractionMode));
        RefreshShownViewRotation(); // #2324
        this.RaisePropertyChanged(nameof(CurrentModeText));
        this.RaisePropertyChanged(nameof(ArmedAnnotationTool));
        this.RaisePropertyChanged(nameof(IsTypewriterStyleInspectorVisible));
        // The right sidebar's panel selector depends on redaction mode, and so does whether the
        // host shows at all (#1654).
        this.RaisePropertyChanged(nameof(ShowPendingRedactionsPanel));
        this.RaisePropertyChanged(nameof(ShowRightModePanel));
        this.RaisePropertyChanged(nameof(IsRightSidebarVisible));
        RaiseToolSelection(); // #1988
    }

    private void RaiseToolChanged(ActiveTool tool)
    {
        switch (tool)
        {
            case ActiveTool.TextSelection: this.RaisePropertyChanged(nameof(IsTextSelectionMode)); break;
            case ActiveTool.Redaction:
                this.RaisePropertyChanged(nameof(IsRedactionMode));
                this.RaisePropertyChanged(nameof(ShowsExtendedOptionalContent)); // #2088
                this.RaisePropertyChanged(nameof(ShowsDarkPages)); // #2316
                break;
            case ActiveTool.FormAuthoring: this.RaisePropertyChanged(nameof(IsFormAuthoringMode)); break;
            case ActiveTool.Typewriter: this.RaisePropertyChanged(nameof(IsTypewriterMode)); break;
            case ActiveTool.PathAnnotation: this.RaisePropertyChanged(nameof(IsPathAnnotationMode)); break;
            case ActiveTool.StickyNote: this.RaisePropertyChanged(nameof(IsStickyNoteToolActive)); break;
            case ActiveTool.ShapeAnnotation: this.RaisePropertyChanged(nameof(IsShapeAnnotationMode)); break;
            case ActiveTool.Crop: this.RaisePropertyChanged(nameof(IsCropMode)); break;
            case ActiveTool.CopyArea: this.RaisePropertyChanged(nameof(IsCopyAreaMode)); break;
        }
    }

    void IAnnotationToolHost.SetTool(ActiveTool tool, bool on) => SetTool(tool, on);

    void IAnnotationToolHost.SetActiveTool(ActiveTool tool) => SetActiveTool(tool);

    bool IAnnotationToolHost.EnsureDocumentPermission(DocumentAction action, string actionDescription) =>
        EnsureDocumentPermission(action, actionDescription);

    void IAnnotationToolHost.RaiseArmedToolChanged()
    {
        this.RaisePropertyChanged(nameof(CurrentModeText));
        this.RaisePropertyChanged(nameof(ArmedAnnotationTool));
        RaiseToolSelection(); // #1988: arming Highlight moves the selection off Select Text
    }
}
