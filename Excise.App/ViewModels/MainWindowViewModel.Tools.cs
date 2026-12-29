using System;
using System.Threading.Tasks;
using Excise.Avalonia.Controls;
using Excise.Core.Encryption;
using Excise.Core.Primitives;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The active tool. It lives on <see cref="ViewModels.PageTool"/>; here is what the window does when it
/// changes, and the <c>Is…Mode</c> names bindings and tests use.
/// </summary>
internal partial class MainWindowViewModel : IAnnotationToolHost
{
    internal PageTool PageTool { get; } = new();

    internal AreaToolActions AreaTools { get; private set; } = null!;

    /// <summary>The active tool. Set it through <see cref="PageTool"/> or the <c>Is…Mode</c> properties.</summary>
    public ActiveTool ActiveTool => PageTool.Active;

    public InteractionMode InteractionMode => PageTool.InteractionMode;

    /// <summary>
    /// When true, dragging on the page draws a new AcroForm field rect of
    /// type <see cref="FormAuthoringFieldType"/>.
    /// </summary>
    public bool IsFormAuthoringMode
    {
        get => PageTool.Is(ActiveTool.FormAuthoring);
        set => PageTool.Set(ActiveTool.FormAuthoring, value);
    }

    /// <summary>When true, a drag on the page marks the part to keep; the rest is cropped away (#2375).</summary>
    public bool IsCropMode => PageTool.Is(ActiveTool.Crop);

    /// <summary>When true, a drag on the page copies the area inside it as an image (#2327).</summary>
    public bool IsCopyAreaMode => PageTool.Is(ActiveTool.CopyArea);

    private void ToggleCopyAreaMode() => AreaTools.ToggleCopyAreaMode();

    private void ToggleCropMode() => AreaTools.ToggleCropMode();

    /// <inheritdoc cref="AreaToolActions.OnCropRectDrawnAsync"/>
    internal Task OnCropRectDrawnAsync(PdfRectangle keep, int pageNumber) => AreaTools.OnCropRectDrawnAsync(keep, pageNumber);

    private void OnToolChoosing(object? sender, EventArgs e)
    {
        // What the user was in the middle of ends with the tool that was doing it, and is kept: a
        // polyline not yet finished, and the click-to-place frame, which takes every click on the
        // page while it is open and so would go on stamping under the next tool.
        FinishDrawing();
        Placing.Finish();
    }

    private void OnToolChanged(object? sender, ActiveTool previous)
    {
        var next = PageTool.Active;

        // Markup is a kind armed on text selection; any other tool drops it.
        if (next != ActiveTool.TextSelection)
            AnnotationTools.DropMarkupArming();

        if (PageTool.NeedsSinglePage(next))
            ViewMode = PdfViewMode.SinglePage;
        else if (PageTool.NeedsSinglePage(previous))
            PageLayout.RestoreViewModeFromPreference();

        if (previous == ActiveTool.Typewriter)
            TypewriterStyle.ClearActiveTypewriterOperation(); // #781: hide the style inspector on exit

        RaiseToolMode(previous);
        RaiseToolMode(next);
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

    private void RaiseToolMode(ActiveTool tool)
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

    bool IAnnotationToolHost.EnsureDocumentPermission(DocumentAction action, string actionDescription) =>
        EnsureDocumentPermission(action, actionDescription);

    void IAnnotationToolHost.RaiseArmedToolChanged()
    {
        this.RaisePropertyChanged(nameof(CurrentModeText));
        this.RaisePropertyChanged(nameof(ArmedAnnotationTool));
        RaiseToolSelection(); // #1988: arming Highlight moves the selection off Select Text
    }
}
