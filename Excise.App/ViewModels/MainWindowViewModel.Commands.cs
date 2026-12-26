using Microsoft.Extensions.Logging;
using ReactiveUI;
using System;
using System.Reactive;
using Excise.App.Models;
using Excise.Core.Encryption;
using Excise.App.Services.Input;
using Excise.Avalonia.Controls;

namespace Excise.App.ViewModels;

internal partial class MainWindowViewModel
{
    // Mode indicator for status bar.
    public string CurrentModeText
    {
        get
        {
            if (Placement is { } placement) return placement.Instructions; // #2586
            // #1989: the mode word names the active tool as the toolbar does ("Add Text",
            // "Note"). Redaction says "Redaction Mode", as the Redaction menu does (#2463).
            if (IsRedactionMode) return "Redaction Mode";
            if (IsTypewriterMode) return "✎ Add Text Mode";
            if (IsStickyNoteToolActive) return "\U0001F4CC Note Mode — click to place a note";
            if (IsFormAuthoringMode) return "Form Mode — drag to add a field";
            if (IsCropMode) return "Crop Mode";
            if (IsCopyAreaMode) return "Copy Area Mode";
            if (IsShapeAnnotationMode)
            {
                // #2494: say what the drag will place, and how to stop.
                return ShapeAnnotationKind == ShapeAnnotationKind.ImageStamp && Annotations.StagedImageStampName is { } image
                    ? $"Image Stamp Mode — drag a box to place “{image}”, Esc to stop"
                    : "Shape Mode";
            }
            if (IsMarkupAnnotationMode)
            {
                // #2463: the tool's name as the menus give it, not the PDF subtype.
                var tool = AnnotationTools.MarkupAnnotationKind == MarkupAnnotationKind.StrikeOut
                    ? "Strikethrough"
                    : AnnotationTools.MarkupAnnotationKind.ToString();
                return $"{tool} Mode — select text to mark it";
            }
            if (IsPathAnnotationMode)
            {
                return PathAnnotationKind switch
                {
                    PathAnnotationKind.Line => "╱ Line Mode",
                    PathAnnotationKind.Arrow => "➤ Arrow Mode",
                    PathAnnotationKind.Polygon => "⬠ Polygon Mode",
                    PathAnnotationKind.PolyLine => "⌇ Polyline Mode",
                    _ => "✒ Draw Mode",
                };
            }
            // #831: text selection is the resting default, not a special mode, so
            // it is no longer announced here; the view mode is. It names the mode, and
            // clicking it switches continuous scrolling, as View > Page Layout > Continuous Scroll does.
            if (!IsContinuousView) return "Single Page";
            return IsTwoPageView ? "Two Pages" : "Continuous";
        }
    }

    /// <summary>
    /// The status bar's mode word names the view mode, not a tool, so a click on it switches
    /// continuous scrolling.
    /// </summary>
    public bool IsViewModeShown =>
        !(Placement != null || IsRedactionMode || IsTypewriterMode || IsStickyNoteToolActive || IsFormAuthoringMode
          || IsCropMode || IsCopyAreaMode || IsShapeAnnotationMode || IsMarkupAnnotationMode || IsPathAnnotationMode);

    /// <summary>Tooltip of the status bar's view-mode button.</summary>
    public string ViewModeToolTip => IsContinuousView
        ? "Continuous scrolling is on. Click to show one page at a time (View > Page Layout > Continuous Scroll)."
        : "One page at a time. Click to scroll through all pages (View > Page Layout > Continuous Scroll).";

    /// <summary>
    /// Key of the armed annotation tool ("Markup.Highlight", "Path.Line", "Shape.Square",
    /// "StickyNote"), or null. The toolbar row and the palette bind each tool button's
    /// <c>active</c> class to it (#1797).
    /// </summary>
    public string? ArmedAnnotationTool =>
        Placement is { Request.Repeats: true } ? "Shape.Stamp" // check marks and dates, from the Stamp button
        : IsStickyNoteToolActive ? "StickyNote"
        : IsPathAnnotationMode ? $"Path.{PathAnnotationKind}"
        : IsShapeAnnotationMode ? $"Shape.{ShapeAnnotationKind}"
        : IsMarkupAnnotationMode ? $"Markup.{MarkupAnnotationKind}"
        : null;

    public ReactiveCommand<Unit, Unit> ToggleFreehandModeCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ToggleLineModeCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ToggleArrowModeCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> TogglePolygonModeCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> TogglePolyLineModeCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> OpenFileCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> SaveFileCommand { get; private set; } = null!;
    // #2411: each page command acts on the pages selected in the thumbnails, or on the
    // current page when none are selected.
    public ReactiveCommand<Unit, Unit> RemovePagesCommand => PageOrganization.RemovePagesCommand;
    public ReactiveCommand<Unit, Unit> InsertPagesCommand => PageOrganization.InsertPagesCommand;
    public ReactiveCommand<Unit, Unit> InsertBlankPageBeforeCommand => PageOrganization.InsertBlankPageBeforeCommand;
    public ReactiveCommand<Unit, Unit> InsertBlankPageAfterCommand => PageOrganization.InsertBlankPageAfterCommand;
    /// <summary>Document > Crop Pages (#2375): arm or put down the Crop tool.</summary>
    public ReactiveCommand<Unit, Unit> ToggleCropModeCommand { get; private set; } = null!;

    /// <summary>Edit > Copy Page as Image (#2327).</summary>
    public ReactiveCommand<Unit, Unit> CopyPageImageCommand { get; private set; } = null!;

    /// <summary>Edit > Copy Area as Image (#2327): the next drag on the page copies what is inside it.</summary>
    public ReactiveCommand<Unit, Unit> ToggleCopyAreaModeCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ExtractPagesCommand => PageOrganization.ExtractPagesCommand;
    public ReactiveCommand<Unit, Unit> CombineDocumentsCommand => PageOrganization.CombineDocumentsCommand;
    public ReactiveCommand<Unit, Unit> SplitDocumentCommand => PageOrganization.SplitDocumentCommand;
    public ReactiveCommand<Unit, Unit> MovePagesEarlierCommand => PageOrganization.MovePagesEarlierCommand;
    public ReactiveCommand<Unit, Unit> MovePagesLaterCommand => PageOrganization.MovePagesLaterCommand;
    public ReactiveCommand<Unit, Unit> MovePagesToCommand => PageOrganization.MovePagesToCommand;
    /// <summary>Escape in the thumbnails clears the page selection (#2411).</summary>
    public ReactiveCommand<Unit, Unit> ClearSelectedPagesCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ToggleRedactionModeCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ApplyRedactionCommand { get; private set; } = null!;
    public ReactiveCommand<Guid, Unit> RemovePendingRedactionCommand { get; private set; } = null!;

    /// <summary>Remove every mark made from one search (#2568).</summary>
    public ReactiveCommand<PendingRedactionGroup, Unit> RemovePendingRedactionGroupCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ClearAllRedactionsCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ApplyAllRedactionsCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ToggleTextSelectionModeCommand { get; private set; } = null!;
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

    /// <summary>#2452 — View ▸ Sidebar and the toolbar's sidebar button.</summary>
    public ReactiveCommand<Unit, Unit> ToggleSidebarCommand { get; private set; } = null!;
    /// <summary>#2452 — the switcher at the top of the sidebar.</summary>
    public ReactiveCommand<SidebarPane, Unit> SelectSidebarPaneCommand { get; private set; } = null!;
    /// <summary>View ▸ Outline; the menu item is enabled when the document has an outline (#2452).</summary>
    public ReactiveCommand<Unit, Unit> ToggleOutlineCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ToggleThumbnailsCommand { get; private set; } = null!;
    /// <summary>#2379 — View ▸ Bookmarks; the menu item is enabled when the reader has bookmarked a page.</summary>
    public ReactiveCommand<Unit, Unit> ToggleBookmarksCommand { get; private set; } = null!;
    /// <summary>#2372 — View ▸ Comments; the menu item is enabled when the document has comments.</summary>
    public ReactiveCommand<Unit, Unit> ToggleCommentsCommand { get; private set; } = null!;

    /// <summary>#1563 — View ▸ Attachments; the menu item is enabled when the document has attachments (#2452).</summary>
    public ReactiveCommand<Unit, Unit> ToggleAttachmentsCommand { get; private set; } = null!;

    /// <summary>#2687 — Tools ▸ Audit ▸ Review Hidden Content.</summary>
    public ReactiveCommand<Unit, Unit> ReviewHiddenContentCommand { get; private set; } = null!;

    /// <summary>#2762 — Tools ▸ Invoice Data.</summary>
    public ReactiveCommand<Unit, Unit> ShowInvoiceDataCommand { get; private set; } = null!;

    /// <summary>#2540 — View ▸ Copy History.</summary>
    public ReactiveCommand<Unit, Unit> ToggleCopyHistoryCommand { get; private set; } = null!;

    /// <summary>Show or hide the page's annotations (#1022).</summary>
    public ReactiveCommand<Unit, Unit> ToggleAnnotationsCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ToggleCommentAnnotationsCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ToggleFieldAndLinkAnnotationsCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ToggleAnnotationAuditModeCommand { get; private set; } = null!;
    /// <summary>#2088 — View ▸ Show Extended Layer Content.</summary>
    public ReactiveCommand<Unit, Unit> ToggleExtendedContentViewCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ToggleFormFieldHighlightingCommand { get; private set; } = null!;
    /// <summary>#1789 — View ▸ Annotation Toolbar (a second, optional toolbar row).</summary>
    public ReactiveCommand<Unit, Unit> ToggleAnnotationToolbarCommand { get; private set; } = null!;
    /// <summary>#2410 — View ▸ Toolbars ▸ Forms (Form Authoring and Auto-detect Fields).</summary>
    public ReactiveCommand<Unit, Unit> ToggleFormsToolbarCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ToggleContinuousViewCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ToggleRevealHiddenTextCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> SecurityCommand { get; private set; } = null!;
    /// <summary>#2086: Document &gt; Remove Restrictions… — save a copy with every permission allowed.</summary>
    public ReactiveCommand<Unit, Unit> RemoveRestrictionsCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ToggleEnforceDocumentRestrictionsCommand { get; private set; } = null!;
    /// <summary>#1414 — view, save, or strip embedded files.</summary>
    public ReactiveCommand<Unit, Unit> AttachmentsCommand { get; private set; } = null!;
    /// <summary>#1563 — Attachments pane: save the selected attachment.</summary>
    public ReactiveCommand<Unit, Unit> SaveSelectedAttachmentCommand { get; private set; } = null!;
    /// <summary>#1563 — Attachments pane: save every attachment into a folder.</summary>
    public ReactiveCommand<Unit, int> SaveAllAttachmentsCommand { get; private set; } = null!;
    /// <summary>#1563 — Attachments pane: strip the embedded files (undoable pending edit).</summary>
    public ReactiveCommand<Unit, Unit> RemoveAllAttachmentsCommand { get; private set; } = null!;
    /// <summary>#1306 — stamp sequential Bates numbers on every page.</summary>
    public ReactiveCommand<Unit, Unit> BatesNumberingCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> DocumentPropertiesCommand { get; private set; } = null!;
    /// <summary>#1550 — write a smaller copy of the document.</summary>
    public ReactiveCommand<Unit, Unit> ReduceFileSizeCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, int> AutoDetectFieldsCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> SaveFlattenedFormCopyCommand { get; private set; } = null!;
    /// <summary>#2032: add a row to a repeating section of the dynamic XFA form (the Form rows panel).</summary>
    public ReactiveCommand<Excise.App.Models.XfaRowSection, Unit> AddXfaRowCommand { get; private set; } = null!;
    /// <summary>#2032: remove one row of a repeating section of the dynamic XFA form.</summary>
    public ReactiveCommand<Excise.App.Models.XfaRow, Unit> RemoveXfaRowCommand { get; private set; } = null!;
    /// <summary>#2553: go to one row of a repeating section of the dynamic XFA form.</summary>
    public ReactiveCommand<Excise.App.Models.XfaRow, Unit> ShowXfaRowCommand { get; private set; } = null!;
    /// <summary>#1308 — apply a digital signature to the saved file.</summary>
    public ReactiveCommand<Unit, Unit> SignDocumentCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> CopyTextCommand { get; private set; } = null!;

    /// <summary>Select all text on the current or right-clicked page (#1814).</summary>
    public ReactiveCommand<Unit, Unit> SelectAllTextCommand { get; private set; } = null!;

    /// <summary>Find the selected text: macOS's Use Selection for Find, ⌘E / Ctrl+E (#2456).</summary>
    public ReactiveCommand<Unit, Unit> UseSelectionForFindCommand { get; private set; } = null!;

    /// <summary>Cut the focused text box's selection (#1888).</summary>
    public ReactiveCommand<Unit, Unit> CutFocusedTextCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> PasteFocusedTextCommand { get; private set; } = null!;

    /// <summary>Mark the selected text as a pending redaction (the right-click menu's Redact, #1659).</summary>
    public ReactiveCommand<Unit, Unit> RedactSelectionCommand { get; private set; } = null!;

    /// <summary>Delete the annotation that was right-clicked (#1815). Undoable.</summary>
    public ReactiveCommand<Unit, Unit> DeleteContextAnnotationCommand { get; private set; } = null!;

    /// <summary>Reopen the right-clicked sticky note for editing (#1815).</summary>
    public ReactiveCommand<Unit, Unit> EditContextStickyNoteCommand { get; private set; } = null!;

    /// <summary>Lock or unlock the right-clicked annotation (#2508).</summary>
    public ReactiveCommand<Unit, Unit> ToggleContextAnnotationLockCommand { get; private set; } = null!;

    /// <summary>Lock or unlock an annotation from its lock badge on the page (#2508).</summary>
    public ReactiveCommand<AnnotationLockToggleRequestedEventArgs, Unit> AnnotationLockToggleRequestedCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ZoomInCommand => Navigation.ZoomInCommand;
    public ReactiveCommand<Unit, Unit> ZoomOutCommand => Navigation.ZoomOutCommand;
    public ReactiveCommand<Unit, Unit> NextPageCommand => Navigation.NextPageCommand;
    public ReactiveCommand<Unit, Unit> PreviousPageCommand => Navigation.PreviousPageCommand;
    public ReactiveCommand<int, Unit> GoToPageCommand => Navigation.GoToPageCommand;

    public ReactiveCommand<Unit, Unit> RotatePageLeftCommand => PageOrganization.RotatePageLeftCommand;
    public ReactiveCommand<Unit, Unit> RotatePageRightCommand => PageOrganization.RotatePageRightCommand;
    public ReactiveCommand<Unit, Unit> RotatePage180Command => PageOrganization.RotatePage180Command;

    public ReactiveCommand<Unit, Unit> ZoomActualSizeCommand => Navigation.ZoomActualSizeCommand;
    public ReactiveCommand<Unit, Unit> ZoomFitWidthCommand => Navigation.ZoomFitWidthCommand;
    public ReactiveCommand<Unit, Unit> ZoomFitPageCommand => Navigation.ZoomFitPageCommand;

    public ReactiveCommand<Unit, Unit> SaveAsCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> CloseDocumentCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ExitCommand { get; private set; } = null!;
    public ReactiveCommand<string, Unit> LoadRecentFileCommand { get; private set; } = null!;

    public ReactiveCommand<Unit, Unit> ExportCurrentPageCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ExportPagesCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> PrintCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> PrintToPdfCommand { get; private set; } = null!;
    public ReactiveCommand<string, Unit> OpenExternalLinkCommand { get; private set; } = null!;
    public ReactiveCommand<string, Unit> ShowDangerousLinkRefusalCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> VerifySignaturesCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ManageCertificatesCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ShowPreferencesCommand { get; private set; } = null!;

    public ReactiveCommand<Unit, Unit> AboutCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ShowShortcutsCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ShowDocumentationCommand { get; private set; } = null!;

    private void InitializeCommands()
    {
        _logger.LogDebug("Setting up ReactiveUI commands");

        InitializeFileAndPageCommands();
        InitializeRedactionCommands();
        InitializeEditingModeCommands();
        InitializeAnnotationCommands();
        InitializeViewAndNavigationCommands();
        InitializeDocumentUtilityCommands();
        InitializeHelpCommands();
        InitializeViewerEventCommands();

        InitializeHistory();
    }

    // The viewer's events, bound in MainWindow.axaml rather than forwarded from code-behind
    // (#2431). Typewriter, form-field, sticky-note and internal-link events bind to the
    // commands of the feature that owns them (Typewriter, FormFields, StickyNotes, Navigation).
    public ReactiveCommand<RedactionDrawnEventArgs, Unit> RedactionDrawnCommand { get; private set; } = null!;
    public ReactiveCommand<TextSelectedEventArgs, Unit> TextSelectedCommand { get; private set; } = null!;
    public ReactiveCommand<ExternalLinkClickedEventArgs, Unit> ExternalLinkClickedCommand { get; private set; } = null!;
    public ReactiveCommand<DangerousLinkClickedEventArgs, Unit> DangerousLinkClickedCommand { get; private set; } = null!;
    public ReactiveCommand<LinkHoveredEventArgs, Unit> LinkHoveredCommand { get; private set; } = null!;
    public ReactiveCommand<AnnotationHoveredEventArgs, Unit> AnnotationHoveredCommand { get; private set; } = null!;
    public ReactiveCommand<AnnotationPathDrawnEventArgs, Unit> AnnotationPathDrawnCommand { get; private set; } = null!;
    public ReactiveCommand<ShapeAnnotationRectDrawnEventArgs, Unit> ShapeAnnotationRectDrawnCommand { get; private set; } = null!;
    public ReactiveCommand<CropRectDrawnEventArgs, Unit> CropRectDrawnCommand { get; private set; } = null!;

    private void InitializeViewerEventCommands()
    {
        RedactionDrawnCommand = ViewerEventCommand.Create<RedactionDrawnEventArgs>(e => OnRedactionAreaDrawn(e.PageArea));
        TextSelectedCommand = ViewerEventCommand.CreateFromTask<TextSelectedEventArgs>(
            _toastService, "Text selection", e => OnTextSelectedAsync(e.PageArea, e.LineRectangles, e.Text, e.Format));
        // Confirmation and navigation stay in OpenExternalLinkCommand (#625).
        ExternalLinkClickedCommand = ViewerEventCommand.Create<ExternalLinkClickedEventArgs>(
            e => OpenExternalLinkCommand.Execute(e.Uri).Subscribe());
        DangerousLinkClickedCommand = ViewerEventCommand.Create<DangerousLinkClickedEventArgs>(
            e => ShowDangerousLinkRefusalCommand.Execute(e.ActionType).Subscribe());
        LinkHoveredCommand = ViewerEventCommand.Create<LinkHoveredEventArgs>(e => Links.SetHoveredLinkTarget(e.DisplayText));
        AnnotationHoveredCommand = ViewerEventCommand.Create<AnnotationHoveredEventArgs>(
            e => Links.SetHoveredAnnotationInfo(e.DisplayText));
        AnnotationPathDrawnCommand = ViewerEventCommand.CreateFromTask<AnnotationPathDrawnEventArgs>(
            _toastService, "Adding the annotation", e => OnAnnotationPathDrawnAsync(e.Strokes, e.PageNumber));
        CropRectDrawnCommand = ViewerEventCommand.CreateFromTask<CropRectDrawnEventArgs>(
            _toastService, "Cropping", e => OnCropRectDrawnAsync(e.Rect, e.PageNumber));
        ShapeAnnotationRectDrawnCommand = ViewerEventCommand.CreateFromTask<ShapeAnnotationRectDrawnEventArgs>(
            _toastService, "Adding the annotation", e => OnShapeAnnotationRectDrawnAsync(e.Rect, e.PageNumber));
    }

    private void InitializeFileAndPageCommands()
    {
        OpenFileCommand = ReactiveCommand.CreateFromTask(OpenFileAsync);
        SaveFileCommand = ReactiveCommand.CreateFromTask(async () => { await SaveFileAsync(); });

        ClearSelectedPagesCommand = ReactiveCommand.Create(ClearSelectedPages);
        ToggleCropModeCommand = ReactiveCommand.Create(ToggleCropMode);
        CopyPageImageCommand = ReactiveCommand.CreateFromTask(PageImageCopy.CopyPageAsync);
        ToggleCopyAreaModeCommand = ReactiveCommand.Create(ToggleCopyAreaMode);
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
        ToggleTextSelectionModeCommand = ReactiveCommand.Create(ToggleTextSelectionMode);
        ToggleFormAuthoringModeCommand = ReactiveCommand.Create(() =>
        {
            // #642, #1829: creating or modifying form fields needs /P bits 4 and 6 (Table 22).
            // Block on entering the mode; leaving it is free.
            if (!IsFormAuthoringMode && !EnsureDocumentPermission(DocumentAction.CreateFormField, "Form authoring"))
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
        AddFreeTextAnnotationFromDragCommand = ReactiveCommand.CreateFromTask(() => AddFreeTextAnnotationFromDragAsync(null));
        AddStampAnnotationFromDragCommand = ReactiveCommand.CreateFromTask<string>(AddStampAnnotationFromDragAsync);
        AddImageStampAnnotationFromDragCommand = ReactiveCommand.CreateFromTask(() => AddImageStampAnnotationFromDragAsync(null));
        ToggleSquareModeCommand = ReactiveCommand.Create(() => ToggleShapeMode(ShapeAnnotationKind.Square));
        ToggleCircleModeCommand = ReactiveCommand.Create(() => ToggleShapeMode(ShapeAnnotationKind.Circle));
        ToggleFreeTextModeCommand = ReactiveCommand.Create(() => ToggleShapeMode(ShapeAnnotationKind.FreeText));
        ToggleStampModeCommand = ReactiveCommand.Create<string>(
            stampName => ToggleShapeMode(ShapeAnnotationKind.Stamp, stampName));
        ToggleImageStampModeCommand = ReactiveCommand.CreateFromTask(ToggleImageStampModeAsync);
        InitializeSignatureCommands();
        AddStickyNoteAnnotationCommand = ReactiveCommand.CreateFromTask(() => AddStickyNoteAnnotationAsync());
        ToggleStickyNoteToolCommand = ReactiveCommand.CreateFromTask(ToggleStickyNoteToolAsync);
    }

    private void InitializeViewAndNavigationCommands()
    {
        ToggleFullScreenCommand = ReactiveCommand.Create(ToggleFullScreen);
        ToggleDarkPagesCommand = ReactiveCommand.Create(() => { IsDarkPages = !IsDarkPages; });
        RotateViewLeftCommand = ReactiveCommand.Create(() => RotateView(-90));
        RotateViewRightCommand = ReactiveCommand.Create(() => RotateView(90));
        ResetViewRotationCommand = ReactiveCommand.Create(() => { ViewRotation = 0; });
        ToggleSidebarCommand = ReactiveCommand.Create(ToggleSidebar);
        SelectSidebarPaneCommand = ReactiveCommand.Create<SidebarPane>(SelectSidebarPane);
        ToggleOutlineCommand = ReactiveCommand.Create(ToggleOutlineSidebar);
        ToggleThumbnailsCommand = ReactiveCommand.Create(ToggleThumbnailsSidebar);
        ToggleBookmarksCommand = ReactiveCommand.Create(ToggleBookmarksSidebar);
        ToggleCommentsCommand = ReactiveCommand.Create(ToggleCommentsSidebar);
        ToggleAttachmentsCommand = ReactiveCommand.Create(ToggleAttachmentsSidebar);
        ToggleCopyHistoryCommand = ReactiveCommand.Create(ToggleCopyHistorySidebar);
        ToggleAnnotationsCommand = ReactiveCommand.Create(ToggleAnnotationsVisible);
        ToggleCommentAnnotationsCommand = ReactiveCommand.Create(ToggleCommentAnnotationsVisible);
        ToggleFieldAndLinkAnnotationsCommand = ReactiveCommand.Create(ToggleFieldAndLinkAnnotationsVisible);
        ToggleAnnotationAuditModeCommand = ReactiveCommand.Create(ToggleAnnotationAuditMode);
        ToggleExtendedContentViewCommand = ReactiveCommand.Create(ToggleExtendedContentView);
        ToggleFormFieldHighlightingCommand = ReactiveCommand.Create(ToggleFormFieldHighlighting);
        ToggleAnnotationToolbarCommand = ReactiveCommand.Create(ToggleAnnotationToolbar);
        ToggleFormsToolbarCommand = ReactiveCommand.Create(ToggleFormsToolbar);
        ToggleContinuousViewCommand = ReactiveCommand.Create(ToggleContinuousView);
        ToggleTwoPageViewCommand = ReactiveCommand.Create(ToggleTwoPageView);
        ToggleCoverPageCommand = ReactiveCommand.Create(ToggleCoverPage);
        ToggleRevealHiddenTextCommand = ReactiveCommand.Create(() => { RevealHiddenText = !RevealHiddenText; });
        ReviewHiddenContentCommand = ReactiveCommand.Create(ReviewHiddenContent);
        ShowInvoiceDataCommand = ReactiveCommand.Create(ShowInvoiceData);
        CopyTextCommand = ReactiveCommand.CreateFromTask(CopyAsync);
        SelectAllTextCommand = ReactiveCommand.Create(SelectAllText);
        CutFocusedTextCommand = ReactiveCommand.CreateFromTask(CutAsync);
        PasteFocusedTextCommand = ReactiveCommand.CreateFromTask(PasteAsync);
        UseSelectionForFindCommand = ReactiveCommand.Create(UseSelectionForFind);
        RedactSelectionCommand = ReactiveCommand.CreateFromTask(RedactSelectionAsync);
        DeleteContextAnnotationCommand = ReactiveCommand.CreateFromTask(DeleteContextAnnotationAsync);
        EditContextStickyNoteCommand = ReactiveCommand.Create(EditContextStickyNote);
        ToggleContextAnnotationLockCommand = ReactiveCommand.CreateFromTask(ToggleContextAnnotationLockAsync);
        AnnotationLockToggleRequestedCommand = ReactiveCommand.CreateFromTask<AnnotationLockToggleRequestedEventArgs>(
            e => Annotations.ToggleAnnotationLockAsync(e.PageNumber, e.Annotation));

    }

    private void InitializeDocumentUtilityCommands()
    {
        SecurityCommand = ReactiveCommand.CreateFromTask(ShowSecurityDialogAsync);
        ToggleEnforceDocumentRestrictionsCommand = ReactiveCommand.Create(ToggleEnforceDocumentRestrictions);
        AttachmentsCommand = ReactiveCommand.CreateFromTask(ShowAttachmentsPaneAsync);
        // Always invocable, like Undo/Redo: each no-ops when there is nothing
        // to act on, and the pane binds IsEnabled to the same state. A
        // WhenAnyValue gate would force ReactiveUI's global initialization,
        // which this VM deliberately does not depend on (see History.cs).
        SaveSelectedAttachmentCommand = ReactiveCommand.CreateFromTask(SaveSelectedAttachmentAsync);
        SaveAllAttachmentsCommand = ReactiveCommand.CreateFromTask(SaveAllAttachmentsAsync);
        RemoveAllAttachmentsCommand = ReactiveCommand.Create(StripAllAttachments);
        SaveSelectedAttachmentCommand.ThrownExceptions.Subscribe(ex =>
        {
            _logger.LogError(ex, "SaveSelectedAttachmentCommand threw exception");
            _toastService.ShowError("Could not save attachment", ex.Message);
        });
        SaveAllAttachmentsCommand.ThrownExceptions.Subscribe(ex =>
        {
            _logger.LogError(ex, "SaveAllAttachmentsCommand threw exception");
            _toastService.ShowError("Could not save attachments", ex.Message);
        });
        RemoveAllAttachmentsCommand.ThrownExceptions.Subscribe(ex =>
        {
            _logger.LogError(ex, "RemoveAllAttachmentsCommand threw exception");
            _toastService.ShowError("Could not remove attachments", ex.Message);
        });
        BatesNumberingCommand = ReactiveCommand.CreateFromTask(ApplyBatesNumberingAsync);
        DocumentPropertiesCommand = ReactiveCommand.CreateFromTask(ShowDocumentPropertiesAsync);
        DocumentPropertiesCommand.ThrownExceptions.Subscribe(ex =>
            _logger.LogError(ex, "DocumentPropertiesCommand threw exception"));
        ReduceFileSizeCommand = ReactiveCommand.CreateFromTask(ReduceFileSizeAsync);
        ReduceFileSizeCommand.ThrownExceptions.Subscribe(ex =>
            _logger.LogError(ex, "ReduceFileSizeCommand threw exception"));
        SecurityCommand.ThrownExceptions.Subscribe(ex =>
            _logger.LogError(ex, "SecurityCommand threw exception"));
        RemoveRestrictionsCommand = ReactiveCommand.CreateFromTask(RemoveRestrictionsAsync);
        RemoveRestrictionsCommand.ThrownExceptions.Subscribe(ex =>
        {
            _logger.LogError(ex, "RemoveRestrictionsCommand threw exception");
            _toastService.ShowError("Could not remove restrictions", ex.Message);
        });
        AutoDetectFieldsCommand = ReactiveCommand.Create(() => AutoDetectAndApplyFormFields());
        SaveFlattenedFormCopyCommand = ReactiveCommand.CreateFromTask(SaveFlattenedFormCopyAsync);
        AddXfaRowCommand = ReactiveCommand.CreateFromTask<Excise.App.Models.XfaRowSection>(section => FormFields.AddXfaRowAsync(section));
        RemoveXfaRowCommand = ReactiveCommand.CreateFromTask<Excise.App.Models.XfaRow>(row => FormFields.RemoveXfaRowAsync(row));
        ShowXfaRowCommand = ReactiveCommand.Create<Excise.App.Models.XfaRow>(row => FormFields.ShowXfaRow(row));
        SignDocumentCommand = ReactiveCommand.CreateFromTask(() => SignDocumentAsync());

        SaveAsCommand = ReactiveCommand.CreateFromTask(SaveAsAsync);
        // #1233: both of these destroy unsaved edits, so both are async now —
        // they have to await the unsaved-changes prompt before proceeding.
        CloseDocumentCommand = ReactiveCommand.CreateFromTask(CloseDocumentAsync);
        ExitCommand = ReactiveCommand.CreateFromTask(ExitAsync);
        LoadRecentFileCommand = ReactiveCommand.CreateFromTask<string>(LoadRecentFileAsync);

        ExportCurrentPageCommand = ReactiveCommand.CreateFromTask(PageImageExport.ExportCurrentPageAsync);
        ExportPagesCommand = ReactiveCommand.CreateFromTask(PageImageExport.ExportPagesAsync);
        PrintCommand = ReactiveCommand.CreateFromTask(Printing.PrintAsync);
        PrintToPdfCommand = ReactiveCommand.CreateFromTask(Printing.PrintToPdfAsync);
        OpenExternalLinkCommand = ReactiveCommand.CreateFromTask<string>(Links.OpenExternalLinkAsync);
        ShowDangerousLinkRefusalCommand = ReactiveCommand.CreateFromTask<string>(Links.ShowDangerousLinkRefusalAsync);
        VerifySignaturesCommand = ReactiveCommand.CreateFromTask(SignatureNotice.CheckAgainAsync);
        ManageCertificatesCommand = ReactiveCommand.CreateFromTask(Certificates.ManageAsync);
        ShowPreferencesCommand = ReactiveCommand.Create(ShowPreferences);
    }

    private void InitializeHelpCommands()
    {
        AboutCommand = ReactiveCommand.Create(Help.ShowAbout);
        ShowShortcutsCommand = ReactiveCommand.Create(Help.ShowKeyboardShortcuts);
        ShowDocumentationCommand = ReactiveCommand.Create(Help.ShowDocumentation);
    }

    /// <summary>
    /// Runs the command a window shortcut stands for (#1962: which key is which shortcut, with
    /// its modifier precedence and editor guards, is <c>WindowShortcutResolver</c>'s). The window
    /// moves focus into the search box after <see cref="WindowShortcut.ToggleSearch"/>.
    /// </summary>
    internal void ExecuteWindowShortcut(WindowShortcut action)
    {
        switch (action)
        {
            case WindowShortcut.ToggleOutline:
                ToggleOutlineCommand?.Execute().Subscribe();
                break;
            case WindowShortcut.ToggleThumbnails:
                ToggleThumbnailsCommand?.Execute().Subscribe();
                break;
            case WindowShortcut.OpenFile:
                OpenFileCommand?.Execute().Subscribe();
                break;
            case WindowShortcut.OpenInNewTab:
                OpenInNewTabCommand.Execute().Subscribe();
                break;
            case WindowShortcut.SaveFile:
                SaveFileCommand?.Execute().Subscribe();
                break;
            case WindowShortcut.SaveAs:
                SaveAsCommand?.Execute().Subscribe();
                break;
            case WindowShortcut.CloseDocument:
                CloseDocumentCommand?.Execute().Subscribe();
                break;
            case WindowShortcut.Print:
                PrintCommand?.Execute().Subscribe();
                break;
            case WindowShortcut.UseSelectionForFind:
                UseSelectionForFindCommand.Execute().Subscribe();
                break;
            case WindowShortcut.ShowDocumentation:
                ShowDocumentationCommand?.Execute().Subscribe();
                break;
            case WindowShortcut.Quit:
                ExitCommand?.Execute().Subscribe();
                break;
            case WindowShortcut.ShowPreferences:
                ShowPreferencesCommand?.Execute().Subscribe();
                break;
            case WindowShortcut.ShowShortcuts:
                ShowShortcutsCommand?.Execute().Subscribe();
                break;
            case WindowShortcut.ToggleSearch:
                ShowSearchCommand?.Execute().Subscribe();
                break;
            case WindowShortcut.FocusPageBox:
                FocusPageBox();
                break;
            case WindowShortcut.BookmarkPage:
                BookmarksPane.ToggleCurrentPageCommand.Execute().Subscribe();
                break;
            case WindowShortcut.GoBack:
                GoBackCommand.Execute().Subscribe();
                break;
            case WindowShortcut.GoForward:
                GoForwardCommand.Execute().Subscribe();
                break;
            case WindowShortcut.FindNext:
                FindNextCommand?.Execute().Subscribe();
                break;
            case WindowShortcut.FindPrevious:
                FindPreviousCommand?.Execute().Subscribe();
                break;
            case WindowShortcut.CloseSearch:
                CloseSearchCommand?.Execute().Subscribe();
                break;
            case WindowShortcut.DisarmAnnotationTool:
                DisarmAnnotationTool();
                break;
            case WindowShortcut.ToggleFullScreen:
                ToggleFullScreenCommand.Execute().Subscribe();
                break;
            case WindowShortcut.ApplyRedaction:
                ApplyRedactionCommand?.Execute().Subscribe();
                break;
            case WindowShortcut.RotatePageLeft:
                RotatePageLeftCommand?.Execute().Subscribe();
                break;
            case WindowShortcut.RotateViewLeft:
                RotateViewLeftCommand.Execute().Subscribe();
                break;
            case WindowShortcut.RotateViewRight:
                RotateViewRightCommand.Execute().Subscribe();
                break;
            case WindowShortcut.ToggleRedactionMode:
                ToggleRedactionModeCommand?.Execute().Subscribe();
                break;
            case WindowShortcut.RotatePageRight:
                RotatePageRightCommand?.Execute().Subscribe();
                break;
            case WindowShortcut.ZoomActualSize:
                ZoomActualSizeCommand?.Execute().Subscribe();
                break;
            case WindowShortcut.ZoomFitWidth:
                ZoomFitWidthCommand?.Execute().Subscribe();
                break;
            case WindowShortcut.ZoomFitPage:
                ZoomFitPageCommand?.Execute().Subscribe();
                break;
            case WindowShortcut.ZoomIn:
                ZoomInCommand?.Execute().Subscribe();
                break;
            case WindowShortcut.ZoomOut:
                ZoomOutCommand?.Execute().Subscribe();
                break;
            case WindowShortcut.ToggleTextSelectionMode:
                ToggleTextSelectionModeCommand?.Execute().Subscribe();
                break;
            case WindowShortcut.NextPage:
                NextPageCommand?.Execute().Subscribe();
                break;
            case WindowShortcut.PreviousPage:
                PreviousPageCommand?.Execute().Subscribe();
                break;
            case WindowShortcut.FirstPage:
                Navigation.GoToFirstPage();
                break;
            case WindowShortcut.LastPage:
                Navigation.GoToLastPage();
                break;
            case WindowShortcut.Undo:
                UndoCommand?.Execute().Subscribe();
                break;
            case WindowShortcut.Redo:
                RedoCommand?.Execute().Subscribe();
                break;
            case WindowShortcut.SelectAllText:
                SelectAllTextCommand.Execute().Subscribe();
                break;
            case WindowShortcut.ToggleContinuousView:
                ToggleContinuousViewCommand?.Execute().Subscribe();
                break;
            case WindowShortcut.CopyText:
                CopyTextCommand.Execute().Subscribe();
                break;
            case WindowShortcut.Cut:
                CutFocusedTextCommand.Execute().Subscribe();
                break;
            case WindowShortcut.Paste:
                PasteFocusedTextCommand.Execute().Subscribe();
                break;
            case WindowShortcut.DeleteAnnotation:
                _ = AnnotationSelection.DeleteAsync();
                break;
        }
    }
}
