using Microsoft.Extensions.Logging;
using ReactiveUI;
using System;
using System.Reactive;
using Excise.App.Models;
using Excise.Objects.Encryption;
using Excise.App.Services.Input;
using Excise.Avalonia.Controls;

namespace Excise.App.ViewModels;

internal partial class MainWindowViewModel
{
    internal WindowShortcutActions WindowShortcuts { get; private set; } = null!;
    internal WindowModeActions WindowMode { get; private set; } = null!;

    // Mode indicator for status bar.
    public string CurrentModeText => WindowMode.CurrentModeText;

    /// <summary>
    /// The status bar's mode word names the view mode, not a tool, so a click on it switches
    /// continuous scrolling.
    /// </summary>
    public bool IsViewModeShown => WindowMode.IsViewModeShown;

    /// <summary>Tooltip of the status bar's view-mode button.</summary>
    public string ViewModeToolTip => WindowMode.ViewModeToolTip;

    /// <summary>
    /// Key of the armed annotation tool ("Markup.Highlight", "Path.Line", "Shape.Square",
    /// "StickyNote"), or null. The toolbar row and the palette bind each tool button's
    /// <c>active</c> class to it (#1797).
    /// </summary>
    public string? ArmedAnnotationTool => WindowMode.ArmedAnnotationTool;

    public ReactiveCommand<Unit, Unit> ToggleFreehandModeCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ToggleLineModeCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ToggleArrowModeCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> TogglePolygonModeCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> TogglePolyLineModeCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> OpenFileCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> SaveFileCommand { get; private set; } = null!;
    // #2411: each page command acts on the pages selected in the thumbnails, or on the
    // current page when none are selected.

    public ReactiveCommand<Unit, Unit> ToggleRedactionModeCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ApplyRedactionCommand { get; private set; } = null!;
    public ReactiveCommand<Guid, Unit> RemovePendingRedactionCommand { get; private set; } = null!;

    /// <summary>Remove every mark made from one search (#2568).</summary>
    public ReactiveCommand<PendingRedactionGroup, Unit> RemovePendingRedactionGroupCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ClearAllRedactionsCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ApplyAllRedactionsCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ToggleFormAuthoringModeCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ToggleTypewriterModeCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> DiscardPendingTypewriterEditsCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> GoToNextPendingTypewriterEditCommand { get; private set; } = null!;
    public ReactiveCommand<string, Unit> SetTypewriterColorCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> AddHighlightAnnotationFromSelectionCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> AddUnderlineAnnotationFromSelectionCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> AddStrikeOutAnnotationFromSelectionCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> AddSquigglyAnnotationFromSelectionCommand { get; private set; } = null!;

    /// <summary>
    /// Arms/disarms markup-annotation mode for the kind named in each
    /// property (#1792 follow-up) — select text while armed and the markup
    /// applies the instant the selection finishes, no separate "select then
    /// click Add" step. With text already selected it is marked up at once and
    /// nothing is armed (#2601). The direct Add*FromSelectionCommand above (apply to
    /// whatever's already selected) is unchanged and still available. See
    /// <see cref="IsMarkupAnnotationMode"/>.
    /// </summary>
    public ReactiveCommand<Unit, Unit> ToggleHighlightModeCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ToggleUnderlineModeCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ToggleStrikeOutModeCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ToggleSquigglyModeCommand { get; private set; } = null!;

    public ReactiveCommand<Unit, Unit> AddSquareAnnotationFromDragCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> AddCircleAnnotationFromDragCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> AddFreeTextAnnotationFromDragCommand { get; private set; } = null!;
    public ReactiveCommand<string, Unit> AddStampAnnotationFromDragCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> AddImageStampAnnotationFromDragCommand { get; private set; } = null!;

    /// <summary>
    /// Arms/disarms shape-annotation mode (#1792) for the kind named in each
    /// property — a drag on the page directly places the annotation, the
    /// same one-gesture path <see cref="ToggleLineModeCommand"/> and its
    /// siblings already have. See <see cref="IsShapeAnnotationMode"/>.
    /// </summary>
    public ReactiveCommand<Unit, Unit> ToggleSquareModeCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ToggleCircleModeCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ToggleFreeTextModeCommand { get; private set; } = null!;

    /// <summary>As the others, but the parameter selects which of the 15 preset stamps.</summary>
    public ReactiveCommand<string, Unit> ToggleStampModeCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ToggleImageStampModeCommand { get; private set; } = null!;

    public ReactiveCommand<Unit, Unit> AddStickyNoteAnnotationCommand { get; private set; } = null!;

    /// <summary>
    /// Annotate ▸ Sticky Note and the toolbar's Note: with text selected, a note on the selection,
    /// as Add Note does; otherwise arms/disarms the click-to-place sticky-note tool (#1788, #2455).
    /// See <see cref="IsStickyNoteToolActive"/>.
    /// </summary>
    public ReactiveCommand<Unit, Unit> ToggleStickyNoteToolCommand { get; private set; } = null!;

    /// <summary>#1789 — View ▸ Annotation Toolbar (a second, optional toolbar row).</summary>
    public ReactiveCommand<Unit, Unit> ToggleAnnotationToolbarCommand { get; private set; } = null!;

    /// <summary>#2410 — View ▸ Toolbars ▸ Forms (Form Authoring and Auto-detect Fields).</summary>
    public ReactiveCommand<Unit, Unit> ToggleFormsToolbarCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ToggleRevealHiddenTextCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, int> AutoDetectFieldsCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> SaveFlattenedFormCopyCommand { get; private set; } = null!;

    /// <summary>#2032: add a row to a repeating section of the dynamic XFA form (the Form rows panel).</summary>
    public ReactiveCommand<Excise.App.Models.XfaRowSection, Unit> AddXfaRowCommand { get; private set; } = null!;

    /// <summary>#2032: remove one row of a repeating section of the dynamic XFA form.</summary>
    public ReactiveCommand<Excise.App.Models.XfaRow, Unit> RemoveXfaRowCommand { get; private set; } = null!;

    /// <summary>#2553: go to one row of a repeating section of the dynamic XFA form.</summary>
    public ReactiveCommand<Excise.App.Models.XfaRow, Unit> ShowXfaRowCommand { get; private set; } = null!;

    /// <summary>Mark the selected text as a pending redaction (the right-click menu's Redact, #1659).</summary>
    public ReactiveCommand<Unit, Unit> RedactSelectionCommand { get; private set; } = null!;

    /// <summary>Lock or unlock an annotation from its lock badge on the page (#2508).</summary>
    public ReactiveCommand<AnnotationLockToggleRequestedEventArgs, Unit> AnnotationLockToggleRequestedCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ZoomInCommand => Navigation.ZoomInCommand;
    public ReactiveCommand<Unit, Unit> ZoomOutCommand => Navigation.ZoomOutCommand;
    public ReactiveCommand<Unit, Unit> NextPageCommand => Navigation.NextPageCommand;
    public ReactiveCommand<Unit, Unit> PreviousPageCommand => Navigation.PreviousPageCommand;
    public ReactiveCommand<int, Unit> GoToPageCommand => Navigation.GoToPageCommand;
    public ReactiveCommand<Unit, Unit> ZoomActualSizeCommand => Navigation.ZoomActualSizeCommand;
    public ReactiveCommand<Unit, Unit> ZoomFitWidthCommand => Navigation.ZoomFitWidthCommand;
    public ReactiveCommand<Unit, Unit> ZoomFitPageCommand => Navigation.ZoomFitPageCommand;

    public ReactiveCommand<Unit, Unit> SaveAsCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> CloseDocumentCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ExitCommand { get; private set; } = null!;
    public ReactiveCommand<string, Unit> LoadRecentFileCommand { get; private set; } = null!;

    private void InitializeCommands()
    {
        _logger.LogDebug("Setting up ReactiveUI commands");

        InitializeFileAndPageCommands();
        InitializeRedactionCommands();
        InitializeEditingModeCommands();
        InitializeAnnotationCommands();
        InitializeViewAndNavigationCommands();
        InitializeDocumentUtilityCommands();
        InitializeViewerEventCommands();
    }

    // The viewer's events, bound in MainWindow.axaml rather than forwarded from code-behind
    // (#2431). Typewriter, form-field, sticky-note and internal-link events bind to the
    // commands of the feature that owns them (Typewriter, FormFields, StickyNotes, Navigation).
    public ReactiveCommand<RedactionDrawnEventArgs, Unit> RedactionDrawnCommand { get; private set; } = null!;
    public ReactiveCommand<TextSelectedEventArgs, Unit> TextSelectedCommand { get; private set; } = null!;
    public ReactiveCommand<AnnotationPathDrawnEventArgs, Unit> AnnotationPathDrawnCommand { get; private set; } = null!;
    public ReactiveCommand<ShapeAnnotationRectDrawnEventArgs, Unit> ShapeAnnotationRectDrawnCommand { get; private set; } = null!;
    public ReactiveCommand<CropRectDrawnEventArgs, Unit> CropRectDrawnCommand { get; private set; } = null!;

    private void InitializeViewerEventCommands()
    {
        RedactionDrawnCommand = ViewerEventCommand.Create<RedactionDrawnEventArgs>(e => OnRedactionAreaDrawn(e.PageArea));
        TextSelectedCommand = ViewerEventCommand.CreateFromTask<TextSelectedEventArgs>(
            _toastService, Strings.TextSelection, e => OnTextSelectedAsync(e.PageArea, e.LineRectangles, e.Text, e.Format));
        // Confirmation and navigation stay in OpenExternalLinkCommand (#625).
        AnnotationPathDrawnCommand = ViewerEventCommand.CreateFromTask<AnnotationPathDrawnEventArgs>(
            _toastService, Strings.AddingTheAnnotation, e => OnAnnotationPathDrawnAsync(e.Strokes, e.PageNumber));
        CropRectDrawnCommand = ViewerEventCommand.CreateFromTask<CropRectDrawnEventArgs>(
            _toastService, Strings.Cropping, e => AreaTools.OnCropRectDrawnAsync(e.Rect, e.PageNumber));
        ShapeAnnotationRectDrawnCommand = ViewerEventCommand.CreateFromTask<ShapeAnnotationRectDrawnEventArgs>(
            _toastService, Strings.AddingTheAnnotation, e => OnShapeAnnotationRectDrawnAsync(e.Rect, e.PageNumber));
    }

    private void InitializeFileAndPageCommands()
    {
        OpenFileCommand = ReactiveCommand.CreateFromTask(DocumentOpen.OpenFileAsync);
        SaveFileCommand = ReactiveCommand.CreateFromTask(async () => { await DocumentSave.SaveFileAsync(); });
    }

    private void InitializeRedactionCommands()
    {
        ToggleRedactionModeCommand = ReactiveCommand.Create(ToggleRedactionMode);
        ApplyRedactionCommand = ReactiveCommand.CreateFromTask(MarkCurrentRedactionAsync);
        RemovePendingRedactionCommand = ReactiveCommand.Create<Guid>(RemovePendingRedaction);
        RemovePendingRedactionGroupCommand = ReactiveCommand.Create<PendingRedactionGroup>(RemovePendingRedactionGroup);
        ClearAllRedactionsCommand = ReactiveCommand.Create(ClearAllRedactions);
        ApplyAllRedactionsCommand = ReactiveCommand.CreateFromTask(ApplyAllRedactionsAsync);

        ApplyRedactionCommand.ThrownExceptions.Subscribe(ex =>
            _logger.LogError(ex, "ApplyRedactionCommand threw exception"));
    }

    private void InitializeEditingModeCommands()
    {
        ToggleFormAuthoringModeCommand = ReactiveCommand.Create(() =>
        {
            // #642, #1829: creating or modifying form fields needs /P bits 4 and 6 (Table 22).
            // Block on entering the mode; leaving it is free.
            if (!IsFormAuthoringMode && !Permissions.EnsureDocumentPermission(DocumentAction.CreateFormField, Strings.FormAuthoring2))
            {
                return;
            }

            IsFormAuthoringMode = !IsFormAuthoringMode;
        });
        ToggleTypewriterModeCommand = ReactiveCommand.Create(ToggleTypewriterMode);
        // #934 D: drawing ink is annotating — /P bit 6, same gate the other
        // annotation commands use. Blocked on entering; leaving is free.
        ToggleFreehandModeCommand = ReactiveCommand.Create(() => TogglePathMode(PathAnnotationKind.Ink));
        ToggleLineModeCommand = ReactiveCommand.Create(() => TogglePathMode(PathAnnotationKind.Line));
        ToggleArrowModeCommand = ReactiveCommand.Create(() => TogglePathMode(PathAnnotationKind.Arrow));
        TogglePolygonModeCommand = ReactiveCommand.Create(() => TogglePathMode(PathAnnotationKind.Polygon));
        TogglePolyLineModeCommand = ReactiveCommand.Create(() => TogglePathMode(PathAnnotationKind.PolyLine));
        DiscardPendingTypewriterEditsCommand = ReactiveCommand.Create(DiscardPendingTypewriterEdits);
        GoToNextPendingTypewriterEditCommand = ReactiveCommand.Create(GoToNextPendingTypewriterEdit);
        SetTypewriterColorCommand = ReactiveCommand.Create<string>(hex => SetTypewriterColor(hex));
    }

    private void InitializeAnnotationCommands()
    {
        AddHighlightAnnotationFromSelectionCommand = ReactiveCommand.CreateFromTask(AddHighlightAnnotationFromSelectionAsync);
        // #912: three of the thirteen subtypes Core could author and the app
        // could not reach. Same selection gesture as Highlight above.
        AddUnderlineAnnotationFromSelectionCommand = ReactiveCommand.CreateFromTask(AddUnderlineAnnotationFromSelectionAsync);
        AddStrikeOutAnnotationFromSelectionCommand = ReactiveCommand.CreateFromTask(AddStrikeOutAnnotationFromSelectionAsync);
        AddSquigglyAnnotationFromSelectionCommand = ReactiveCommand.CreateFromTask(AddSquigglyAnnotationFromSelectionAsync);
        ToggleHighlightModeCommand = ReactiveCommand.CreateFromTask(() => ChooseMarkupToolAsync(MarkupAnnotationKind.Highlight));
        ToggleUnderlineModeCommand = ReactiveCommand.CreateFromTask(() => ChooseMarkupToolAsync(MarkupAnnotationKind.Underline));
        ToggleStrikeOutModeCommand = ReactiveCommand.CreateFromTask(() => ChooseMarkupToolAsync(MarkupAnnotationKind.StrikeOut));
        ToggleSquigglyModeCommand = ReactiveCommand.CreateFromTask(() => ChooseMarkupToolAsync(MarkupAnnotationKind.Squiggly));
        AddSquareAnnotationFromDragCommand = ReactiveCommand.CreateFromTask(AddSquareAnnotationFromDragAsync);
        AddCircleAnnotationFromDragCommand = ReactiveCommand.CreateFromTask(AddCircleAnnotationFromDragAsync);
        AddFreeTextAnnotationFromDragCommand = ReactiveCommand.CreateFromTask(AddFreeTextAnnotationFromDragAsync);
        AddStampAnnotationFromDragCommand = ReactiveCommand.CreateFromTask<string>(AddStampAnnotationFromDragAsync);
        AddImageStampAnnotationFromDragCommand = ReactiveCommand.CreateFromTask(() => AddImageStampAnnotationFromDragAsync(null));
        ToggleSquareModeCommand = ReactiveCommand.Create(() => ToggleShapeMode(ShapeAnnotationKind.Square));
        ToggleCircleModeCommand = ReactiveCommand.Create(() => ToggleShapeMode(ShapeAnnotationKind.Circle));
        ToggleFreeTextModeCommand = ReactiveCommand.Create(() => ToggleShapeMode(ShapeAnnotationKind.FreeText));
        ToggleStampModeCommand = ReactiveCommand.Create<string>(
            stampName => ToggleShapeMode(ShapeAnnotationKind.Stamp, stampName));
        ToggleImageStampModeCommand = ReactiveCommand.CreateFromTask(ToggleImageStampModeAsync);
        AddStickyNoteAnnotationCommand = ReactiveCommand.CreateFromTask(() => AddStickyNoteAnnotationAsync());
        ToggleStickyNoteToolCommand = ReactiveCommand.CreateFromTask(ToggleStickyNoteToolAsync);
    }

    private void InitializeViewAndNavigationCommands()
    {
        ToggleAnnotationToolbarCommand = ReactiveCommand.Create(ToggleAnnotationToolbar);
        ToggleFormsToolbarCommand = ReactiveCommand.Create(ToggleFormsToolbar);
        ToggleRevealHiddenTextCommand = ReactiveCommand.Create(() => { RevealHiddenText = !RevealHiddenText; });
        RedactSelectionCommand = ReactiveCommand.CreateFromTask(RedactSelectionAsync);
        AnnotationLockToggleRequestedCommand = ReactiveCommand.CreateFromTask<AnnotationLockToggleRequestedEventArgs>(
            e => Annotations.ToggleAnnotationLockAsync(e.PageNumber, e.Annotation));
    }

    private void InitializeDocumentUtilityCommands()
    {
        AutoDetectFieldsCommand = ReactiveCommand.CreateFromTask(AutoDetectAndApplyFormFieldsAsync);
        SaveFlattenedFormCopyCommand = ReactiveCommand.CreateFromTask(SaveFlattenedFormCopyAsync);
        AddXfaRowCommand = ReactiveCommand.CreateFromTask<Excise.App.Models.XfaRowSection>(section => FormFields.AddXfaRowAsync(section));
        RemoveXfaRowCommand = ReactiveCommand.CreateFromTask<Excise.App.Models.XfaRow>(row => FormFields.RemoveXfaRowAsync(row));
        ShowXfaRowCommand = ReactiveCommand.Create<Excise.App.Models.XfaRow>(row => FormFields.ShowXfaRow(row));

        SaveAsCommand = ReactiveCommand.CreateFromTask(DocumentSave.SaveAsAsync);
        // #1233: both of these destroy unsaved edits, so both are async now —
        // they have to await the unsaved-changes prompt before proceeding.
        CloseDocumentCommand = ReactiveCommand.CreateFromTask(DocumentClose.CloseDocumentAsync);
        ExitCommand = ReactiveCommand.CreateFromTask(DocumentClose.ExitAsync);
        LoadRecentFileCommand = ReactiveCommand.CreateFromTask<string>(DocumentOpen.LoadRecentFileAsync);
    }

    /// <summary>
    /// Runs the command a window shortcut stands for (#1962: which key is which shortcut, with
    /// its modifier precedence and editor guards, is <c>WindowShortcutResolver</c>'s). The window
    /// moves focus into the search box after <see cref="WindowShortcut.ToggleSearch"/>.
    /// </summary>
    internal void ExecuteWindowShortcut(WindowShortcut action) =>
        WindowShortcuts.Execute(action);
}
