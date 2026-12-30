using Excise.App.Services;
using System.Reactive;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Objects.Encryption;
using Excise.Objects.Primitives;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>Arming an annotation tool, and applying markup when a text selection finishes.</summary>
internal sealed class AnnotationGestureActions
{
    private readonly PageTextSelection _selection;
    private readonly PageTool _tool;
    private readonly AnnotationToolModes _annotationTools;
    private readonly AnnotationActions _annotations;
    private readonly StickyNoteActions _stickyNotes;
    private readonly PlacementActions _placing;
    private readonly TextCopyActions _textCopy;
    private readonly DocumentPermissionGate _permissions;

    internal AnnotationGestureActions(
        PageTextSelection selection,
        PageTool tool,
        AnnotationToolModes annotationTools,
        AnnotationActions annotations,
        StickyNoteActions stickyNotes,
        PlacementActions placing,
        TextCopyActions textCopy,
        DocumentPermissionGate permissions,
        ToastService toastService)
    {
        _selection = selection;
        _tool = tool;
        _annotationTools = annotationTools;
        _annotations = annotations;
        _stickyNotes = stickyNotes;
        _placing = placing;
        _textCopy = textCopy;
        _permissions = permissions;
        ToggleHighlightModeCommand = ReactiveCommand.CreateFromTask(() => ChooseMarkupToolAsync(MarkupAnnotationKind.Highlight));
        ToggleUnderlineModeCommand = ReactiveCommand.CreateFromTask(() => ChooseMarkupToolAsync(MarkupAnnotationKind.Underline));
        ToggleStrikeOutModeCommand = ReactiveCommand.CreateFromTask(() => ChooseMarkupToolAsync(MarkupAnnotationKind.StrikeOut));
        ToggleSquigglyModeCommand = ReactiveCommand.CreateFromTask(() => ChooseMarkupToolAsync(MarkupAnnotationKind.Squiggly));
        ToggleImageStampModeCommand = ReactiveCommand.CreateFromTask(ToggleImageStampModeAsync);
        AddStickyNoteAnnotationCommand = ReactiveCommand.CreateFromTask(() => AddStickyNoteAnnotationAsync());
        ToggleStickyNoteToolCommand = ReactiveCommand.CreateFromTask(ToggleStickyNoteToolAsync);
        TextSelectedCommand = ViewerEventCommand.CreateFromTask<TextSelectedEventArgs>(
            toastService, Strings.TextSelection, e => OnTextSelectedAsync(e.PageArea, e.LineRectangles, e.Text, e.Format));
        AnnotationPathDrawnCommand = ViewerEventCommand.CreateFromTask<AnnotationPathDrawnEventArgs>(
            toastService, Strings.AddingTheAnnotation, e => OnAnnotationPathDrawnAsync(e.Strokes, e.PageNumber));
        ShapeAnnotationRectDrawnCommand = ViewerEventCommand.CreateFromTask<ShapeAnnotationRectDrawnEventArgs>(
            toastService, Strings.AddingTheAnnotation, e => OnShapeAnnotationRectDrawnAsync(e.Rect, e.PageNumber));
    }

    /// <summary>
    /// Arms/disarms markup-annotation mode for the kind named in each
    /// property (#1792 follow-up) — select text while armed and the markup
    /// applies the instant the selection finishes, no separate "select then
    /// click Add" step. With text already selected it is marked up at once and
    /// nothing is armed (#2601). The direct Add*FromSelectionCommand above (apply to
    /// whatever's already selected) is unchanged and still available. See
    /// <see cref="IsMarkupAnnotationMode"/>.
    /// </summary>
    public ReactiveCommand<Unit, Unit> ToggleHighlightModeCommand { get; }

    public ReactiveCommand<Unit, Unit> ToggleUnderlineModeCommand { get; }

    public ReactiveCommand<Unit, Unit> ToggleStrikeOutModeCommand { get; }

    public ReactiveCommand<Unit, Unit> ToggleSquigglyModeCommand { get; }

    public ReactiveCommand<Unit, Unit> ToggleImageStampModeCommand { get; }

    public ReactiveCommand<Unit, Unit> AddStickyNoteAnnotationCommand { get; }

    /// <summary>
    /// Annotate ▸ Sticky Note and the toolbar's Note: with text selected, a note on the selection,
    /// as Add Note does; otherwise arms/disarms the click-to-place sticky-note tool (#1788, #2455).
    /// See <see cref="IsStickyNoteToolActive"/>.
    /// </summary>
    public ReactiveCommand<Unit, Unit> ToggleStickyNoteToolCommand { get; }

    public ReactiveCommand<TextSelectedEventArgs, Unit> TextSelectedCommand { get; }

    public ReactiveCommand<AnnotationPathDrawnEventArgs, Unit> AnnotationPathDrawnCommand { get; }

    public ReactiveCommand<ShapeAnnotationRectDrawnEventArgs, Unit> ShapeAnnotationRectDrawnCommand { get; }

    /// <summary>
    /// #2494: Image Stamp asks for the image first, so arming it says at once what a drag will
    /// place. Cancelling the picker leaves the tool unarmed; toggling an armed tool disarms it.
    /// </summary>
    internal async Task ToggleImageStampModeAsync()
    {
        var armed = _annotationTools.IsShapeAnnotationMode && _annotationTools.ShapeAnnotationKind == ShapeAnnotationKind.ImageStamp;
        if (!armed)
        {
            if (!_permissions.EnsureDocumentPermission(DocumentAction.Annotate, Strings.AddingAnImageStamp))
                return;
            if (!await _annotations.StageImageStampAsync())
                return;
        }
        _annotationTools.ToggleShapeMode(ShapeAnnotationKind.ImageStamp); // the mode text names the image
    }

    /// <summary>#2494: Escape puts down the armed annotation tool, as in other editors, and the Crop tool.</summary>
    internal void DisarmAnnotationTool()
    {
        // #2586: the click-to-place frame is on top of whatever tool is armed.
        if (_placing.Placement != null)
        {
            _placing.Escape();
            return;
        }
        _tool.Set(ActiveTool.Crop, on: false);
        _tool.Set(ActiveTool.CopyArea, on: false);
        if (_annotationTools.IsMarkupAnnotationMode)
            _annotationTools.IsMarkupAnnotationMode = false;
        else if (_annotationTools.IsShapeAnnotationMode)
            _annotationTools.IsShapeAnnotationMode = false;
        else if (_annotationTools.IsPathAnnotationMode)
            _annotationTools.IsPathAnnotationMode = false;
        else if (_annotationTools.IsStickyNoteToolActive)
            _annotationTools.IsStickyNoteToolActive = false;
    }

    /// <summary>
    /// A markup tool was chosen: with text already selected and no markup tool armed, mark that text
    /// up and leave no tool armed (#2601), as the sticky-note tool does; else the tool toggles.
    /// </summary>
    internal async Task ChooseMarkupToolAsync(MarkupAnnotationKind kind)
    {
        var applyNow = !_annotationTools.IsMarkupAnnotationMode && _selection.HasText;
        _annotationTools.ToggleMarkupMode(kind);
        if (!applyNow || !_annotationTools.IsMarkupAnnotationMode)
            return;

        // Armed for the moment it takes to apply: the menu item checks itself when clicked, and
        // disarming is what unchecks it.
        await HandleTextSelectionFinishedForMarkupAsync();
        _annotationTools.IsMarkupAnnotationMode = false;
    }

    /// <summary>
    /// The viewer finished a text selection: record its area, line rectangles and text, and
    /// apply an armed markup tool to it.
    /// </summary>
    internal async Task OnTextSelectedAsync(
        PdfPageRect? pageArea,
        IReadOnlyList<PdfRectangle> lineRectangles,
        string? text,
        Func<FormattedSelection>? format = null)
    {
        // The viewer binds the rect to its page and coordinate space. Rebuilding
        // it here as single-page DIPs at the default DPI on CurrentPage put every
        // continuous-view markup off by the zoom factor, and on the wrong page
        // when the selection was not on the viewport's current page (#1796).
        //
        // #1645: selecting text does NOT copy it. This used to call
        // SetSelectedTextAndCopyAsync, which put every selection on the OS
        // clipboard and into the in-app copy history — so an ordinary click, which is
        // a one-character selection, overwrote whatever the user had copied.
        // Worse for a redaction tool: it pushed fragments of the document onto
        // a clipboard every other app can read, with no action from the user.
        // The selection still powers highlight annotations and search; text
        // reaches the clipboard only from an explicit Copy.
        _selection.Set(pageArea, lineRectangles, text, format);

        // #2391: Linux PRIMARY, so a middle-click in another app pastes this selection.
        // The OS clipboard still waits for Copy (#1645).
        await _textCopy.PublishPrimarySelectionAsync();

        // #1792 follow-up: if a markup tool is armed, the selection finishing
        // (this handler firing at all IS that moment) applies it immediately —
        // no separate "select, then click Add" step.
        await HandleTextSelectionFinishedForMarkupAsync();
    }

    /// <summary>
    /// Called by <see cref="OnTextSelectedAsync"/>, right after it updates
    /// the text selection from a finished one —
    /// dispatches to whichever Add*FromSelection method
    /// <see cref="AnnotationToolModes.MarkupAnnotationKind"/> currently selects, if the mode is
    /// armed and the selection is non-empty. Mode stays armed afterward
    /// (matches ToggleShapeMode/TogglePathMode: mark several in a row
    /// without re-arming).
    /// </summary>
    internal async Task HandleTextSelectionFinishedForMarkupAsync()
    {
        if (!_annotationTools.IsMarkupAnnotationMode || string.IsNullOrEmpty(_selection.Text))
            return;

        switch (_annotationTools.MarkupAnnotationKind)
        {
            case MarkupAnnotationKind.Highlight:
                await _annotations.AddHighlightAnnotationFromSelectionAsync();
                break;
            case MarkupAnnotationKind.Underline:
                await _annotations.AddUnderlineAnnotationFromSelectionAsync();
                break;
            case MarkupAnnotationKind.StrikeOut:
                await _annotations.AddStrikeOutAnnotationFromSelectionAsync();
                break;
            case MarkupAnnotationKind.Squiggly:
                await _annotations.AddSquigglyAnnotationFromSelectionAsync();
                break;
        }
    }

    /// <summary>
    /// The viewer finished a free-form stroke (<see cref="AnnotationPathDrawnCommand"/>): it becomes the
    /// armed <see cref="AnnotationToolModes.PathAnnotationKind"/>.
    /// </summary>
    internal Task OnAnnotationPathDrawnAsync(IReadOnlyList<IReadOnlyList<(double X, double Y)>> strokes, int pageNumber) =>
        _annotations.OnAnnotationPathDrawnAsync(strokes, pageNumber, _annotationTools.PathAnnotationKind);

    /// <summary>
    /// The viewer finished a rectangle (<see cref="ShapeAnnotationRectDrawnCommand"/>): it becomes the armed
    /// <see cref="AnnotationToolModes.ShapeAnnotationKind"/> (with
    /// <see cref="AnnotationToolModes.StagedStampName"/> for a stamp).
    /// </summary>
    internal Task OnShapeAnnotationRectDrawnAsync(PdfRectangle rect, int pageNumber) =>
        _annotations.OnShapeAnnotationRectDrawnAsync(
            rect, pageNumber, _annotationTools.ShapeAnnotationKind, _annotationTools.StagedStampName);

    /// <summary>
    /// A note on the text selection when there is one and the tool is not already armed (the same card
    /// Add Note opens, #2455), else the tool toggles.
    /// </summary>
    internal Task ToggleStickyNoteToolAsync()
    {
        if (!_annotationTools.IsStickyNoteToolActive && _selection.HasText)
            return AddStickyNoteAnnotationAsync();
        _annotationTools.IsStickyNoteToolActive = !_annotationTools.IsStickyNoteToolActive;
        return Task.CompletedTask;
    }

    /// <summary>
    /// Add Note (#2455): opens an empty card beside the text selection, or near the top of the
    /// page shown, to type the note on the page. With <paramref name="contentsOverride"/> (the
    /// automation path) the note is added at once with that text.
    /// </summary>
    internal Task AddStickyNoteAnnotationAsync(string? contentsOverride = null)
    {
        if (contentsOverride != null)
            return _annotations.AddStickyNoteAnnotationAsync(contentsOverride);

        return _annotations.TryGetNewStickyNoteAnchor(out var pageNumber, out var pdfX, out var pdfY)
            ? _stickyNotes.PlaceStickyNoteAsync(pageNumber, pdfX, pdfY)
            : Task.CompletedTask;
    }
}
