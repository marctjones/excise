using Microsoft.Extensions.Logging;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using ReactiveUI;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using Excise.Core.Security;

namespace Excise.App.ViewModels;

internal partial class MainWindowViewModel : IFormFieldHost
{
    public InteractionMode InteractionMode => _activeTool switch
    {
        ActiveTool.Redaction => InteractionMode.Redaction,
        ActiveTool.TextSelection => InteractionMode.TextSelection,
        ActiveTool.FormAuthoring => InteractionMode.FormAuthoring,
        ActiveTool.Typewriter => InteractionMode.Typewriter,
        ActiveTool.PathAnnotation => InteractionMode.PathAnnotation,
        ActiveTool.StickyNote => InteractionMode.StickyNote,
        ActiveTool.ShapeAnnotation => InteractionMode.ShapeAnnotation,
        _ => InteractionMode.None,
    };

    /// <summary>
    /// When true, clicking the page places a sticky note at that exact point
    /// and opens its popup for typing (#1788) — the click-to-place path
    /// alongside <see cref="AddStickyNoteAnnotationCommand"/>'s existing
    /// modal-prompt flow, which this does not replace. Mutually exclusive
    /// with the other editing modes, same as <see cref="IsPathAnnotationMode"/>.
    /// </summary>
    public bool IsStickyNoteToolActive
    {
        get => _activeTool == ActiveTool.StickyNote;
        set
        {
            // #642: placing a sticky note is annotating — /P bit 6.
            if (value && _activeTool != ActiveTool.StickyNote &&
                !EnsureDocumentPermission(DocumentAction.Annotate, "Adding a sticky note"))
            {
                return;
            }

            SetTool(ActiveTool.StickyNote, value);
        }
    }

    /// <summary>
    /// When true, dragging on the page draws a path that becomes an annotation
    /// — which annotation is <see cref="PathAnnotationKind"/> (#934 D, E).
    /// Mutually exclusive with the other editing modes, exactly as they are
    /// with each other — two drawing modes live at once would make the drag
    /// gesture ambiguous.
    /// </summary>
    public bool IsPathAnnotationMode
    {
        get => _activeTool == ActiveTool.PathAnnotation;
        set => SetTool(ActiveTool.PathAnnotation, value);
    }

    private PathAnnotationKind _pathAnnotationKind = PathAnnotationKind.Ink;

    /// <summary>
    /// Which annotation a drawn path becomes. Selecting the kind is what the
    /// menu items do; the capture, the coordinate conversion and the event are
    /// shared between them (#934).
    /// </summary>
    public PathAnnotationKind PathAnnotationKind
    {
        get => _pathAnnotationKind;
        set
        {
            this.RaiseAndSetIfChanged(ref _pathAnnotationKind, value);
            this.RaisePropertyChanged(nameof(PathCaptureKind));
            this.RaisePropertyChanged(nameof(CurrentModeText));
            this.RaisePropertyChanged(nameof(ArmedAnnotationTool));
        }
    }

    /// <summary>
    /// The gesture the viewer should capture for the selected kind. Ink wants
    /// every sample; a Line wants only where the drag began and ended.
    /// </summary>
    public PathCaptureKind PathCaptureKind => PathAnnotationKind switch
    {
        PathAnnotationKind.Ink => PathCaptureKind.Freehand,
        PathAnnotationKind.Polygon or PathAnnotationKind.PolyLine => PathCaptureKind.Vertices,
        _ => PathCaptureKind.Segment,
    };

    /// <summary>
    /// Enter path-annotation mode with <paramref name="kind"/> selected, or
    /// leave it if that kind is already active.
    ///
    /// Switching KIND while the mode is on selects the new kind rather than
    /// switching the mode off — otherwise picking Arrow while Line is active
    /// would silently drop the user out of drawing entirely.
    /// </summary>
    private void TogglePathMode(PathAnnotationKind kind)
    {
        // #642: drawing an annotation is annotating — /P bit 6. Gate on
        // entering; leaving is free.
        if ((!IsPathAnnotationMode || PathAnnotationKind != kind) &&
            !EnsureDocumentPermission(DocumentAction.Annotate, "Drawing annotations"))
        {
            return;
        }

        if (IsPathAnnotationMode && PathAnnotationKind == kind)
        {
            IsPathAnnotationMode = false;
            return;
        }

        PathAnnotationKind = kind;
        IsPathAnnotationMode = true;
    }

    /// <summary>
    /// When true, dragging a rectangle on the page becomes an annotation —
    /// which one is <see cref="ShapeAnnotationKind"/> (#1792 follow-up: gives
    /// Square/Circle/FreeText/Stamp/ImageStamp the same direct one-drag-
    /// places-it path <see cref="IsPathAnnotationMode"/> already has, instead
    /// of borrowing <see cref="IsRedactionMode"/>'s drag gesture). Mutually
    /// exclusive with the other editing modes, same as the others.
    /// </summary>
    public bool IsShapeAnnotationMode
    {
        get => _activeTool == ActiveTool.ShapeAnnotation;
        set => SetTool(ActiveTool.ShapeAnnotation, value);
    }

    private ShapeAnnotationKind _shapeAnnotationKind = ShapeAnnotationKind.Square;

    /// <summary>
    /// Which annotation a dragged rect becomes. Selecting the kind is what
    /// the menu/toolbar/palette items do; the capture, the coordinate
    /// conversion and the event are shared between them.
    /// </summary>
    public ShapeAnnotationKind ShapeAnnotationKind
    {
        get => _shapeAnnotationKind;
        set
        {
            this.RaiseAndSetIfChanged(ref _shapeAnnotationKind, value);
            this.RaisePropertyChanged(nameof(CurrentModeText));
            this.RaisePropertyChanged(nameof(ArmedAnnotationTool));
        }
    }

    private string? _stagedStampName;

    /// <summary>
    /// The stamp name to use when the next drawn rect becomes a Stamp
    /// (<see cref="ShapeAnnotationKind.Stamp"/>) — set by
    /// <see cref="ToggleStampMode"/>, one of the 15 preset names
    /// <c>AddStampAnnotationFromDragCommand</c> already accepts.
    /// </summary>
    public string? StagedStampName
    {
        get => _stagedStampName;
        private set => this.RaiseAndSetIfChanged(ref _stagedStampName, value);
    }

    /// <summary>
    /// Enter shape-annotation mode with <paramref name="kind"/> selected, or
    /// leave it if that (kind, stamp name) pair is already active — same
    /// re-selection-not-exit rule as <see cref="TogglePathMode"/>, so picking
    /// Circle while Square is active selects Circle rather than leaving the
    /// mode. <paramref name="stampName"/> is only meaningful for
    /// <see cref="ShapeAnnotationKind.Stamp"/>.
    /// </summary>
    private void ToggleShapeMode(ShapeAnnotationKind kind, string? stampName = null)
    {
        // #642: drawing an annotation is annotating — /P bit 6. Gate on
        // entering; leaving is free.
        var alreadyActive = IsShapeAnnotationMode && ShapeAnnotationKind == kind &&
            (kind != ShapeAnnotationKind.Stamp || StagedStampName == stampName);

        if (!alreadyActive && !EnsureDocumentPermission(DocumentAction.Annotate, "Drawing annotations"))
        {
            return;
        }

        if (alreadyActive)
        {
            IsShapeAnnotationMode = false;
            return;
        }

        ShapeAnnotationKind = kind;
        StagedStampName = kind == ShapeAnnotationKind.Stamp ? stampName : null;
        IsShapeAnnotationMode = true;
    }

    private bool _isMarkupAnnotationMode;   // a modifier of ActiveTool.TextSelection, not a tool

    /// <summary>
    /// When true, finishing an ordinary text selection (the ONLY gesture
    /// <see cref="InteractionMode.TextSelection"/> ever had) also applies
    /// <see cref="MarkupAnnotationKind"/> to it immediately — arm the tool
    /// first, drag over the text, release, done — instead of selecting text
    /// then separately clicking Add*FromSelection. That older direct-apply
    /// path (<see cref="AddHighlightAnnotationFromSelectionCommand"/> etc.)
    /// is unchanged and still available.
    ///
    /// Deliberately does NOT introduce its own InteractionMode: the gesture
    /// IS plain text selection, unchanged, so arming this just sets
    /// <see cref="IsTextSelectionMode"/> and lets <see cref="MainWindow.OnTextSelected"/>
    /// notice a kind is armed once the selection finishes.
    /// </summary>
    public bool IsMarkupAnnotationMode
    {
        get => _isMarkupAnnotationMode;
        set
        {
            if (_isMarkupAnnotationMode == value)
                return;

            // Markup is the plain text-selection gesture with a kind armed, so
            // arming it first makes text selection the active tool. Switching
            // tools away from text selection disarms it (SetActiveTool).
            if (value)
                SetActiveTool(ActiveTool.TextSelection);

            this.RaiseAndSetIfChanged(ref _isMarkupAnnotationMode, value);
            this.RaisePropertyChanged(nameof(CurrentModeText));
            this.RaisePropertyChanged(nameof(ArmedAnnotationTool));
        }
    }

    private MarkupAnnotationKind _markupAnnotationKind = MarkupAnnotationKind.Highlight;

    /// <summary>
    /// Which markup a finished selection becomes. Selecting the kind is what
    /// the menu/toolbar/palette items do; the selection gesture itself is
    /// shared between them.
    /// </summary>
    public MarkupAnnotationKind MarkupAnnotationKind
    {
        get => _markupAnnotationKind;
        set
        {
            this.RaiseAndSetIfChanged(ref _markupAnnotationKind, value);
            this.RaisePropertyChanged(nameof(CurrentModeText));
            this.RaisePropertyChanged(nameof(ArmedAnnotationTool));
        }
    }

    /// <summary>
    /// Enter markup-annotation mode with <paramref name="kind"/> selected, or
    /// leave it if that kind is already active — same re-selection-not-exit
    /// rule as <see cref="ToggleShapeMode"/>.
    /// </summary>
    private void ToggleMarkupMode(MarkupAnnotationKind kind)
    {
        // #642: applying markup is annotating — /P bit 6. Gate on entering;
        // leaving is free.
        var alreadyActive = IsMarkupAnnotationMode && MarkupAnnotationKind == kind;

        if (!alreadyActive && !EnsureDocumentPermission(DocumentAction.Annotate, "Marking up text"))
        {
            return;
        }

        if (alreadyActive)
        {
            IsMarkupAnnotationMode = false;
            return;
        }

        MarkupAnnotationKind = kind;
        IsMarkupAnnotationMode = true;
    }

    /// <summary>
    /// Called by MainWindow's OnTextSelected, right after it updates
    /// SelectedText/CurrentTextSelectionPageArea from a finished selection —
    /// dispatches to whichever Add*FromSelection method
    /// <see cref="MarkupAnnotationKind"/> currently selects, if the mode is
    /// armed and the selection is non-empty. Mode stays armed afterward
    /// (matches ToggleShapeMode/TogglePathMode: mark several in a row
    /// without re-arming).
    /// </summary>
    public async Task HandleTextSelectionFinishedForMarkupAsync()
    {
        if (!IsMarkupAnnotationMode || string.IsNullOrEmpty(SelectedText))
            return;

        switch (MarkupAnnotationKind)
        {
            case MarkupAnnotationKind.Highlight:
                await AddHighlightAnnotationFromSelectionAsync();
                break;
            case MarkupAnnotationKind.Underline:
                await AddUnderlineAnnotationFromSelectionAsync();
                break;
            case MarkupAnnotationKind.StrikeOut:
                await AddStrikeOutAnnotationFromSelectionAsync();
                break;
            case MarkupAnnotationKind.Squiggly:
                await AddSquigglyAnnotationFromSelectionAsync();
                break;
        }
    }

    /// <summary>
    /// When true, dragging on the page draws a new AcroForm field rect of
    /// type <see cref="FormAuthoringFieldType"/>.
    /// </summary>
    public bool IsFormAuthoringMode
    {
        get => _activeTool == ActiveTool.FormAuthoring;
        set => SetTool(ActiveTool.FormAuthoring, value);
    }

    // ── AcroForm fields: FormFieldActions (#2150). These members forward to it under their
    //    original names, so XAML bindings and tests are unchanged. ─────────────────────────

    /// <summary>Form fields: overlay, fill gate, authoring, auto-detect, flattened copy.</summary>
    internal FormFieldActions FormFields { get; }

    /// <inheritdoc cref="FormFieldActions.FormAuthoringFieldType"/>
    public PdfFieldType FormAuthoringFieldType
    {
        get => FormFields.FormAuthoringFieldType;
        set => FormFields.FormAuthoringFieldType = value;
    }

    /// <inheritdoc cref="FormFieldActions.CurrentPageFormFields"/>
    public IReadOnlyList<PdfField> CurrentPageFormFields => FormFields.CurrentPageFormFields;

    /// <inheritdoc cref="FormFieldActions.FormFieldsForPage"/>
    public Func<int, IReadOnlyList<PdfField>> FormFieldsForPage => FormFields.FormFieldsForPage;

    /// <inheritdoc cref="FormFieldActions.FormFieldEditGate"/>
    public Func<bool> FormFieldEditGate => FormFields.FormFieldEditGate;

    /// <inheritdoc cref="FormFieldActions.OverlayFields"/>
    internal static IReadOnlyList<PdfField> OverlayFields(PdfPage page) => FormFieldActions.OverlayFields(page);

    /// <inheritdoc cref="FormFieldActions.OnFormFieldEdited"/>
    public void OnFormFieldEdited(PdfField field, string? newValue, string? oldValue) =>
        FormFields.OnFormFieldEdited(field, newValue, oldValue);

    /// <inheritdoc cref="FormFieldActions.OnFormFieldRectDrawn"/>
    public void OnFormFieldRectDrawn(PdfRectangle rect, int pageNumber) =>
        FormFields.OnFormFieldRectDrawn(rect, pageNumber);

    /// <inheritdoc cref="FormFieldActions.AutoDetectAndApplyFormFields"/>
    public int AutoDetectAndApplyFormFields() => FormFields.AutoDetectAndApplyFormFields();

    /// <inheritdoc cref="FormFieldActions.OnFormFieldEditRejected"/>
    public void OnFormFieldEditRejected(string fieldName, string message) =>
        FormFields.OnFormFieldEditRejected(fieldName, message);

    private Task SaveFlattenedFormCopyAsync() => FormFields.SaveFlattenedFormCopyAsync();

    /// <inheritdoc cref="FormFieldActions.SaveFlattenedFormCopyAsAsync"/>
    public Task SaveFlattenedFormCopyAsAsync(string filePath) => FormFields.SaveFlattenedFormCopyAsAsync(filePath);

    /// <inheritdoc cref="FormFieldActions.SuggestFlattenedFormFilename"/>
    internal static string SuggestFlattenedFormFilename(string currentFilePath) =>
        FormFieldActions.SuggestFlattenedFormFilename(currentFilePath);

    /// <inheritdoc cref="FormFieldActions.SuggestedStartDirectoryOf"/>
    internal static string? SuggestedStartDirectoryOf(string currentFilePath) =>
        FormFieldActions.SuggestedStartDirectoryOf(currentFilePath);

    string IFormFieldHost.CurrentFilePath => _currentFilePath;

    bool IFormFieldHost.EnsureDocumentPermission(DocumentAction action, string actionDescription) =>
        EnsureDocumentPermission(action, actionDescription);

    void IFormFieldHost.RaiseDirtyStateChanged()
    {
        this.RaisePropertyChanged(nameof(SaveButtonText));
        this.RaisePropertyChanged(nameof(StatusBarText));
    }

    Task IFormFieldHost.RefreshKeepingReadingPositionAsync()
    {
        RequestPreserveReadingPosition();
        return RefreshAfterDocumentMutationAsync();
    }

    void IFormFieldHost.ApplyPendingTypewriterText(PdfDocument copy) => ApplyPendingTypewriterText(copy);

    Task IFormFieldHost.ReopenSavedCopyAsync(string filePath)
    {
        ClearPendingTypewriterText();
        FileState.MarkSaved();
        return LoadDocumentAsync(filePath);
    }

    void IFormFieldHost.ReportCertificationRemovals(IReadOnlyList<string>? removals) =>
        ReportCertificationRemovals(removals);

    /// <summary>Re-raises the form fields' property changes under the same names.</summary>
    private void OnFormFieldsPropertyChanged(object? sender, PropertyChangedEventArgs e)
        => this.RaisePropertyChanged(e.PropertyName);
}
