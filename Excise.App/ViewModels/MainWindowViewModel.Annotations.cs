using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Core.Primitives;
using ReactiveUI;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Excise.Core.Encryption;

namespace Excise.App.ViewModels;

internal partial class MainWindowViewModel : IAnnotationHost, IAnnotationSelectionHost
{
    /// <inheritdoc cref="StickyNoteActions.DefaultStickyNoteCardWidth"/>
    internal const double DefaultStickyNoteCardWidth = StickyNoteActions.DefaultStickyNoteCardWidth;
    internal const double DefaultStickyNoteCardHeight = StickyNoteActions.DefaultStickyNoteCardHeight;

    public event EventHandler? AnnotationsChanged;

    // ── Annotation tools: AnnotationToolModes (#2150). These members forward to it under their
    //    original names, so XAML bindings, the macOS menu and tests are unchanged. ─────────────

    /// <summary>The armed annotation tools and the toolbar row and palette that offer them.</summary>
    internal AnnotationToolModes AnnotationTools { get; private set; }

    /// <inheritdoc cref="AnnotationToolModes.IsStickyNoteToolActive"/>
    public bool IsStickyNoteToolActive
    {
        get => AnnotationTools.IsStickyNoteToolActive;
        set => AnnotationTools.IsStickyNoteToolActive = value;
    }

    /// <inheritdoc cref="AnnotationToolModes.IsPathAnnotationMode"/>
    public bool IsPathAnnotationMode
    {
        get => AnnotationTools.IsPathAnnotationMode;
        set => AnnotationTools.IsPathAnnotationMode = value;
    }

    /// <inheritdoc cref="AnnotationToolModes.PathAnnotationKind"/>
    public PathAnnotationKind PathAnnotationKind
    {
        get => AnnotationTools.PathAnnotationKind;
        set => AnnotationTools.PathAnnotationKind = value;
    }

    /// <inheritdoc cref="AnnotationToolModes.PathCaptureKind"/>
    public PathCaptureKind PathCaptureKind => AnnotationTools.PathCaptureKind;

    private void TogglePathMode(PathAnnotationKind kind) => AnnotationTools.TogglePathMode(kind);

    /// <inheritdoc cref="AnnotationToolModes.IsShapeAnnotationMode"/>
    public bool IsShapeAnnotationMode
    {
        get => AnnotationTools.IsShapeAnnotationMode;
        set => AnnotationTools.IsShapeAnnotationMode = value;
    }

    /// <inheritdoc cref="AnnotationToolModes.ShapeAnnotationKind"/>
    public ShapeAnnotationKind ShapeAnnotationKind
    {
        get => AnnotationTools.ShapeAnnotationKind;
        set => AnnotationTools.ShapeAnnotationKind = value;
    }

    /// <inheritdoc cref="AnnotationToolModes.StagedStampName"/>
    public string? StagedStampName => AnnotationTools.StagedStampName;

    /// <summary>
    /// #2494: Image Stamp asks for the image first, so arming it says at once what a drag will
    /// place. Cancelling the picker leaves the tool unarmed; toggling an armed tool disarms it.
    /// </summary>
    private async Task ToggleImageStampModeAsync()
    {
        var armed = IsShapeAnnotationMode && ShapeAnnotationKind == ShapeAnnotationKind.ImageStamp;
        if (!armed)
        {
            if (!EnsureDocumentPermission(DocumentAction.Annotate, "Adding an image stamp"))
                return;
            if (!await Annotations.StageImageStampAsync())
                return;
        }
        ToggleShapeMode(ShapeAnnotationKind.ImageStamp);
        this.RaisePropertyChanged(nameof(CurrentModeText));
    }

    /// <summary>#2494: Escape puts down the armed annotation tool, as in other editors, and the Crop tool.</summary>
    internal void DisarmAnnotationTool()
    {
        // #2586: the click-to-place frame is on top of whatever tool is armed.
        if (Placement != null)
        {
            Placing.Escape();
            return;
        }
        SetTool(ActiveTool.Crop, on: false);
        SetTool(ActiveTool.CopyArea, on: false);
        if (IsMarkupAnnotationMode)
            IsMarkupAnnotationMode = false;
        else if (IsShapeAnnotationMode)
            IsShapeAnnotationMode = false;
        else if (IsPathAnnotationMode)
            IsPathAnnotationMode = false;
        else if (IsStickyNoteToolActive)
            IsStickyNoteToolActive = false;
    }

    private void ToggleShapeMode(ShapeAnnotationKind kind, string? stampName = null) =>
        AnnotationTools.ToggleShapeMode(kind, stampName);

    /// <inheritdoc cref="AnnotationToolModes.IsMarkupAnnotationMode"/>
    public bool IsMarkupAnnotationMode
    {
        get => AnnotationTools.IsMarkupAnnotationMode;
        set => AnnotationTools.IsMarkupAnnotationMode = value;
    }

    /// <inheritdoc cref="AnnotationToolModes.MarkupAnnotationKind"/>
    public MarkupAnnotationKind MarkupAnnotationKind
    {
        get => AnnotationTools.MarkupAnnotationKind;
        set => AnnotationTools.MarkupAnnotationKind = value;
    }

    /// <summary>
    /// A markup tool was chosen: with text already selected and no markup tool armed, mark that text
    /// up and leave no tool armed (#2601), as the sticky-note tool does; else the tool toggles.
    /// </summary>
    private async Task ChooseMarkupToolAsync(MarkupAnnotationKind kind)
    {
        var applyNow = !IsMarkupAnnotationMode && HasTextSelection;
        AnnotationTools.ToggleMarkupMode(kind);
        if (!applyNow || !IsMarkupAnnotationMode)
            return;

        // Armed for the moment it takes to apply: the menu item checks itself when clicked, and
        // disarming is what unchecks it.
        await HandleTextSelectionFinishedForMarkupAsync();
        IsMarkupAnnotationMode = false;
    }

    /// <inheritdoc cref="AnnotationToolModes.IsAnnotationToolbarVisible"/>
    public bool IsAnnotationToolbarVisible
    {
        get => AnnotationTools.IsAnnotationToolbarVisible;
        set => AnnotationTools.IsAnnotationToolbarVisible = value;
    }

    /// <inheritdoc cref="AnnotationToolModes.ToggleAnnotationToolbar"/>
    public void ToggleAnnotationToolbar() => AnnotationTools.ToggleAnnotationToolbar();

    /// <inheritdoc cref="AnnotationToolModes.ApplyAnnotationToolbarPreference"/>
    internal void ApplyAnnotationToolbarPreference(bool visible) =>
        AnnotationTools.ApplyAnnotationToolbarPreference(visible);

    private bool _isFormsToolbarVisible;

    /// <summary>
    /// View ▸ Toolbars ▸ Forms (#2410): a toolbar row with Form Authoring and Auto-detect Fields,
    /// which left the main toolbar. Off by default; persisted in <c>window.json</c>.
    /// </summary>
    public bool IsFormsToolbarVisible
    {
        get => _isFormsToolbarVisible;
        set => this.RaiseAndSetIfChanged(ref _isFormsToolbarVisible, value);
    }

    /// <summary>View ▸ Toolbars ▸ Forms.</summary>
    public void ToggleFormsToolbar() => IsFormsToolbarVisible = !IsFormsToolbarVisible;


    /// <summary>Re-raises the annotation tools' property changes under the same names.</summary>
    private void OnAnnotationToolsPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        => this.RaisePropertyChanged(e.PropertyName);

    // ── Adding and deleting annotations: AnnotationActions (#2150). These members forward to it
    //    under their original names, so XAML bindings, the macOS menu and tests are unchanged. ──

    /// <summary>Markup, shapes, stamps, paths, the modal sticky note, and deleting an annotation.</summary>
    internal AnnotationActions Annotations { get; private set; }

    /// <inheritdoc cref="AnnotationActions.AddHighlightAnnotationFromSelectionAsync"/>
    public Task AddHighlightAnnotationFromSelectionAsync() => Annotations.AddHighlightAnnotationFromSelectionAsync();

    /// <inheritdoc cref="AnnotationActions.AddUnderlineAnnotationFromSelectionAsync"/>
    public Task AddUnderlineAnnotationFromSelectionAsync() => Annotations.AddUnderlineAnnotationFromSelectionAsync();

    /// <inheritdoc cref="AnnotationActions.AddStrikeOutAnnotationFromSelectionAsync"/>
    public Task AddStrikeOutAnnotationFromSelectionAsync() => Annotations.AddStrikeOutAnnotationFromSelectionAsync();

    /// <inheritdoc cref="AnnotationActions.AddSquigglyAnnotationFromSelectionAsync"/>
    public Task AddSquigglyAnnotationFromSelectionAsync() => Annotations.AddSquigglyAnnotationFromSelectionAsync();

    /// <inheritdoc cref="AnnotationActions.AddSquareAnnotationFromDragAsync"/>
    public Task AddSquareAnnotationFromDragAsync() => Annotations.AddSquareAnnotationFromDragAsync();

    /// <inheritdoc cref="AnnotationActions.AddCircleAnnotationFromDragAsync"/>
    public Task AddCircleAnnotationFromDragAsync() => Annotations.AddCircleAnnotationFromDragAsync();

    /// <inheritdoc cref="AnnotationActions.AddFreeTextAnnotationFromDragAsync"/>
    public Task AddFreeTextAnnotationFromDragAsync(string? contentsOverride = null) =>
        Annotations.AddFreeTextAnnotationFromDragAsync(contentsOverride);

    /// <inheritdoc cref="AnnotationActions.AddStampAnnotationFromDragAsync"/>
    public Task AddStampAnnotationFromDragAsync(string stampName) => Annotations.AddStampAnnotationFromDragAsync(stampName);

    /// <inheritdoc cref="AnnotationActions.AddImageStampAnnotationFromDragAsync"/>
    public Task AddImageStampAnnotationFromDragAsync(string? imagePathOverride = null) =>
        Annotations.AddImageStampAnnotationFromDragAsync(imagePathOverride);

    /// <inheritdoc cref="AnnotationActions.SetImageStampPathProviderForTests"/>
    internal void SetImageStampPathProviderForTests(Func<Task<string?>>? provider) =>
        Annotations.SetImageStampPathProviderForTests(provider);

    /// <summary>
    /// <see cref="ToggleStickyNoteToolCommand"/>: a note on the text selection when there is one
    /// and the tool is not already armed (the same card Add Note opens, #2455), else the tool
    /// toggles.
    /// </summary>
    internal Task ToggleStickyNoteToolAsync()
    {
        if (!IsStickyNoteToolActive && HasTextSelection)
            return AddStickyNoteAnnotationAsync();
        IsStickyNoteToolActive = !IsStickyNoteToolActive;
        return Task.CompletedTask;
    }

    /// <summary>
    /// Add Note (#2455): opens an empty card beside the text selection, or near the top of the
    /// page shown, to type the note on the page. With <paramref name="contentsOverride"/> (the
    /// automation path) the note is added at once with that text.
    /// </summary>
    public Task AddStickyNoteAnnotationAsync(string? contentsOverride = null)
    {
        if (contentsOverride != null)
            return Annotations.AddStickyNoteAnnotationAsync(contentsOverride);

        return Annotations.TryGetNewStickyNoteAnchor(out var pageNumber, out var pdfX, out var pdfY)
            ? StickyNotes.PlaceStickyNoteAsync(pageNumber, pdfX, pdfY)
            : Task.CompletedTask;
    }

    /// <inheritdoc cref="AnnotationActions.FreeTextEditor"/>
    public FreeTextEditorViewModel? FreeTextEditor => Annotations.FreeTextEditor;

    /// <inheritdoc cref="AnnotationActions.CommitOpenFreeTextEditorAsync"/>
    public Task CommitOpenFreeTextEditorAsync() => Annotations.CommitOpenFreeTextEditorAsync();

    /// <summary>
    /// Finish whatever is being typed on the page — a text box or a note card — so it is in the
    /// document before something that would otherwise lose it (#2455).
    /// </summary>
    internal async Task CommitOpenOnPageEditorsAsync()
    {
        await Annotations.CommitOpenFreeTextEditorAsync();
        Placing.Finish();
        await StickyNotes.CommitOpenStickyNotePopupAsync();
    }

    /// <summary>
    /// Raised when text being typed in a form field must be stored now (#2284); the window hands
    /// it to its viewer, which owns the field inputs.
    /// </summary>
    internal event EventHandler? CommitFormFieldTypingRequested;

    /// <summary>
    /// Raised when a polygon or polyline still being clicked out must be kept now; the window hands
    /// it to its viewer, which owns the points. The argument is the fewest points the armed kind needs.
    /// </summary>
    internal event EventHandler<int>? FinishDrawingRequested;

    /// <summary>Keep the polygon or polyline being clicked out on the page, if there is one.</summary>
    public void FinishDrawing()
    {
        if (IsPathAnnotationMode)
            FinishDrawingRequested?.Invoke(this, PathAnnotationKind == PathAnnotationKind.Polygon ? 3 : 2);
    }

    /// <summary>
    /// Put whatever is being typed on the page (a form field, a text box or a note) into the
    /// document and its unsaved-changes count (#2284). Synchronous, for the checks that decide
    /// whether to ask before closing and where a save writes: both read the count first, so text
    /// still being typed was missing from the question, or lost without one.
    /// </summary>
    internal void FinishTypingOnPage()
    {
        CommitFormFieldTypingRequested?.Invoke(this, EventArgs.Empty);
        FinishDrawing();
        Annotations.FlushOpenFreeTextEditor();
        Placing.Finish();
        StickyNotes.FlushOpenStickyNotePopupBeforeSave();
    }

    /// <summary>Re-raises the annotation commands' property changes (the text box being typed) under the same names.</summary>
    private void OnAnnotationsPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        => this.RaisePropertyChanged(e.PropertyName);

    /// <inheritdoc cref="AnnotationActions.StandardStampNames"/>
    public static IReadOnlyList<string> StandardStampNames => AnnotationActions.StandardStampNames;

    /// <summary>
    /// The viewer finished a free-form stroke (<see cref="AnnotationPathDrawnCommand"/>): it becomes the
    /// armed <see cref="PathAnnotationKind"/>.
    /// </summary>
    public Task OnAnnotationPathDrawnAsync(
        IReadOnlyList<IReadOnlyList<(double X, double Y)>> strokes, int pageNumber) =>
        Annotations.OnAnnotationPathDrawnAsync(strokes, pageNumber, PathAnnotationKind);

    /// <summary>
    /// The viewer finished a rectangle (<see cref="ShapeAnnotationRectDrawnCommand"/>): it
    /// becomes the armed <see cref="ShapeAnnotationKind"/> (with <see cref="StagedStampName"/>
    /// for a stamp).
    /// </summary>
    public Task OnShapeAnnotationRectDrawnAsync(PdfRectangle rect, int pageNumber) =>
        Annotations.OnShapeAnnotationRectDrawnAsync(rect, pageNumber, ShapeAnnotationKind, StagedStampName);

    /// <inheritdoc cref="AnnotationActions.StageShapeAnnotationRectForTests"/>
    internal void StageShapeAnnotationRectForTests(PdfPageRect viewerArea) =>
        Annotations.StageShapeAnnotationRectForTests(viewerArea);

    /// <inheritdoc cref="AnnotationActions.DeleteAnnotationAsync"/>
    public Task DeleteAnnotationAsync(int pageNumber, PdfAnnotation annotation) =>
        Annotations.DeleteAnnotationAsync(pageNumber, annotation);

    /// <summary>
    /// One more annotation edit: count it, tell the Save button and status bar, raise
    /// <see cref="AnnotationsChanged"/> and redraw the viewer.
    /// </summary>
    /// <remarks>
    /// #1794: unlike the old ~17pt icon (whose look never depended on
    /// /Contents or /Rect), the post-it card renders the note's text and
    /// is sized/positioned FROM /Rect — so a sticky-note text edit or a move
    /// changes what's on screen, and needs the same re-render request a
    /// freshly-placed note sends. That redraw drops the viewer's highlight of the
    /// selected text, so the selection goes too: a markup tool chosen next must not
    /// act on text that no longer looks selected (#2601).
    /// </remarks>
    private void MarkAnnotationEdited()
    {
        ClearCurrentTextSelection();
        FileState.AnnotationEditsCount++;
        this.RaisePropertyChanged(nameof(SaveButtonText));
        this.RaisePropertyChanged(nameof(StatusBarText));
        RaiseAnnotationsChanged();
        RequestViewerRenderRefresh();
        RefreshAnnotationInventory(); // #2372: the Comments pane lists it
    }

    internal void RaiseAnnotationsChanged() => AnnotationsChanged?.Invoke(this, EventArgs.Empty);

    internal void ClearCurrentTextSelection()
    {
        CurrentTextSelectionPageArea = null;
        SelectedText = string.Empty;
    }

    // ── Sticky notes edited in place: StickyNoteActions (#2150). These members forward to it
    //    under their original names, so XAML bindings and tests are unchanged. ──────────────

    /// <summary>Click-to-place, click-to-reopen, the open card, moving it, and their undo.</summary>
    public StickyNoteActions StickyNotes { get; private set; }

    /// <inheritdoc cref="StickyNoteActions.StickyNotePopup"/>
    public StickyNotePopupViewModel? StickyNotePopup => StickyNotes.StickyNotePopup;

    /// <inheritdoc cref="StickyNoteActions.PlaceStickyNoteAsync"/>
    public Task PlaceStickyNoteAsync(int pageNumber, double pdfX, double pdfY) =>
        StickyNotes.PlaceStickyNoteAsync(pageNumber, pdfX, pdfY);

    /// <inheritdoc cref="StickyNoteActions.ReopenStickyNote"/>
    public void ReopenStickyNote(int pageNumber, PdfRectangle rect) => StickyNotes.ReopenStickyNote(pageNumber, rect);

    /// <inheritdoc cref="StickyNoteActions.OpenOnHover"/>
    public bool OpenNotesOnHover
    {
        get => StickyNotes.OpenOnHover;
        set => StickyNotes.OpenOnHover = value;
    }

    /// <inheritdoc cref="StickyNoteActions.MoveStickyNoteAsync"/>
    public Task MoveStickyNoteAsync(int pageNumber, PdfRectangle iconRect, PdfRectangle newIconRect, PdfRectangle newPopupRect) =>
        StickyNotes.MoveStickyNoteAsync(pageNumber, iconRect, newIconRect, newPopupRect);

    /// <inheritdoc cref="StickyNoteActions.CommitOpenStickyNotePopup"/>
    public void CommitOpenStickyNotePopup() => StickyNotes.CommitOpenStickyNotePopup();


    /// <summary>Re-raises the sticky notes' property changes under the same names.</summary>
    private void OnStickyNotesPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        => this.RaisePropertyChanged(e.PropertyName);

    bool IAnnotationHost.EnsureDocumentPermission(DocumentAction action, string actionDescription) =>
        EnsureDocumentPermission(action, actionDescription);

    void IAnnotationHost.MarkAnnotationEdited() => MarkAnnotationEdited();

    void IAnnotationHost.RecordAnnotationAdd(string description, int pageNumber, PdfAnnotation added, Func<PdfAnnotation> reAdd) =>
        RecordAnnotationAdd(description, pageNumber, added, reAdd);

    void IAnnotationHost.AdjustAnnotationBookkeeping(int delta) => AdjustAnnotationBookkeeping(delta);

    Task IAnnotationHost.RefreshAfterDocumentMutationAsync() => RefreshAfterDocumentMutationAsync();

    void IAnnotationHost.RefreshAnnotationInventory() => RefreshAnnotationInventory();

    void IAnnotationHost.DisarmStickyNoteTool() => IsStickyNoteToolActive = false;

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
        CurrentTextSelectionPageArea = pageArea;
        // #2009: after the area, which resets them; markup writes one quad per line.
        CurrentTextSelectionLineRectangles = lineRectangles;
        _selectionSpansPages = pageArea is null; // #2618; empty text below still means no selection
        // #1645: selecting text does NOT copy it. This used to call
        // SetSelectedTextAndCopyAsync, which put every selection on the OS
        // clipboard and into the in-app copy history — so an ordinary click, which is
        // a one-character selection, overwrote whatever the user had copied.
        // Worse for a redaction tool: it pushed fragments of the document onto
        // a clipboard every other app can read, with no action from the user.
        // The selection still powers highlight annotations and search; text
        // reaches the clipboard only from an explicit Copy.
        SelectedText = string.IsNullOrEmpty(text) ? string.Empty : text;
        _formatSelection = format; // #2621: after the text, which resets it

        // #2391: Linux PRIMARY, so a middle-click in another app pastes this selection.
        // The OS clipboard still waits for Copy (#1645).
        await TextCopy.PublishPrimarySelectionAsync();

        // #1792 follow-up: if a markup tool is armed, the selection finishing
        // (this handler firing at all IS that moment) applies it immediately —
        // no separate "select, then click Add" step.
        await HandleTextSelectionFinishedForMarkupAsync();
    }

    /// <summary>
    /// Called by <see cref="OnTextSelectedAsync"/>, right after it updates
    /// SelectedText/CurrentTextSelectionPageArea from a finished selection —
    /// dispatches to whichever Add*FromSelection method
    /// <see cref="MarkupAnnotationKind"/> currently selects, if the mode is
    /// armed and the selection is non-empty. Mode stays armed afterward
    /// (matches ToggleShapeMode/TogglePathMode: mark several in a row
    /// without re-arming).
    /// </summary>
    public async Task HandleTextSelectionFinishedForMarkupAsync()
    {
        if (!AnnotationTools.IsMarkupAnnotationMode || string.IsNullOrEmpty(SelectedText))
            return;

        switch (AnnotationTools.MarkupAnnotationKind)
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

    // ── The annotation selected on the page (#2643, #2752) ─────────────────

    /// <summary>The selected annotation, moving it, and cut, copy and paste.</summary>
    public AnnotationSelectionActions AnnotationSelection { get; private set; }

    /// <summary>
    /// Whether Cut and Copy mean the selected annotation: from its right-click menu always, else unless
    /// the keyboard is in a text box.
    /// </summary>
    internal bool ActsOnSelectedAnnotation =>
        AnnotationSelection.Selected != null && (ContextMenuPageNumber > 0 || !CanCutFocusedText);

    /// <summary>Whether Edit > Cut has something to act on: a focused text box or a selected annotation.</summary>
    public bool CanCut => CanCutFocusedText || AnnotationSelection.Selected != null;

    /// <summary>Whether Edit > Paste has somewhere to put something: a focused text box or a page.</summary>
    public bool CanPaste => CanPasteFocusedText || IsDocumentLoaded;

    /// <summary>Whether the right-clicked annotation is the selected one, so the menu offers Cut and Copy for it.</summary>
    public bool ContextMenuAnnotationIsSelected =>
        ContextMenuAnnotation is { } clicked && ReferenceEquals(clicked.RawDictionary, AnnotationSelection.Selected?.Annotation.RawDictionary);

    private void RaiseAnnotationSelection()
    {
        this.RaisePropertyChanged(nameof(CanCut));
        this.RaisePropertyChanged(nameof(CanCopyText));
        this.RaisePropertyChanged(nameof(ContextMenuAnnotationIsSelected));
    }

    /// <summary>Where the context menu was opened, in PDF points. Bound one-way-to-source from the viewer.</summary>
    public global::Avalonia.Point? ContextMenuPagePoint { get; set; }

    /// <summary>Raised to scroll the page so an area of it shows; the window hands it to its viewer.</summary>
    internal event EventHandler<PdfPageRect>? PageAreaRevealRequested;

    int IAnnotationSelectionHost.CommandTargetPageIndex => CommandTargetPageIndex;

    bool IAnnotationSelectionHost.CanCopyContent => Permissions.CanCopyContent;

    Task IAnnotationSelectionHost.CommitOpenOnPageEditorsAsync() => CommitOpenOnPageEditorsAsync();

    void IAnnotationSelectionHost.RevealOnPage(PdfPageRect area) => PageAreaRevealRequested?.Invoke(this, area);

    // ── Right-click on an annotation (#1815) ────────────────────────────────

    /// <summary>Reopen the right-clicked sticky note's card for editing.</summary>
    private void EditContextStickyNote()
    {
        var note = ContextMenuAnnotation;
        var page = ContextMenuPageNumber;
        if (note?.Subtype != PdfAnnotationSubtype.Text || page < 1)
            return;

        ReopenStickyNote(page, note.Rect);
    }

    private Task ToggleContextAnnotationLockAsync()
    {
        var annotation = ContextMenuAnnotation;
        var page = ContextMenuPageNumber;
        return annotation == null || page < 1 ? Task.CompletedTask : Annotations.ToggleAnnotationLockAsync(page, annotation);
    }

    private Task DeleteContextAnnotationAsync()
    {
        var annotation = ContextMenuAnnotation;
        var page = ContextMenuPageNumber;
        return annotation == null || page < 1 ? Task.CompletedTask : DeleteAnnotationAsync(page, annotation);
    }
}
