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
    internal ToolSwitchActions ToolSwitch { get; private set; } = null!;

    internal ActiveTool _activeTool;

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

    private void ToggleCopyAreaMode() => ToolSwitch.ToggleCopyAreaMode();

    private void ToggleCropMode() => ToolSwitch.ToggleCropMode();

    /// <summary>The Crop tool is put down once pages are cropped, and stays for another try after Cancel.</summary>
    internal System.Threading.Tasks.Task OnCropRectDrawnAsync(
        Excise.Core.Primitives.PdfRectangle keep, int pageNumber) =>
        ToolSwitch.OnCropRectDrawnAsync(keep, pageNumber);

    /// <summary>
    /// The draw and edit tools: each works on one page at a time, so each forces single-page view
    /// on entry. Text selection is excluded (#815): it works in the continuous reading view.
    /// </summary>
    internal static bool IsEditingTool(ActiveTool tool) => tool is not (ActiveTool.None or ActiveTool.TextSelection);

    /// <summary>The <c>Is…Mode</c> setters: <c>true</c> activates <paramref name="tool"/>; <c>false</c> deactivates it only if it is the active one.</summary>
    internal void SetTool(ActiveTool tool, bool on) => ToolSwitch.SetTool(tool, on);

    /// <summary>
    /// The only place a tool changes. Switching tools needs no cleanup of the old one by the new one:
    /// there is one value, so the old tool is simply no longer active.
    /// </summary>
    internal void SetActiveTool(ActiveTool next) => ToolSwitch.SetActiveTool(next);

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
