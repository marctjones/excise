namespace Excise.Core.Automation;

/// <summary>
/// Stable semantic command identifiers shared by GUI, CLI, automation, and
/// accessibility layers.
/// </summary>
internal static class PdfCommandIds
{
    public const string Open = "app.open";
    public const string Save = "app.save";
    public const string SaveAs = "app.saveAs";
    public const string CloseDocument = "app.closeDocument";
    public const string Preferences = "app.preferences";
    public const string KeyboardShortcuts = "app.keyboardShortcuts";
    public const string Documentation = "app.documentation";
    public const string About = "app.about";

    public const string SearchOpen = "search.open";
    public const string SearchFind = "search.find";
    public const string SearchNext = "search.next";
    public const string SearchPrevious = "search.previous";
    public const string SearchClose = "search.close";

    public const string SelectTextMode = "edit.selectTextMode";
    public const string CopyText = "edit.copyText";

    /// <summary>Select all text on the current page (or the right-clicked page), #1814.</summary>
    public const string SelectAll = "edit.selectAll";

    /// <summary>Cut the focused text box's selection to the clipboard, #1888.</summary>
    public const string Cut = "edit.cut";
    public const string TypewriterMode = "edit.typewriterMode";
    public const string AddHighlight = "annotation.addHighlight";
    public const string AddUnderline = "annotation.addUnderline";
    public const string AddStrikeOut = "annotation.addStrikeOut";
    public const string AddSquiggly = "annotation.addSquiggly";

    /// <summary>Toggle highlight-markup mode; a finished text selection becomes a Highlight (#1792 follow-up).</summary>
    public const string ToggleHighlightMode = "annotation.toggleHighlightMode";

    /// <summary>Toggle underline-markup mode; a finished text selection becomes an Underline (#1792 follow-up).</summary>
    public const string ToggleUnderlineMode = "annotation.toggleUnderlineMode";

    /// <summary>Toggle strikeout-markup mode; a finished text selection becomes a StrikeOut (#1792 follow-up).</summary>
    public const string ToggleStrikeOutMode = "annotation.toggleStrikeOutMode";

    /// <summary>Toggle squiggly-markup mode; a finished text selection becomes a Squiggly (#1792 follow-up).</summary>
    public const string ToggleSquigglyMode = "annotation.toggleSquigglyMode";

    /// <summary>Square annotation from the drag rectangle (#912).</summary>
    public const string AddSquare = "annotation.addSquare";

    /// <summary>Circle annotation from the drag rectangle (#912).</summary>
    public const string AddCircle = "annotation.addCircle";

    /// <summary>FreeText box from the drag rectangle plus a text prompt (#934).</summary>
    public const string AddFreeText = "annotation.addFreeText";

    /// <summary>Standard rubber stamp from the drag rectangle; parameter is the stamp name (#934).</summary>
    public const string AddStamp = "annotation.addStamp";

    /// <summary>Image stamp — a Stamp whose appearance is a chosen picture (#934).</summary>
    public const string AddImageStamp = "annotation.addImageStamp";

    /// <summary>Toggle square-drawing; a drag becomes a Square annotation (#1792).</summary>
    public const string ToggleSquareMode = "annotation.toggleSquareMode";

    /// <summary>Toggle circle-drawing; a drag becomes a Circle annotation (#1792).</summary>
    public const string ToggleCircleMode = "annotation.toggleCircleMode";

    /// <summary>Toggle text-box-drawing; a drag becomes a FreeText box plus a text prompt (#1792).</summary>
    public const string ToggleFreeTextMode = "annotation.toggleFreeTextMode";

    /// <summary>Toggle stamp-drawing; a drag becomes the named preset stamp (#1792).</summary>
    public const string ToggleStampMode = "annotation.toggleStampMode";

    /// <summary>Toggle image-stamp-drawing; a drag becomes an image stamp plus an image-file prompt (#1792).</summary>
    public const string ToggleImageStampMode = "annotation.toggleImageStampMode";

    /// <summary>Toggle free-form drawing; a finished stroke becomes an Ink annotation (#934).</summary>
    public const string ToggleDrawMode = "annotation.toggleDrawMode";

    /// <summary>Toggle line-drawing; a drag becomes a Line annotation (#934).</summary>
    public const string ToggleLineMode = "annotation.toggleLineMode";

    /// <summary>Toggle arrow-drawing; a drag becomes a Line with an arrowhead (#934).</summary>
    public const string ToggleArrowMode = "annotation.toggleArrowMode";

    /// <summary>Toggle polygon drawing; clicks plant vertices, double-click or Enter closes it (#934).</summary>
    public const string TogglePolygonMode = "annotation.togglePolygonMode";

    /// <summary>Toggle polyline drawing; the same vertex path, left open (#934).</summary>
    public const string TogglePolyLineMode = "annotation.togglePolyLineMode";
    public const string AddStickyNote = "annotation.addStickyNote";

    /// <summary>Delete the annotation under the pointer when the context menu was opened (#1815). Undoable.</summary>
    public const string DeleteAnnotation = "annotation.delete";

    /// <summary>Reopen the sticky note under the pointer for editing (#1815).</summary>
    public const string EditStickyNote = "annotation.editNote";

    /// <summary>Toggle click-to-place sticky-note mode: a click plants a note's
    /// icon at that point and opens its popup for typing (#1788).</summary>
    public const string ToggleStickyNoteTool = "annotation.toggleStickyNoteTool";

    public const string AddPages = "document.addPages";
    public const string InsertPagesBefore = "document.insertPagesBefore";
    public const string InsertPagesAfter = "document.insertPagesAfter";
    public const string ExtractCurrentPage = "document.extractCurrentPage";
    public const string ExtractSelectedPages = "document.extractSelectedPages";
    public const string MoveCurrentPageEarlier = "document.moveCurrentPageEarlier";
    public const string MoveCurrentPageLater = "document.moveCurrentPageLater";
    public const string MoveSelectedPagesEarlier = "document.moveSelectedPagesEarlier";
    public const string MoveSelectedPagesLater = "document.moveSelectedPagesLater";
    public const string RemoveCurrentPage = "document.removeCurrentPage";
    public const string RemoveSelectedPages = "document.removeSelectedPages";
    public const string ClearPageSelection = "document.clearPageSelection";
    public const string RotateLeft = "document.rotateLeft";
    public const string RotateRight = "document.rotateRight";
    public const string Rotate180 = "document.rotate180";
    public const string ExportCurrentPage = "document.exportCurrentPage";
    public const string ExportAllPages = "document.exportAllPages";
    public const string Print = "document.print";
    public const string Security = "document.security";
    /// <summary>#2086 — save a copy with every /P permission allowed, keeping any open password.</summary>
    public const string RemoveRestrictions = "document.removeRestrictions";
    /// <summary>#2094 — deliberately print and edit despite the document's /P restrictions (GUI counterpart of --ignore-permissions).</summary>
    public const string IgnoreRestrictions = "document.ignoreRestrictions";
    /// <summary>#1414 — view, save, or strip embedded files.</summary>
    public const string Attachments = "document.attachments";
    /// <summary>#1563 — save the attachment selected in the Attachments pane.</summary>
    public const string SaveAttachment = "document.saveAttachment";
    /// <summary>#1563 — save every attachment into a chosen folder.</summary>
    public const string SaveAllAttachments = "document.saveAllAttachments";
    /// <summary>#1563 — strip every embedded file from the open document (a pending edit).</summary>
    public const string RemoveAllAttachments = "document.removeAllAttachments";
    /// <summary>#1306 — stamp sequential Bates numbers on every page.</summary>
    public const string BatesNumbering = "document.batesNumbering";
    /// <summary>#1550 — write a smaller copy of the document.</summary>
    public const string ReduceFileSize = "document.reduceFileSize";
    public const string CombineDocuments = "document.combine";
    public const string SplitDocument = "document.split";

    public const string PreviousPage = "view.previousPage";
    public const string NextPage = "view.nextPage";
    public const string GoToPage = "view.goToPage";
    public const string GoBack = "view.goBack";
    public const string GoForward = "view.goForward";
    public const string ZoomIn = "view.zoomIn";
    public const string ZoomOut = "view.zoomOut";
    public const string ZoomActualSize = "view.zoomActualSize";
    public const string ZoomFitWidth = "view.zoomFitWidth";
    public const string ZoomFitPage = "view.zoomFitPage";
    public const string ToggleContinuousView = "view.toggleContinuous";
    /// <summary>#2313 — two pages side by side in the continuous view.</summary>
    public const string ToggleTwoPages = "view.toggleTwoPages";
    /// <summary>#2313 — in the two-page view, show the first page alone, as a book's cover.</summary>
    public const string ToggleCoverPage = "view.toggleCoverPage";
    public const string ToggleOutline = "view.toggleOutline";
    public const string ToggleThumbnails = "view.toggleThumbnails";
    /// <summary>#1563 — show or hide the Attachments pane.</summary>
    public const string ToggleAttachments = "view.toggleAttachments";
    public const string ToggleAnnotations = "view.toggleAnnotations";

    /// <summary>Show or hide COMMENT annotations (#1021).</summary>
    public const string ToggleCommentAnnotations = "view.toggleCommentAnnotations";

    /// <summary>Show or hide form fields and links (#1021).</summary>
    public const string ToggleFieldAndLinkAnnotations = "view.toggleFieldAndLinkAnnotations";

    /// <summary>Reveal annotations /F Hidden or NoView suppresses (#1021).</summary>
    public const string ToggleAnnotationAuditMode = "view.toggleAnnotationAuditMode";

    /// <summary>Also paint layer content other viewers paint across unbalanced form marked content (#2088).</summary>
    public const string ToggleExtendedContent = "view.toggleExtendedContent";

    /// <summary>Tint fillable form fields (#1021).</summary>
    public const string ToggleFormFieldHighlighting = "view.toggleFormFieldHighlighting";
    public const string ToggleClipboardHistory = "view.toggleClipboardHistory";

    /// <summary>Show or hide the optional second annotation-tools toolbar row (#1789).</summary>
    public const string ToggleAnnotationToolbar = "view.toggleAnnotationToolbar";

    /// <summary>Show or hide the floating annotation tool palette window (#1789).</summary>
    public const string ToggleAnnotationPalette = "view.toggleAnnotationPalette";

    public const string ToggleRedactionMode = "redaction.toggleMode";
    public const string ApplyRedaction = "redaction.apply";

    /// <summary>
    /// Mark the selected text as a pending redaction (the right-click menu's Redact Selection, #1659).
    /// It only queues the area, like a drawn rectangle; nothing is removed until it is applied.
    /// </summary>
    public const string MarkSelectionForRedaction = "redaction.markSelection";
    public const string ApplyAllRedactions = "redaction.applyAll";
    public const string ClearAllRedactions = "redaction.clearAll";
    public const string RemovePendingRedaction = "redaction.removePending";

    public const string ToggleFormAuthoring = "form.toggleAuthoring";
    public const string AutoDetectFields = "form.autoDetectFields";
    public const string SaveFlattenedFormCopy = "form.saveFlattenedCopy";
    public const string FillForm = "form.fillForm";
    public const string AddFormField = "form.addField";

    /// <summary>#1308 — apply a digital signature to the saved file.</summary>
    public const string SignDocument = "app.signDocument";

    // #1375 — controls that existed with no automation identity, so no scripting
    // surface could reach them.
    public const string Undo = "edit.undo";
    public const string Redo = "edit.redo";
    public const string Exit = "app.exit";

    /// <summary>
    /// The parameterised typewriter-colour command: takes any hex colour. Still
    /// the id the scripting and batch surfaces use to set an arbitrary colour,
    /// and the id on the Typewriter Text Color submenu itself. The eight PRESETS
    /// below each have their own id — see the note there.
    /// </summary>
    public const string TypewriterSetColor = "typewriter.setColor";

    // #1476 follow-up: one id PER COLOUR PRESET.
    //
    // Until now all eight swatches and all eight menu items carried
    // `typewriter.setColor`, and CommandAccessibility derives the accessible
    // NAME from the id's registry label — so a screen reader announced eight
    // identical "Set Typewriter Color" buttons with no way to tell which was
    // which. The visible affordance is a colour, which a screen reader cannot
    // read at all, so the name was the only signal and it carried no
    // information. That is an accessibility defect, not a naming preference.
    //
    // The generic id above is deliberately kept: it is the scripting entry
    // point for a colour that is not one of the eight, and it stays reachable
    // from the GUI on the submenu that hosts the presets.
    public const string TypewriterSetColorBlack = "typewriter.setColor.black";
    public const string TypewriterSetColorGray = "typewriter.setColor.gray";
    public const string TypewriterSetColorRed = "typewriter.setColor.red";
    public const string TypewriterSetColorOrange = "typewriter.setColor.orange";
    public const string TypewriterSetColorGreen = "typewriter.setColor.green";
    public const string TypewriterSetColorBlue = "typewriter.setColor.blue";
    public const string TypewriterSetColorPurple = "typewriter.setColor.purple";
    public const string TypewriterSetColorWhite = "typewriter.setColor.white";

    public const string TypewriterDiscardPendingEdits = "typewriter.discardPendingEdits";
    public const string TypewriterGoToNextPendingEdit = "typewriter.goToNextPendingEdit";
    public const string JumpToSearchMatch = "search.jumpToMatch";

    public const string RenderPage = "render.page";
    public const string ExtractText = "text.extract";
    public const string ShowLetters = "text.letters";
    public const string DocumentInfo = "document.info";
    public const string BatchWorkflow = "automation.batch";
    public const string AuditHiddenText = "audit.hiddenText";
    public const string OcrPage = "ocr.page";

    public const string RevealHiddenText = "tools.revealHiddenText";
    public const string RevealRasterizedHiddenText = "tools.revealRasterizedHiddenText";
    public const string VerifySignatures = "tools.verifySignatures";
    public const string MakeSearchable = "tools.makeSearchable";
}
