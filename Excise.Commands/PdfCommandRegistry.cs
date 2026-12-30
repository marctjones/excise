using System.Collections.ObjectModel;

namespace Excise.Core.Automation;

/// <summary>
/// Central metadata registry for excise semantic commands.
/// </summary>
public static class PdfCommandRegistry
{
    private static string NoRedactionMarks => Messages.NoAreasAreMarkedForRedaction;

    private static readonly IReadOnlyList<PdfCommandMetadata> Commands =
    [
        App(PdfCommandIds.Open, Messages.OpenPDF, Messages.OpenAPDFDocument, "Ctrl+O"),
        App(PdfCommandIds.OpenInNewTab, Messages.OpenInNewTab, Messages.OpenAPDFDocumentAsA, "Ctrl+T"),
        App(PdfCommandIds.Save, Messages.SaveDocument, Messages.SaveTheCurrentPDFDocument, "Ctrl+S", requiresDocument: true),
        App(PdfCommandIds.SaveAs, Messages.SaveAs, Messages.SaveTheCurrentDocumentToA, "Ctrl+Shift+S", requiresDocument: true),
        App(PdfCommandIds.SignDocument, Messages.SignDocument, Messages.ApplyADigitalSignatureToThe, requiresDocument: true),
        App(PdfCommandIds.Undo, Messages.Undo, Messages.UndoTheLastDocumentEdit, "Ctrl+Z", requiresDocument: true),
        App(PdfCommandIds.Redo, Messages.Redo, Messages.RedoTheLastUndoneEdit, "Ctrl+Y", requiresDocument: true),
        // #2456: Ctrl+Q is Quit on Linux (GNOME, KDE) and Exit in Acrobat Reader on Windows; Alt+F4 stays the OS's.
        App(PdfCommandIds.Exit, Messages.Exit, Messages.CloseExcise, "Ctrl+Q"),
        App(PdfCommandIds.TypewriterSetColor, Messages.SetTypewriterColor,
            Messages.SetTheTypewriterTextColourTakes, requiresDocument: true),
        // #1476 follow-up: one entry per colour preset, because
        // CommandAccessibility derives the accessible NAME from the label and
        // eight swatches sharing one label announce identically. The label is
        // what a screen reader reads; the menu keeps its short visible header.
        App(PdfCommandIds.TypewriterSetColorBlack, Messages.TypewriterTextColorBlack,
            Messages.SetTheTypewriterTextColourTo, requiresDocument: true),
        App(PdfCommandIds.TypewriterSetColorGray, Messages.TypewriterTextColorGray,
            Messages.SetTheTypewriterTextColourToGray555555, requiresDocument: true),
        App(PdfCommandIds.TypewriterSetColorRed, Messages.TypewriterTextColorRed,
            Messages.SetTheTypewriterTextColourToRedD0021B, requiresDocument: true),
        App(PdfCommandIds.TypewriterSetColorOrange, Messages.TypewriterTextColorOrange,
            Messages.SetTheTypewriterTextColourToOrangeF5A623, requiresDocument: true),
        App(PdfCommandIds.TypewriterSetColorGreen, Messages.TypewriterTextColorGreen,
            Messages.SetTheTypewriterTextColourToGreen2E7D32, requiresDocument: true),
        App(PdfCommandIds.TypewriterSetColorBlue, Messages.TypewriterTextColorBlue,
            Messages.SetTheTypewriterTextColourToBlue1565C0, requiresDocument: true),
        App(PdfCommandIds.TypewriterSetColorPurple, Messages.TypewriterTextColorPurple,
            Messages.SetTheTypewriterTextColourToPurple6A1B9A, requiresDocument: true),
        App(PdfCommandIds.TypewriterSetColorWhite, Messages.TypewriterTextColorWhite,
            Messages.SetTheTypewriterTextColourToWhiteFFFFFF, requiresDocument: true),
        App(PdfCommandIds.TypewriterDiscardPendingEdits, Messages.DiscardPendingTypewriterEdits,
            Messages.DiscardEveryUnappliedTypewriterEdit, requiresDocument: true),
        App(PdfCommandIds.TypewriterGoToNextPendingEdit, Messages.GoToNextPendingTypewriterEdit,
            Messages.MoveToTheNextUnappliedTypewriter, requiresDocument: true),
        App(PdfCommandIds.JumpToSearchMatch, Messages.JumpToSearchMatch,
            Messages.ScrollToASearchResult, requiresDocument: true),
        App(PdfCommandIds.CloseDocument, Messages.CloseDocument, Messages.CloseTheCurrentDocument, "Ctrl+W", requiresDocument: true),
        App(PdfCommandIds.Preferences, Messages.Preferences, Messages.OpenApplicationPreferences, "Ctrl+,"),
        // #2456: F1 is Help on Windows and GNOME; Ctrl+/ (also Ctrl+?, GNOME's key) lists the shortcuts.
        App(PdfCommandIds.KeyboardShortcuts, Messages.KeyboardShortcuts, Messages.ShowKeyboardShortcuts, "Ctrl+/"),
        App(PdfCommandIds.Documentation, Messages.ExciseHelp, Messages.ShowTheUserGuideTaskBy, "F1"),
        App(PdfCommandIds.About, Messages.AboutExcise, Messages.ShowExciseVersionAndLicenseInformation),

        Search(PdfCommandIds.SearchOpen, Messages.FindText, Messages.OpenTheSearchBarToFind, "Ctrl+F"),
        Search(PdfCommandIds.SearchFind, Messages.Find, Messages.SearchForTheEnteredText, "Enter"),
        Search(PdfCommandIds.SearchNext, Messages.FindNext, Messages.MoveToTheNextSearchResult, "F3"),
        Search(PdfCommandIds.SearchPrevious, Messages.FindPrevious, Messages.MoveToThePreviousSearchResult, "Shift+F3"),
        Search(PdfCommandIds.SearchClose, Messages.CloseSearch, Messages.CloseTheSearchBar, "Esc"),
        Search(PdfCommandIds.SearchUseSelection, Messages.UseSelectionForFind, Messages.SearchForTheSelectedText, "Ctrl+E"),

        Edit(PdfCommandIds.SelectTextMode, Messages.SelectTextMode, Messages.ToggleSelectTextMode),
        Edit(PdfCommandIds.CopyText, Messages.Copy, Messages.CopyTheSelectedTextNoteStamp, "Ctrl+C"),
        Edit(PdfCommandIds.CopyPageImage, Messages.CopyPageAsImage, Messages.CopyThePageToTheClipboard),
        Edit(PdfCommandIds.CopyAreaImage, Messages.CopyAreaAsImage, Messages.DragOverPartOfThePage),
        Edit(PdfCommandIds.SelectAll, Messages.SelectAll, Messages.SelectAllTextOnTheCurrent, "Ctrl+A"),
        // Not document-gated, unlike other Edit commands: Cut acts on whatever text box
        // is focused (e.g. Find), which works with no PDF open, else on the selected annotation.
        New(PdfCommandIds.Cut, Messages.Cut, Messages.CutTheFocusedTextFieldsSelection, "Edit", "Ctrl+X"),
        // Like Cut: the focused text box or form field, with or without a PDF open, else the page in view.
        New(PdfCommandIds.Paste, Messages.Paste, Messages.PasteTextIntoTheFocusedText, "Edit", "Ctrl+V"),
        Edit(PdfCommandIds.TypewriterMode, Messages.AddText, Messages.PlaceEditableTextThatSavesAs),
        Annotate(PdfCommandIds.AddHighlight, Messages.AddHighlightFromSelection, Messages.CreateAPDFHighlightAnnotationFrom),
        Annotate(PdfCommandIds.AddUnderline, Messages.AddUnderlineFromSelection, Messages.CreateAPDFUnderlineAnnotationFrom),
        Annotate(PdfCommandIds.AddStrikeOut, Messages.AddStrikethroughFromSelection, Messages.CreateAStrikethroughPDFStrikeOutAnnotation),
        Annotate(PdfCommandIds.AddSquiggly, Messages.AddSquigglyFromSelection, Messages.CreateAPDFSquigglyUnderlineAnnotation),
        Annotate(PdfCommandIds.ToggleHighlightMode, Messages.HighlightTool, Messages.ToggleHighlightMarkupModeSelectingText),
        Annotate(PdfCommandIds.ToggleUnderlineMode, Messages.UnderlineTool, Messages.ToggleUnderlineMarkupModeSelectingText),
        Annotate(PdfCommandIds.ToggleStrikeOutMode, Messages.StrikethroughTool, Messages.ToggleStrikethroughModeSelectingTextBecomes),
        Annotate(PdfCommandIds.ToggleSquigglyMode, Messages.SquigglyTool, Messages.ToggleSquigglyMarkupModeSelectingText),
        Annotate(PdfCommandIds.AddSquare, Messages.AddSquare, Messages.DrawAPDFSquareAnnotationOver),
        Annotate(PdfCommandIds.AddCircle, Messages.AddCircle, Messages.DrawAPDFCircleEllipseAnnotation),
        Annotate(PdfCommandIds.AddFreeText, Messages.AddTextBox, Messages.AddAPDFFreeTextAnnotation),
        Annotate(PdfCommandIds.AddStamp, Messages.AddStamp, Messages.PlaceAStandardPDFRubberStamp),
        Annotate(PdfCommandIds.AddImageStamp, Messages.AddImageStamp, Messages.PlaceAChosenImageAScanned),
        Annotate(PdfCommandIds.ToggleSquareMode, Messages.DrawSquare, Messages.ToggleSquareDrawingDraggingOnThe),
        Annotate(PdfCommandIds.ToggleCircleMode, Messages.DrawCircle, Messages.ToggleCircleDrawingDraggingOnThe),
        Annotate(PdfCommandIds.ToggleFreeTextMode, Messages.DrawTextBox, Messages.ToggleTextBoxDrawingDraggingOn),
        Annotate(PdfCommandIds.ToggleStampMode, Messages.DrawStamp, Messages.ToggleStampDrawingDraggingOnThe),
        Annotate(PdfCommandIds.ToggleImageStampMode, Messages.DrawImageStamp, Messages.ToggleImageStampDrawingDraggingOn),
        Annotate(PdfCommandIds.PlaceQuickMark, Messages.PlaceQuickMark, Messages.PlaceACheckMarkACross),
        Annotate(PdfCommandIds.PlaceSignature, Messages.PlaceMySignature, Messages.PlaceYourSavedSignaturePictureWith),
        Annotate(PdfCommandIds.PlaceInitials, Messages.PlaceMyInitials, Messages.PlaceThePictureOfYourInitials),
        New(PdfCommandIds.ManageSignatures, Messages.Signatures, Messages.PlaceRenameDeleteOrAddSaved, "Annotation"),
        Annotate(PdfCommandIds.MoveSignature, Messages.MoveOrResize, Messages.MoveOrResizeTheSignaturePicture),
        Annotate(PdfCommandIds.ToggleDrawMode, Messages.DrawInk, Messages.ToggleFreeFormDrawingEachStroke),
        Annotate(PdfCommandIds.ToggleLineMode, Messages.DrawLine, Messages.ToggleLineDrawingDraggingOnThe),
        Annotate(PdfCommandIds.ToggleArrowMode, Messages.DrawArrow, Messages.ToggleArrowDrawingDraggingOnThe),
        Annotate(PdfCommandIds.TogglePolygonMode, Messages.DrawPolygon, Messages.TogglePolygonDrawingEachClickPlants),
        Annotate(PdfCommandIds.TogglePolyLineMode, Messages.DrawPolyline, Messages.TogglePolylineDrawingEachClickPlants),
        Annotate(PdfCommandIds.AddStickyNote, Messages.AddStickyNote, Messages.CreateAStickyNoteAnnotation),
        Annotate(PdfCommandIds.DeleteAnnotation, Messages.DeleteAnnotation, Messages.DeleteTheAnnotationThatWasRight),
        Annotate(PdfCommandIds.EditStickyNote, Messages.EditStickyNote, Messages.ReopenTheRightClickedStickyNote),
        Annotate(PdfCommandIds.LockAnnotation, Messages.LockAnnotation, Messages.LockTheRightClickedAnnotationSo),
        Annotate(PdfCommandIds.UnlockAnnotation, Messages.UnlockAnnotation, Messages.UnlockTheRightClickedAnnotationSo),
        Annotate(PdfCommandIds.ToggleStickyNoteTool, Messages.PlaceStickyNote,
            Messages.ToggleClickToPlaceStickyNote),

        Document(PdfCommandIds.InsertPages, Messages.InsertPages, Messages.InsertAllOrSomePagesOf),
        Document(PdfCommandIds.InsertBlankPageBefore, Messages.InsertBlankPageBefore, Messages.InsertABlankPageTheSize),
        Document(PdfCommandIds.InsertBlankPageAfter, Messages.InsertBlankPageAfter, Messages.InsertABlankPageTheSizeOfThe),
        Document(PdfCommandIds.CropPages, Messages.CropPages, Messages.DragOverThePartOfThe),
        Document(PdfCommandIds.ExtractPages, Messages.ExtractPages, Messages.SaveTheSelectedPagesOrThe),
        Document(PdfCommandIds.MovePagesEarlier, Messages.MovePagesEarlier, Messages.MoveTheSelectedPagesOrThe),
        Document(PdfCommandIds.MovePagesLater, Messages.MovePagesLater, Messages.MoveTheSelectedPagesOrTheCurrentPage),
        Document(PdfCommandIds.MovePagesTo, Messages.MovePagesTo, Messages.MoveTheSelectedPagesOrTheCurrentPageToTheStart),
        Document(PdfCommandIds.RemovePages, Messages.RemovePages, Messages.RemoveTheSelectedPagesOrThe, isDestructive: true),
        Document(PdfCommandIds.RotateLeft, Messages.RotatePageLeft, Messages.RotateTheSelectedPagesOrThe, "Ctrl+L"),
        Document(PdfCommandIds.RotateRight, Messages.RotatePageRight, Messages.RotateTheSelectedPagesOrTheCurrentPage, "Ctrl+R"),
        Document(PdfCommandIds.Rotate180, Messages.RotatePage180Degrees, Messages.RotateTheSelectedPagesOrTheCurrentPage180DegreesThis),
        Document(PdfCommandIds.ExportCurrentPage, Messages.ExportCurrentPage, Messages.ExportTheCurrentPageAsAn),
        Document(PdfCommandIds.ExportAllPages, Messages.ExportAllPagesAsImages, Messages.ExportEveryPageAsImages),
        Document(PdfCommandIds.ExportComments, Messages.ExportComments, Messages.SaveTheCommentsWithoutThePDF),
        Document(PdfCommandIds.ExportFormData, Messages.ExportFormData, Messages.SaveTheAnswersInTheForm),
        Document(PdfCommandIds.ImportFormsData, Messages.ImportCommentsOrFormData, Messages.AddTheCommentsAndFillIn),
        Document(PdfCommandIds.DocumentProperties, Messages.DocumentProperties, Messages.ShowTheTitleAuthorPDFVersion),
        Document(PdfCommandIds.Print, Messages.Print, Messages.PrintTheCurrentDocument, "Ctrl+P"),
        Document(PdfCommandIds.PrintToPdf, Messages.PrintToPDF, Messages.SaveANewPDFThatHolds),
        Document(PdfCommandIds.EnforceRestrictions, Messages.EnforceDocumentRestrictions, Messages.RefusePrintingCopyingAndEditingThat),
        Document(PdfCommandIds.Security, Messages.DocumentSecurity, Messages.SetChangeOrRemovePasswordProtection),
        Document(PdfCommandIds.RemoveRestrictions, Messages.RemoveRestrictions, Messages.SaveACopyWithNoPassword),
        Document(PdfCommandIds.Attachments, Messages.Attachments, Messages.ShowTheAttachmentsPaneFilesEmbedded,
            disabledReason: Messages.ThereAreNoAttachmentsToShow),
        Document(PdfCommandIds.SaveAttachment, Messages.SaveAttachment, Messages.SaveTheSelectedEmbeddedFileTo),
        Document(PdfCommandIds.SaveAllAttachments, Messages.SaveAllAttachments, Messages.SaveEveryEmbeddedFileIntoA),
        Document(PdfCommandIds.RemoveAllAttachments, Messages.RemoveAllAttachments, Messages.StripTheDocumentsEmbeddedFilesSave, isDestructive: true),
        Document(PdfCommandIds.BatesNumbering, Messages.BatesNumbering, Messages.StampASequentialBatesNumberOn),
        Document(PdfCommandIds.ReduceFileSize, Messages.ReduceFileSize, Messages.WriteASmallerCopyOfThe,
            cliCommand: "optimize",
            parameters: [Param("input", "Source PDF file path.", "file", true), Param("output", "Output PDF path; must differ from the input.", "file", true), Param("preset", "lossless, high, standard, or screen.", "string")],
            resultFields: ["inputSizeBytes", "outputSizeBytes", "sizeRatio"]),
        Document(PdfCommandIds.CombineDocuments, "Combine Files", "Make one PDF from several PDFs and images, or from one image, preserving links, bookmarks, and form fields.",
            requiresDocument: false, cliCommand: "merge",
            parameters: [Param("input", "Source PDF file path. Repeat for multiple sources.", "file[]", true), Param("output", "Output PDF path.", "file", true)],
            resultFields: ["pageCount", "outputPath"]),
        Document(PdfCommandIds.SplitDocument, "Split Document", "Split the current document into multiple PDFs by page count, boundaries, or bookmarks.",
            cliCommand: "split",
            parameters: [Param("input", "Source PDF file path.", "file", true), Param("output", "Output folder.", "file", true), Param("every", "Pages per output file.", "integer"), Param("boundaries", "Comma-separated 1-based page numbers where new files start.", "string"), Param("bookmarks", "Split at root-level bookmark destinations.", "boolean"), Param("single", "One page per output file.", "boolean")],
            resultFields: ["fileCount", "outputPaths"]),

        View(PdfCommandIds.PreviousPage, Messages.PreviousPage, Messages.NavigateToThePreviousPage, Messages.PageUp),
        View(PdfCommandIds.NextPage, Messages.NextPage, Messages.NavigateToTheNextPage, Messages.PageDown),
        View(PdfCommandIds.GoToPage, Messages.GoToPage, Messages.NavigateToASpecificPage, "Ctrl+G", parameters: [Param("page", "1-based page number.", "integer", true)]),
        View(PdfCommandIds.GoBack, Messages.GoBack, Messages.ReturnToThePageBeforeThe, "Alt+Left"),
        View(PdfCommandIds.GoForward, Messages.GoForward, Messages.ReturnToThePageGoBack, "Alt+Right"),
        View(PdfCommandIds.BookmarkPage, Messages.BookmarkThisPage, Messages.BookmarkTheCurrentPageOrRemove, "Ctrl+D"),
        View(PdfCommandIds.ZoomIn, Messages.ZoomIn, Messages.IncreaseTheZoomLevel, "Ctrl++"),
        View(PdfCommandIds.ZoomOut, Messages.ZoomOut, Messages.DecreaseTheZoomLevel, "Ctrl+-"),
        // #2458: the Acrobat Reader and SumatraPDF keys. macOS keeps Preview's (CommandShortcutPolicy).
        View(PdfCommandIds.ZoomActualSize, Messages.ActualSize, Messages.ResetZoomToActualSize, "Ctrl+1"),
        View(PdfCommandIds.ZoomFitWidth, Messages.FitWidth, Messages.FitThePageToTheWindow, "Ctrl+2"),
        View(PdfCommandIds.ZoomFitPage, Messages.FitPage, Messages.FitTheWholePageInThe, "Ctrl+0"),
        View(PdfCommandIds.ToggleContinuousView, Messages.ContinuousScrollView, Messages.ToggleContinuousScrolling, "Ctrl+Shift+C"),
        View(PdfCommandIds.ToggleTwoPages, Messages.TwoPages, Messages.ShowTwoPagesSideBySide, null),
        View(PdfCommandIds.ToggleCoverPage, Messages.ShowCoverPageAlone, Messages.InTheTwoPageViewShow, null),
        View(PdfCommandIds.ToggleFullScreen, Messages.FullScreen, Messages.ShowOnlyThePageFillingThe, "F11"),
        View(PdfCommandIds.ToggleDarkPages, Messages.DarkPages, Messages.ShowPagesAsLightTextOn, null),
        View(PdfCommandIds.RotateViewLeft, Messages.RotateViewLeft, Messages.ShowEveryPageTurned90Degrees, "Ctrl+Shift+L"),
        View(PdfCommandIds.RotateViewRight, Messages.RotateViewRight, Messages.ShowEveryPageTurned90DegreesToThe, "Ctrl+Shift+R"),
        View(PdfCommandIds.ResetViewRotation, Messages.ResetViewRotation, Messages.ShowThePagesTheWayUp, null),
        View(PdfCommandIds.ToggleSidebar, Messages.Sidebar, Messages.ShowOrHideTheSidebar, null),
        View(PdfCommandIds.ToggleThumbnails, Messages.Thumbnails, Messages.ShowPageThumbnailsInTheSidebar, "Ctrl+Shift+T"),
        View(PdfCommandIds.ToggleOutline, Messages.Outline, Messages.ShowTheDocumentsOutlineInThe, "Ctrl+Shift+O"),
        View(PdfCommandIds.ToggleBookmarks, Messages.Bookmarks, Messages.ShowYourBookmarksInTheSidebar, null,
            disabledReason: Messages.YouHaveNotBookmarkedAPage),
        View(PdfCommandIds.ToggleComments, Messages.Comments, Messages.ShowTheDocumentsCommentsInThe, null),
        View(PdfCommandIds.ToggleAttachments, Messages.Attachments, Messages.ShowTheFilesEmbeddedInThe, null),
        View(PdfCommandIds.ToggleCopyHistory, Messages.CopyHistory, Messages.ShowTheTextCopiedFromThis, null),
        View(PdfCommandIds.ToggleAssistant, Messages.Assistant, Messages.ShowTheAssistantWhichAnswersQuestions, null),
        View(PdfCommandIds.ToggleAnnotations, Messages.ShowAnnotations,
            Messages.ShowOrHideThePagesAnnotations, null),
        View(PdfCommandIds.ToggleCommentAnnotations, Messages.ShowComments,
            Messages.ShowOrHideCommentAnnotationsNotes, null),
        View(PdfCommandIds.ToggleFieldAndLinkAnnotations, Messages.ShowFormFieldsAndLinks,
            Messages.ShowOrHideFormFieldsAnd, null),
        View(PdfCommandIds.ToggleAnnotationAuditMode, Messages.RevealHiddenAnnotationsAudit,
            Messages.DrawAnnotationsTheFileMarksHidden, null),
        View(PdfCommandIds.ToggleExtendedContent, Messages.ShowExtendedLayerContent,
            Messages.AlsoShowLayerContentThatSome, null),
        View(PdfCommandIds.ToggleFormFieldHighlighting, Messages.HighlightFormFields,
            Messages.TintFillableFieldsSoTheyAre, null),
        View(PdfCommandIds.ToggleAnnotationToolbar, Messages.AnnotationToolbar,
            Messages.ShowOrHideASecondToolbar, null),
        View(PdfCommandIds.ToggleFormsToolbar, Messages.FormsToolbar,
            Messages.ShowOrHideAToolbarRow, null),

        Redaction(PdfCommandIds.ToggleRedactionMode, Messages.RedactionMode, Messages.ToggleRedactionMode, disabledReason: Messages.OpenAPDFFirst),
        Redaction(PdfCommandIds.ApplyRedaction, Messages.ApplyRedaction, Messages.ApplyTheCurrentRedactionSelection, "Enter", isDestructive: true, isSecuritySensitive: true),
        Redaction(PdfCommandIds.MarkSelectionForRedaction, Messages.MarkSelectionForRedaction, Messages.MarkTheSelectedTextAsA),
        Redaction(PdfCommandIds.MarkAllMatches, Messages.MarkAllForRedaction, Messages.ListEveryMatchOfTheSearched,
            disabledReason: Messages.SearchForTheTextFirst),
        Redaction(PdfCommandIds.MarkMatch, Messages.MarkForRedaction, Messages.MarkThisSearchResultAsA),
        Redaction(PdfCommandIds.ApplyAllRedactions, Messages.ApplyRedactions, Messages.RemoveTheContentUnderEveryMarked, isDestructive: true, isSecuritySensitive: true,
            disabledReason: NoRedactionMarks),
        Redaction(PdfCommandIds.ClearAllRedactions, Messages.ClearAllRedactions, Messages.ClearPendingRedactionsWithoutChangingThe, disabledReason: NoRedactionMarks),
        Redaction(PdfCommandIds.RemovePendingRedaction, Messages.RemovePendingRedaction, Messages.RemoveOnePendingRedactionFromThe),

        Form(PdfCommandIds.ToggleFormAuthoring, Messages.FormAuthoringMode, Messages.ToggleFormAuthoringMode),
        Form(PdfCommandIds.AutoDetectFields, Messages.AutoDetectFormFields, Messages.AddLikelyFormFieldsFromVisible),
        Form(PdfCommandIds.SaveFlattenedFormCopy, Messages.SaveFlattenedCopy, Messages.SaveACopyWhereFormValues, cliCommand: "fill-form --flatten",
            disabledReason: "There are no form fields or signature pictures to fix in place."),
        Form(PdfCommandIds.FillForm, "Fill Form", "Set AcroForm field values and save.", cliCommand: "fill-form",
            parameters: [Param("field", "Field assignment in FullName=Value form.", "string[]", true), Param("flatten", "Bake values into page content.", "boolean")],
            resultFields: ["updatedFieldCount", "outputPath"]),
        Form(PdfCommandIds.AddFormField, "Add Form Field", "Add a new AcroForm field.", cliCommand: "add-field",
            parameters: [Param("type", "Field type.", "string", true), Param("name", "Full field name.", "string", true), Param("rect", "Field rectangle in PDF points.", "rectangle", true)],
            resultFields: ["fieldName", "fieldType", "outputPath"]),

        Cli(PdfCommandIds.DocumentInfo, "Document Info", "Show PDF document information.", "info",
            parameters: [Param("file", "PDF file to inspect.", "file", true)], resultFields: ["version", "pageCount", "metadata"]),
        Cli(PdfCommandIds.ExtractText, "Extract Text", "Extract text from a PDF.", "text",
            parameters: [Param("file", "PDF file.", "file", true), Param("page", "Optional page number.", "integer"),
                Param("ignorePermissions", "Override the document's /P copy/extract restriction (#642).", "boolean"),
                Param("forAccessibility", "Invoke the /P bit 10 extract-for-accessibility carve-out (#642).", "boolean")],
            resultFields: ["text"]),
        Cli(PdfCommandIds.ShowLetters, "Show Letters", "Show extracted letters with positions.", "letters",
            parameters: [Param("file", "PDF file.", "file", true), Param("page", "Page number.", "integer"),
                Param("ignorePermissions", "Override the document's /P copy/extract restriction (#642).", "boolean"),
                Param("forAccessibility", "Invoke the /P bit 10 extract-for-accessibility carve-out (#642).", "boolean")],
            resultFields: ["letters"]),
        Cli(PdfCommandIds.RenderPage, "Render Page", "Render a PDF page to a PNG image.", "render", requiresDocument: true,
            parameters: [Param("file", "PDF file.", "file", true), Param("output", "Output PNG path.", "file", true), Param("page", "Page number.", "integer"),
                Param("ignorePermissions", "Override the document's /P copy/extract restriction (#642).", "boolean")],
            resultFields: ["outputPath", "width", "height"]),
        Cli(PdfCommandIds.BatchWorkflow, "Run Automation Batch", "Run a JSON automation workflow with structured progress and report output.", "batch",
            parameters: [Param("workflow", "Workflow JSON file.", "file", true), Param("output", "Optional report JSON path.", "file")],
            resultFields: ["overallStatus", "steps"]),
        Redaction(PdfCommandIds.AuditHiddenText, "Audit Hidden Text", "Find hidden or covered text that can indicate failed visual-only redaction.", cliCommand: "audit", isSecuritySensitive: true),

        Tool(PdfCommandIds.ReviewHiddenContent, "Review Hidden Content", "List what the document holds and does not show: text, fields, layers, attachments, scripts and details.", isSecuritySensitive: true),
        Tool(PdfCommandIds.ReviewRedactions, "Review Redactions", "Step through the document's black boxes and redaction marks, and see what can still be read.", isSecuritySensitive: true),
        Tool(PdfCommandIds.InvoiceData, "Invoice Data", "Show the invoice data attached to a Factur-X or ZUGFeRD file, and where the page differs."),
        Tool(PdfCommandIds.RevealHiddenText, "Reveal Hidden Text", "Show text that is present in the PDF but visually covered.", isSecuritySensitive: true),
        Tool(PdfCommandIds.VerifySignatures, "Check Certificate Signatures", "Check the certificate signatures in the current document.", isSecuritySensitive: true,
            disabledReason: "There are no digital signatures to verify."),
        New(PdfCommandIds.ManageCertificates, "Certificates", "Make a certificate to sign with, share it, and choose whose certificates to trust.", "Tools"),
    ];

    private static readonly IReadOnlyDictionary<string, PdfCommandMetadata> ById =
        new ReadOnlyDictionary<string, PdfCommandMetadata>(
            Commands.ToDictionary(command => command.Id, StringComparer.Ordinal));

    public static IReadOnlyList<PdfCommandMetadata> All => Commands;

    public static PdfCommandMetadata Get(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return ById.TryGetValue(id, out var command)
            ? command
            : throw new KeyNotFoundException($"Unknown excise command id '{id}'.");
    }

    public static bool TryGet(string id, out PdfCommandMetadata command)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return ById.TryGetValue(id, out command!);
    }

    public static IReadOnlyList<PdfCommandMetadata> ForCliCommand(string cliCommand)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cliCommand);
        return Commands
            .Where(command => string.Equals(command.CliCommand, cliCommand, StringComparison.Ordinal))
            .ToArray();
    }

    private static PdfCommandMetadata App(string id, string label, string description, string? shortcut = null, bool requiresDocument = false)
        => New(id, label, description, "Application", shortcut, requiresDocument: requiresDocument);

    private static PdfCommandMetadata Search(string id, string label, string description, string? shortcut = null)
        => New(id, label, description, "Search", shortcut, requiresDocument: true, disabledReason: "Open a PDF before using search.");

    private static PdfCommandMetadata Edit(string id, string label, string description, string? shortcut = null)
        => New(id, label, description, "Edit", shortcut, requiresDocument: true);

    private static PdfCommandMetadata Annotate(string id, string label, string description)
        => New(id, label, description, "Annotation", requiresDocument: true);

    private static PdfCommandMetadata Document(
        string id,
        string label,
        string description,
        string? shortcut = null,
        bool isDestructive = false,
        bool requiresDocument = true,
        string? cliCommand = null,
        string? disabledReason = null,
        IReadOnlyList<PdfCommandParameterMetadata>? parameters = null,
        IReadOnlyList<string>? resultFields = null)
        => New(id, label, description, "Document", shortcut, cliCommand, requiresDocument: requiresDocument, isDestructive: isDestructive,
            disabledReason: disabledReason, parameters: parameters, resultFields: resultFields);

    private static PdfCommandMetadata View(string id, string label, string description, string? shortcut = null, IReadOnlyList<PdfCommandParameterMetadata>? parameters = null, string? disabledReason = null)
        => New(id, label, description, "View", shortcut, requiresDocument: true, parameters: parameters, disabledReason: disabledReason);

    private static PdfCommandMetadata Redaction(
        string id,
        string label,
        string description,
        string? shortcut = null,
        string? cliCommand = null,
        bool isDestructive = false,
        bool isSecuritySensitive = false,
        string disabledReason = "Open a PDF and enter redaction mode before applying redactions.")
        => New(id, label, description, "Redaction", shortcut, cliCommand, requiresDocument: true,
            isDestructive: isDestructive,
            isSecuritySensitive: isSecuritySensitive,
            disabledReason: disabledReason);

    private static PdfCommandMetadata Form(
        string id,
        string label,
        string description,
        string? cliCommand = null,
        string? disabledReason = null,
        IReadOnlyList<PdfCommandParameterMetadata>? parameters = null,
        IReadOnlyList<string>? resultFields = null)
        => New(id, label, description, "Forms", cliCommand: cliCommand, requiresDocument: true, disabledReason: disabledReason,
            parameters: parameters, resultFields: resultFields);

    private static PdfCommandMetadata Tool(string id, string label, string description, bool isSecuritySensitive = false, string? disabledReason = null)
        => New(id, label, description, "Tools", requiresDocument: true, isSecuritySensitive: isSecuritySensitive, disabledReason: disabledReason);

    private static PdfCommandMetadata Cli(
        string id,
        string label,
        string description,
        string cliCommand,
        bool requiresDocument = false,
        IReadOnlyList<PdfCommandParameterMetadata>? parameters = null,
        IReadOnlyList<string>? resultFields = null)
        => New(id, label, description, "CLI", cliCommand: cliCommand, requiresDocument: requiresDocument,
            parameters: parameters, resultFields: resultFields);

    private static PdfCommandMetadata New(
        string id,
        string label,
        string description,
        string category,
        string? shortcut = null,
        string? cliCommand = null,
        bool requiresDocument = false,
        bool isDestructive = false,
        bool isSecuritySensitive = false,
        string? disabledReason = null,
        IReadOnlyList<PdfCommandParameterMetadata>? parameters = null,
        IReadOnlyList<string>? resultFields = null)
        => new(
            id,
            label,
            description,
            category,
            shortcut,
            cliCommand,
            requiresDocument,
            isDestructive,
            isSecuritySensitive,
            disabledReason,
            parameters,
            resultFields);

    private static PdfCommandParameterMetadata Param(string name, string description, string type, bool required = false)
        => new(name, description, type, required);
}
