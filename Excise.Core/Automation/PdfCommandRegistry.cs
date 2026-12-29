using System.Collections.ObjectModel;

namespace Excise.Core.Automation;

/// <summary>
/// Central metadata registry for excise semantic commands.
/// </summary>
public static class PdfCommandRegistry
{
    private const string NoRedactionMarks = "No areas are marked for redaction.";

    private static readonly IReadOnlyList<PdfCommandMetadata> Commands =
    [
        App(PdfCommandIds.Open, "Open PDF", "Open a PDF document.", "Ctrl+O"),
        App(PdfCommandIds.OpenInNewTab, "Open in New Tab", "Open a PDF document as a new tab of this window.", "Ctrl+T"),
        App(PdfCommandIds.Save, "Save Document", "Save the current PDF document.", "Ctrl+S", requiresDocument: true),
        App(PdfCommandIds.SaveAs, "Save As", "Save the current document to a new PDF file.", "Ctrl+Shift+S", requiresDocument: true),
        App(PdfCommandIds.SignDocument, "Sign Document", "Apply a digital signature to the saved file using a PKCS#12 certificate (#1308). Signs the file on disk and refuses while edits are unsaved, because a full rewrite invalidates a signature.", requiresDocument: true),
        App(PdfCommandIds.Undo, "Undo", "Undo the last document edit.", "Ctrl+Z", requiresDocument: true),
        App(PdfCommandIds.Redo, "Redo", "Redo the last undone edit.", "Ctrl+Y", requiresDocument: true),
        // #2456: Ctrl+Q is Quit on Linux (GNOME, KDE) and Exit in Acrobat Reader on Windows; Alt+F4 stays the OS's.
        App(PdfCommandIds.Exit, "Exit", "Close excise.", "Ctrl+Q"),
        App(PdfCommandIds.TypewriterSetColor, "Set Typewriter Color",
            "Set the typewriter text colour. Takes the colour as a hex value, e.g. #000000.", requiresDocument: true),
        // #1476 follow-up: one entry per colour preset, because
        // CommandAccessibility derives the accessible NAME from the label and
        // eight swatches sharing one label announce identically. The label is
        // what a screen reader reads; the menu keeps its short visible header.
        App(PdfCommandIds.TypewriterSetColorBlack, "Typewriter Text Color: Black",
            "Set the typewriter text colour to black (#000000).", requiresDocument: true),
        App(PdfCommandIds.TypewriterSetColorGray, "Typewriter Text Color: Gray",
            "Set the typewriter text colour to gray (#555555).", requiresDocument: true),
        App(PdfCommandIds.TypewriterSetColorRed, "Typewriter Text Color: Red",
            "Set the typewriter text colour to red (#D0021B).", requiresDocument: true),
        App(PdfCommandIds.TypewriterSetColorOrange, "Typewriter Text Color: Orange",
            "Set the typewriter text colour to orange (#F5A623).", requiresDocument: true),
        App(PdfCommandIds.TypewriterSetColorGreen, "Typewriter Text Color: Green",
            "Set the typewriter text colour to green (#2E7D32).", requiresDocument: true),
        App(PdfCommandIds.TypewriterSetColorBlue, "Typewriter Text Color: Blue",
            "Set the typewriter text colour to blue (#1565C0).", requiresDocument: true),
        App(PdfCommandIds.TypewriterSetColorPurple, "Typewriter Text Color: Purple",
            "Set the typewriter text colour to purple (#6A1B9A).", requiresDocument: true),
        App(PdfCommandIds.TypewriterSetColorWhite, "Typewriter Text Color: White",
            "Set the typewriter text colour to white (#FFFFFF).", requiresDocument: true),
        App(PdfCommandIds.TypewriterDiscardPendingEdits, "Discard Pending Typewriter Edits",
            "Discard every unapplied typewriter edit.", requiresDocument: true),
        App(PdfCommandIds.TypewriterGoToNextPendingEdit, "Go To Next Pending Typewriter Edit",
            "Move to the next unapplied typewriter edit.", requiresDocument: true),
        App(PdfCommandIds.JumpToSearchMatch, "Jump To Search Match",
            "Scroll to a search result.", requiresDocument: true),
        App(PdfCommandIds.CloseDocument, "Close Document", "Close the current document.", "Ctrl+W", requiresDocument: true),
        App(PdfCommandIds.Preferences, "Preferences", "Open application preferences.", "Ctrl+,"),
        // #2456: F1 is Help on Windows and GNOME; Ctrl+/ (also Ctrl+?, GNOME's key) lists the shortcuts.
        App(PdfCommandIds.KeyboardShortcuts, "Keyboard Shortcuts", "Show keyboard shortcuts.", "Ctrl+/"),
        App(PdfCommandIds.Documentation, "Excise Help", "Show the user guide, task by task. It is part of the app and needs no internet.", "F1"),
        App(PdfCommandIds.About, "About excise", "Show excise version and license information."),

        Search(PdfCommandIds.SearchOpen, "Find Text", "Open the search bar to find text in the document.", "Ctrl+F"),
        Search(PdfCommandIds.SearchFind, "Find", "Search for the entered text.", "Enter"),
        Search(PdfCommandIds.SearchNext, "Find Next", "Move to the next search result.", "F3"),
        Search(PdfCommandIds.SearchPrevious, "Find Previous", "Move to the previous search result.", "Shift+F3"),
        Search(PdfCommandIds.SearchClose, "Close Search", "Close the search bar.", "Esc"),
        Search(PdfCommandIds.SearchUseSelection, "Use Selection for Find", "Search for the selected text.", "Ctrl+E"),

        Edit(PdfCommandIds.SelectTextMode, "Select Text Mode", "Toggle select-text mode."),
        Edit(PdfCommandIds.CopyText, "Copy", "Copy the selected text, note, stamp, signature or shape to the clipboard.", "Ctrl+C"),
        Edit(PdfCommandIds.CopyPageImage, "Copy Page as Image", "Copy the page to the clipboard as a picture, with no text behind it."),
        Edit(PdfCommandIds.CopyAreaImage, "Copy Area as Image", "Drag over part of the page to copy it to the clipboard as a picture, with no text behind it."),
        Edit(PdfCommandIds.SelectAll, "Select All", "Select all text on the current page.", "Ctrl+A"),
        // Not document-gated, unlike other Edit commands: Cut acts on whatever text box
        // is focused (e.g. Find), which works with no PDF open, else on the selected annotation.
        New(PdfCommandIds.Cut, "Cut", "Cut the focused text field's selection, or the selected note, stamp, signature or shape, to the clipboard.", "Edit", "Ctrl+X"),
        // Like Cut: the focused text box or form field, with or without a PDF open, else the page in view.
        New(PdfCommandIds.Paste, "Paste", "Paste text into the focused text field, or a copied note, stamp, signature or shape onto the page.", "Edit", "Ctrl+V"),
        Edit(PdfCommandIds.TypewriterMode, "Add Text", "Place editable text that saves as page content."),
        Annotate(PdfCommandIds.AddHighlight, "Add Highlight From Selection", "Create a PDF highlight annotation from the current text selection."),
        Annotate(PdfCommandIds.AddUnderline, "Add Underline From Selection", "Create a PDF underline annotation from the current text selection."),
        Annotate(PdfCommandIds.AddStrikeOut, "Add Strikethrough From Selection", "Create a strikethrough (PDF StrikeOut) annotation from the current text selection."),
        Annotate(PdfCommandIds.AddSquiggly, "Add Squiggly From Selection", "Create a PDF squiggly-underline annotation from the current text selection."),
        Annotate(PdfCommandIds.ToggleHighlightMode, "Highlight Tool", "Toggle highlight-markup mode; selecting text becomes a Highlight the instant the selection finishes."),
        Annotate(PdfCommandIds.ToggleUnderlineMode, "Underline Tool", "Toggle underline-markup mode; selecting text becomes an Underline the instant the selection finishes."),
        Annotate(PdfCommandIds.ToggleStrikeOutMode, "Strikethrough Tool", "Toggle strikethrough mode; selecting text becomes a strikethrough the instant the selection finishes."),
        Annotate(PdfCommandIds.ToggleSquigglyMode, "Squiggly Tool", "Toggle squiggly-markup mode; selecting text becomes a Squiggly-underline the instant the selection finishes."),
        Annotate(PdfCommandIds.AddSquare, "Add Square", "Draw a PDF square annotation over the region dragged on the page."),
        Annotate(PdfCommandIds.AddCircle, "Add Circle", "Draw a PDF circle (ellipse) annotation over the region dragged on the page."),
        Annotate(PdfCommandIds.AddFreeText, "Add Text Box", "Add a PDF free-text annotation containing typed text, sized to the region dragged on the page."),
        Annotate(PdfCommandIds.AddStamp, "Add Stamp", "Place a standard PDF rubber stamp (Confidential, Draft, Approved, ...) over the region dragged on the page."),
        Annotate(PdfCommandIds.AddImageStamp, "Add Image Stamp", "Place a chosen image — a scanned signature or logo — as a PDF stamp over the region dragged on the page."),
        Annotate(PdfCommandIds.ToggleSquareMode, "Draw Square", "Toggle square drawing; dragging on the page becomes a Square annotation."),
        Annotate(PdfCommandIds.ToggleCircleMode, "Draw Circle", "Toggle circle drawing; dragging on the page becomes a Circle (ellipse) annotation."),
        Annotate(PdfCommandIds.ToggleFreeTextMode, "Draw Text Box", "Toggle text-box drawing; dragging on the page, then a text prompt, becomes a FreeText annotation."),
        Annotate(PdfCommandIds.ToggleStampMode, "Draw Stamp", "Toggle stamp drawing; dragging on the page places the selected preset stamp."),
        Annotate(PdfCommandIds.ToggleImageStampMode, "Draw Image Stamp", "Toggle image-stamp drawing; dragging on the page, then an image-file prompt, places the chosen image."),
        Annotate(PdfCommandIds.PlaceQuickMark, "Place Quick Mark", "Place a check mark, a cross, a dot or today's date with a click. The tool stays on for more until Escape."),
        Annotate(PdfCommandIds.PlaceSignature, "Place My Signature", "Place your saved signature picture with a click. The first time, draw, type or import it. It is not a certificate signature."),
        Annotate(PdfCommandIds.PlaceInitials, "Place My Initials", "Place the picture of your initials with a click. The first time, draw, type or import it."),
        New(PdfCommandIds.ManageSignatures, "Signatures", "Place, rename, delete or add saved signature pictures, and choose the usual one.", "Annotation"),
        Annotate(PdfCommandIds.MoveSignature, "Move or Resize", "Move or resize the signature picture that was right-clicked. Undoable."),
        Annotate(PdfCommandIds.ToggleDrawMode, "Draw (Ink)", "Toggle free-form drawing; each stroke drawn on the page becomes an Ink annotation."),
        Annotate(PdfCommandIds.ToggleLineMode, "Draw Line", "Toggle line drawing; dragging on the page becomes a straight Line annotation."),
        Annotate(PdfCommandIds.ToggleArrowMode, "Draw Arrow", "Toggle arrow drawing; dragging on the page becomes a Line annotation with an arrowhead at the end."),
        Annotate(PdfCommandIds.TogglePolygonMode, "Draw Polygon", "Toggle polygon drawing; each click plants a vertex and double-click or Enter closes the shape."),
        Annotate(PdfCommandIds.TogglePolyLineMode, "Draw Polyline", "Toggle polyline drawing; each click plants a vertex and double-click or Enter ends the open path."),
        Annotate(PdfCommandIds.AddStickyNote, "Add Sticky Note", "Create a sticky-note annotation."),
        Annotate(PdfCommandIds.DeleteAnnotation, "Delete Annotation", "Delete the annotation that was right-clicked. Undoable."),
        Annotate(PdfCommandIds.EditStickyNote, "Edit Sticky Note", "Reopen the right-clicked sticky note for editing."),
        Annotate(PdfCommandIds.LockAnnotation, "Lock Annotation", "Lock the right-clicked annotation so it cannot be moved, changed or deleted. Undoable."),
        Annotate(PdfCommandIds.UnlockAnnotation, "Unlock Annotation", "Unlock the right-clicked annotation so it can be moved, changed and deleted. Undoable."),
        Annotate(PdfCommandIds.ToggleStickyNoteTool, "Place Sticky Note",
            "Toggle click-to-place sticky-note mode: click the page to plant a note there and start typing."),

        Document(PdfCommandIds.InsertPages, "Insert Pages", "Insert all or some pages of another PDF, or images as pages, before or after the current page, or at the end."),
        Document(PdfCommandIds.InsertBlankPageBefore, "Insert Blank Page Before", "Insert a blank page, the size of the current page, before the current page or the first selected page."),
        Document(PdfCommandIds.InsertBlankPageAfter, "Insert Blank Page After", "Insert a blank page, the size of the current page, after the current page or the last selected page."),
        Document(PdfCommandIds.CropPages, "Crop Pages", "Drag over the part of the page to keep, then choose this page, the selected pages or all pages. Cropping hides the rest of the page; it stays in the file."),
        Document(PdfCommandIds.ExtractPages, "Extract Pages", "Save the selected pages, or the current page, as a new PDF."),
        Document(PdfCommandIds.MovePagesEarlier, "Move Pages Earlier", "Move the selected pages, or the current page, one position earlier."),
        Document(PdfCommandIds.MovePagesLater, "Move Pages Later", "Move the selected pages, or the current page, one position later."),
        Document(PdfCommandIds.MovePagesTo, "Move Pages To", "Move the selected pages, or the current page, to the start, the end, or before or after a page you name."),
        Document(PdfCommandIds.RemovePages, "Remove Pages", "Remove the selected pages, or the current page, from the document.", isDestructive: true),
        Document(PdfCommandIds.RotateLeft, "Rotate Page Left", "Rotate the selected pages, or the current page, 90 degrees counter-clockwise. This changes the document; Rotate View does not.", "Ctrl+L"),
        Document(PdfCommandIds.RotateRight, "Rotate Page Right", "Rotate the selected pages, or the current page, 90 degrees clockwise. This changes the document; Rotate View does not.", "Ctrl+R"),
        Document(PdfCommandIds.Rotate180, "Rotate Page 180 Degrees", "Rotate the selected pages, or the current page, 180 degrees. This changes the document; Rotate View does not."),
        Document(PdfCommandIds.ExportCurrentPage, "Export Current Page", "Export the current page as an image."),
        Document(PdfCommandIds.ExportAllPages, "Export All Pages as Images", "Export every page as images."),
        Document(PdfCommandIds.ExportComments, "Export Comments", "Save the comments, without the PDF, as an FDF or XFDF file that other PDF programs can import."),
        Document(PdfCommandIds.ExportFormData, "Export Form Data", "Save the answers in the form, without the PDF, as an FDF or XFDF file that other PDF programs can import."),
        Document(PdfCommandIds.ImportFormsData, "Import Comments or Form Data", "Add the comments and fill in the answers from an FDF or XFDF file. Undoable."),
        Document(PdfCommandIds.DocumentProperties, "Document Properties", "Show the title, author, PDF version, page size, security and other properties; edit the title, author, subject and keywords."),
        Document(PdfCommandIds.Print, "Print", "Print the current document.", "Ctrl+P"),
        Document(PdfCommandIds.PrintToPdf, "Print to PDF", "Save a new PDF that holds only what would be on paper: no covered or invisible text, bookmarks, links or attachments."),
        Document(PdfCommandIds.EnforceRestrictions, "Enforce Document Restrictions", "Refuse printing, copying and editing that the document's author restricted, for this session. Off by default; Preferences sets the default."),
        Document(PdfCommandIds.Security, "Document Security", "Set, change, or remove password protection on the document (AES-256 or AES-128)."),
        Document(PdfCommandIds.RemoveRestrictions, "Remove Restrictions", "Save a copy with no password that allows printing, copying and editing."),
        Document(PdfCommandIds.Attachments, "Attachments", "Show the Attachments pane: files embedded in the document, which can be saved to disk or stripped.",
            disabledReason: "There are no attachments to show."),
        Document(PdfCommandIds.SaveAttachment, "Save Attachment", "Save the selected embedded file to a location you choose."),
        Document(PdfCommandIds.SaveAllAttachments, "Save All Attachments", "Save every embedded file into a folder you choose."),
        Document(PdfCommandIds.RemoveAllAttachments, "Remove All Attachments", "Strip the document's embedded files; save afterwards to keep the change.", isDestructive: true),
        Document(PdfCommandIds.BatesNumbering, "Bates Numbering", "Stamp a sequential Bates number on every page of the open document."),
        Document(PdfCommandIds.ReduceFileSize, "Reduce File Size", "Write a smaller copy of the document: recompress, deduplicate, and optionally downsample images. The original is never overwritten.",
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

        View(PdfCommandIds.PreviousPage, "Previous Page", "Navigate to the previous page.", "Page Up"),
        View(PdfCommandIds.NextPage, "Next Page", "Navigate to the next page.", "Page Down"),
        View(PdfCommandIds.GoToPage, "Go To Page", "Navigate to a specific page.", "Ctrl+G", parameters: [Param("page", "1-based page number.", "integer", true)]),
        View(PdfCommandIds.GoBack, "Go Back", "Return to the page before the last link, outline entry or typed page.", "Alt+Left"),
        View(PdfCommandIds.GoForward, "Go Forward", "Return to the page Go Back left.", "Alt+Right"),
        View(PdfCommandIds.BookmarkPage, "Bookmark This Page", "Bookmark the current page, or remove its bookmark. Bookmarks are kept by Excise, not written into the PDF.", "Ctrl+D"),
        View(PdfCommandIds.ZoomIn, "Zoom In", "Increase the zoom level.", "Ctrl++"),
        View(PdfCommandIds.ZoomOut, "Zoom Out", "Decrease the zoom level.", "Ctrl+-"),
        // #2458: the Acrobat Reader and SumatraPDF keys. macOS keeps Preview's (CommandShortcutPolicy).
        View(PdfCommandIds.ZoomActualSize, "Actual Size", "Reset zoom to actual size.", "Ctrl+1"),
        View(PdfCommandIds.ZoomFitWidth, "Fit Width", "Fit the page to the window width.", "Ctrl+2"),
        View(PdfCommandIds.ZoomFitPage, "Fit Page", "Fit the whole page in the window.", "Ctrl+0"),
        View(PdfCommandIds.ToggleContinuousView, "Continuous Scroll View", "Toggle continuous scrolling.", "Ctrl+Shift+C"),
        View(PdfCommandIds.ToggleTwoPages, "Two Pages", "Show two pages side by side; turns on continuous scrolling.", null),
        View(PdfCommandIds.ToggleCoverPage, "Show Cover Page Alone", "In the two-page view, show the first page by itself, as a book's cover.", null),
        View(PdfCommandIds.ToggleFullScreen, "Full Screen", "Show only the page, filling the screen. Esc leaves it.", "F11"),
        View(PdfCommandIds.ToggleDarkPages, "Dark Pages", "Show pages as light text on dark. Photos keep their colours; printing and the file are not changed.", null),
        View(PdfCommandIds.RotateViewLeft, "Rotate View Left", "Show every page turned 90 degrees to the left. Only the view turns; the document is not changed.", "Ctrl+Shift+L"),
        View(PdfCommandIds.RotateViewRight, "Rotate View Right", "Show every page turned 90 degrees to the right. Only the view turns; the document is not changed.", "Ctrl+Shift+R"),
        View(PdfCommandIds.ResetViewRotation, "Reset View Rotation", "Show the pages the way up the document has them.", null),
        View(PdfCommandIds.ToggleSidebar, "Sidebar", "Show or hide the sidebar.", null),
        View(PdfCommandIds.ToggleThumbnails, "Thumbnails", "Show page thumbnails in the sidebar, or hide the sidebar.", "Ctrl+Shift+T"),
        View(PdfCommandIds.ToggleOutline, "Outline", "Show the document's outline in the sidebar, or hide the sidebar.", "Ctrl+Shift+O"),
        View(PdfCommandIds.ToggleBookmarks, "Bookmarks", "Show your bookmarks in the sidebar, or hide the sidebar.", null,
            disabledReason: "You have not bookmarked a page in this document."),
        View(PdfCommandIds.ToggleComments, "Comments", "Show the document's comments in the sidebar, or hide the sidebar.", null),
        View(PdfCommandIds.ToggleAttachments, "Attachments", "Show the files embedded in the document in the sidebar, or hide the sidebar.", null),
        View(PdfCommandIds.ToggleCopyHistory, "Copy History", "Show the text copied from this document in the sidebar, or hide the sidebar.", null),
        View(PdfCommandIds.ToggleAssistant, "Assistant", "Show the assistant, which answers questions about this document, in the sidebar, or hide the sidebar.", null),
        View(PdfCommandIds.ToggleAnnotations, "Show Annotations",
            "Show or hide the page's annotations. Off renders the page content stream alone.", null),
        View(PdfCommandIds.ToggleCommentAnnotations, "Show Comments",
            "Show or hide comment annotations — notes, highlights, shapes, ink and stamps.", null),
        View(PdfCommandIds.ToggleFieldAndLinkAnnotations, "Show Form Fields and Links",
            "Show or hide form fields and links. Their values are page content, so this is separate from comments.", null),
        View(PdfCommandIds.ToggleAnnotationAuditMode, "Reveal Hidden Annotations (Audit)",
            "Draw annotations the file marks Hidden or NoView. Off by default: it shows what no conforming viewer shows, and never affects an export.", null),
        View(PdfCommandIds.ToggleExtendedContent, "Show Extended Layer Content",
            "Also show layer content that some PDF viewers display when a form leaves a layer open or closes one it did not open. Off by default; always on in Redaction Mode and while a redaction mark is pending.", null),
        View(PdfCommandIds.ToggleFormFieldHighlighting, "Highlight Form Fields",
            "Tint fillable fields so they are easy to spot. Viewer chrome only — never included in an exported image.", null),
        View(PdfCommandIds.ToggleAnnotationToolbar, "Annotation Toolbar",
            "Show or hide a second toolbar row with every annotation tool, in addition to the main toolbar (#1789). Off by default.", null),
        View(PdfCommandIds.ToggleFormsToolbar, "Forms Toolbar",
            "Show or hide a toolbar row with Form Authoring and Auto-detect Fields (#2410). Off by default.", null),

        Redaction(PdfCommandIds.ToggleRedactionMode, "Redaction Mode", "Toggle redaction mode.", disabledReason: "Open a PDF first."),
        Redaction(PdfCommandIds.ApplyRedaction, "Apply Redaction", "Apply the current redaction selection.", "Enter", isDestructive: true, isSecuritySensitive: true),
        Redaction(PdfCommandIds.MarkSelectionForRedaction, "Mark Selection for Redaction", "Mark the selected text as a pending redaction; nothing is removed until it is applied."),
        Redaction(PdfCommandIds.MarkAllMatches, "Mark All for Redaction", "List every match of the searched text and choose which to mark; nothing is removed until they are applied.",
            disabledReason: "Search for the text first."),
        Redaction(PdfCommandIds.MarkMatch, "Mark for Redaction", "Mark this search result as a pending redaction; nothing is removed until it is applied."),
        Redaction(PdfCommandIds.ApplyAllRedactions, "Apply Redactions", "Remove the content under every marked area and save a redacted copy.", isDestructive: true, isSecuritySensitive: true,
            disabledReason: NoRedactionMarks),
        Redaction(PdfCommandIds.ClearAllRedactions, "Clear All Redactions", "Clear pending redactions without changing the PDF.", disabledReason: NoRedactionMarks),
        Redaction(PdfCommandIds.RemovePendingRedaction, "Remove Pending Redaction", "Remove one pending redaction from the queue."),

        Form(PdfCommandIds.ToggleFormAuthoring, "Form Authoring Mode", "Toggle form authoring mode."),
        Form(PdfCommandIds.AutoDetectFields, "Auto-detect Form Fields", "Add likely form fields from visible page placeholders."),
        Form(PdfCommandIds.SaveFlattenedFormCopy, "Save Flattened Copy", "Save a copy where form values and signature pictures are part of the page. The open document keeps them movable.", cliCommand: "fill-form --flatten",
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
