namespace Excise.App.ViewModels;

/// <summary>
/// The parts of each feature that the views bind to. The features build them (<see cref="FeatureContext"/>);
/// the window only names them.
/// </summary>
internal partial class MainWindowViewModel
{
    // What the features share

    internal ContextMenuTarget ContextMenu => _context.ContextMenu;

    internal OpenDocument Document => _context.Document;

    /// <summary>The indicators and the last-output / save-failure record they read.</summary>
    public EditingStateIndicators EditingState => _context.EditingState;

    public HistoryActions History => _context.History;

    /// <summary>The /P gate.</summary>
    public DocumentPermissionGate Permissions => _context.Permissions;

    /// <summary>The workspace host, open-document menu, and this session's preferences.</summary>
    public SessionActions Session => _context.Session;

    public PageTextSelection TextSelection => _context.TextSelection;

    internal PageTool PageTool => _context.Tool;

    /// <summary>The open document's lifecycle; features clear their state on <see cref="DocumentLifecycle.Closing"/> (#2381).</summary>
    internal DocumentLifecycle Lifecycle => _context.Lifecycle;

    public RedactionWorkflowManager RedactionWorkflow => _context.Marks;

    /// <summary>The open document's unapplied <c>/Redact</c> marks (#1021) and its comments (#2372).</summary>
    internal AnnotationInventory AnnotationInventory => _context.Annotations;

    /// <summary>The pickers behind the document commands, with the overrides tests set.</summary>
    internal DocumentFilePicker FilePicker => _context.Picker;

    // Pages on screen

    public FullScreenMode FullScreen => _view.FullScreen;

    public PageNavigationViewModel Navigation => _view.Navigation;

    public PageLayoutActions PageLayout => _view.Layout;

    /// <summary>The click-to-place frame (#2586).</summary>
    public PlacementActions Placing => _view.Placing;

    public ViewRotationActions ViewTurn => _view.ViewTurn;

    /// <summary>What the pages show besides their content; XAML binds to it directly.</summary>
    public PageDisplayOptions PageDisplay => _view.Display;

    public DocumentOutline Outline => _view.Outline;

    internal OutlineJumpActions OutlineJump => _view.OutlineJump;

    // Pages and thumbnails

    /// <summary>Document ▸ Bates Numbering… (#1306).</summary>
    public BatesActions Bates => _pages.Bates;

    public PageOrganizationViewModel PageOrganization => _pages.Organization;

    public AreaToolActions AreaTools => _pages.AreaTools;

    /// <summary>The page thumbnails: their pictures, cache and background work.</summary>
    internal ThumbnailSidebarSession ThumbnailSession => _pages.ThumbnailSession;

    /// <summary>The thumbnails marked for a page command, and the one showing the current page.</summary>
    internal PageSelection PageSelection => _pages.Selection;

    internal DocumentThumbnails Thumbnails => _pages.Thumbnails;

    /// <summary>What the page commands act on, and which of them can run; XAML binds to it directly.</summary>
    public PageCommandsViewModel PageCommands => _pages.Commands;

    /// <summary>File ▸ Export of the current page or every page as images.</summary>
    public PageImageExportActions PageImageExport => _pages.ImageExport;

    /// <summary>Copy Page as Image and Copy Area as Image (#2327).</summary>
    public PageImageCopyActions PageImageCopy => _pages.ImageCopy;

    // Text

    /// <summary>The hidden-text reveal.</summary>
    public HiddenTextRevealViewModel HiddenText => _text.HiddenText;

    /// <summary>The document search.</summary>
    public DocumentSearchViewModel Search => _text.Search;

    /// <summary>#2456: Find with the selected text.</summary>
    public SelectionFindActions SelectionFind => _text.SelectionFind;

    /// <summary>The Copy History pane (#2540); XAML binds to it directly.</summary>
    public CopyHistoryViewModel CopyHistory => _text.CopyHistory;

    /// <summary>Copy, and the selection-drag copy, to the OS clipboard.</summary>
    internal TextCopyActions TextCopy => _text.Copy;

    // Typed text and copies of it

    /// <summary>Marked areas and typed text in the new files other commands write.</summary>
    internal OutgoingCopyActions OutgoingCopies => _unwritten.Copies;

    public TypewriterActions Typewriter => _typing.Typewriter;

    /// <summary>The style inspector.</summary>
    public TypewriterStyleInspector TypewriterStyle => _typing.Style;

    // Forms

    /// <summary>Form fields: overlay, fill gate, authoring, auto-detect, flattened copy.</summary>
    public FormFieldActions FormFields => _forms.Fields;

    /// <summary>The XFA banner.</summary>
    public XfaNoticeViewModel XfaNotice => _forms.XfaNotice;

    /// <summary>The banner for scripts excise does not run (#2369); XAML binds to it directly.</summary>
    public FormScriptsNoticeViewModel FormScriptsNotice => _forms.ScriptsNotice;

    // Comments

    /// <summary>The armed annotation tools and the toolbar row and palette that offer them.</summary>
    public AnnotationToolModes AnnotationTools => _comments.Tools;

    /// <summary>Counting annotation edits, and undoing an added annotation.</summary>
    internal AnnotationEdits AnnotationEdits => _comments.Edits;

    /// <summary>Click-to-place, click-to-reopen, the open card, moving it, and their undo.</summary>
    public StickyNoteActions StickyNotes => _comments.StickyNotes;

    /// <summary>Markup, shapes, stamps, paths, the modal sticky note, and deleting an annotation.</summary>
    public AnnotationActions Annotations => _comments.Annotations;

    /// <summary>The selected annotation, moving it, and cut, copy and paste.</summary>
    public AnnotationSelectionActions AnnotationSelection => _comments.Selection;

    /// <summary>What is being typed or drawn on the page and not yet in the document.</summary>
    internal PageTyping PageTyping => _comments.Typing;

    /// <summary>What the viewer's gestures become, and arming a tool for them.</summary>
    public AnnotationGestureActions AnnotationGestures => _comments.Gestures;

    /// <summary>The Comments pane; XAML binds to it directly.</summary>
    public CommentsPaneViewModel CommentsPane => _comments.Pane;

    public ContextAnnotationActions ContextAnnotation => _comments.ContextAnnotation;

    public ClipboardEditActions ClipboardEdit => _comments.ClipboardEdit;

    // Signatures

    /// <summary>File > Sign with Certificate (#2557).</summary>
    public CertificateSigningActions CertificateSigning => _signing.Certificates;

    /// <summary>Tools > Certificates: the user's own, and whom they trust.</summary>
    public CertificateActions Certificates => _signatureCheck.Certificates;

    /// <summary>The notice over a signed file (#2558).</summary>
    public SignatureNoticeViewModel SignatureNotice => _signatureCheck.Notice;

    /// <summary>Pictures of the user's signature (#2587).</summary>
    public SignatureActions Signatures => _signing.Signatures;

    /// <summary>What to do with a picture dropped on a page (#2462).</summary>
    internal PictureDropActions PictureDrop => _signing.PictureDrop;

    /// <summary>Annotate ▸ Stamp ▸ Check, Cross, Dot, Today's Date (#2588).</summary>
    public QuickMarkActions QuickMarks => _signing.QuickMarks;

    // Redaction

    /// <summary>The review of the searched text, shown in place of the search results.</summary>
    public RedactionReviewViewModel RedactionReview => _redaction.Review;

    /// <summary>The area being drawn for redaction, until it is marked.</summary>
    internal DrawnRedactionArea RedactionArea => _redaction.Area;

    // Sidebar

    /// <summary>The Assistant pane; XAML binds to it directly.</summary>
    public AssistantPaneViewModel Assistant => _panes.Assistant;

    /// <summary>The Attachments pane; XAML binds to it directly.</summary>
    public DocumentAttachmentsViewModel AttachmentsPane => _panes.Attachments;

    /// <summary>The Bookmarks pane; XAML binds to it directly.</summary>
    public BookmarksPaneViewModel BookmarksPane => _panes.Bookmarks;

    /// <summary>The Hidden Content pane; XAML binds to it directly.</summary>
    public HiddenContentPaneViewModel HiddenContent => _panes.HiddenContent;

    public HiddenContentActions HiddenReview => _panes.HiddenReview;

    /// <summary>The Redactions pane; XAML binds to it directly.</summary>
    public RedactionAuditPaneViewModel RedactionAudit => _panes.RedactionAudit;

    public SidebarActions Sidebar => _panes.Sidebar;

    /// <summary>Tools ▸ Invoice Data (#2762).</summary>
    public AttachedInvoiceActions AttachedInvoice => _panes.AttachedInvoice;

    // Document tools

    /// <summary>
    /// Document Properties (#2498): the file's description, which can be edited, and what the file is.
    /// An edit is one undo step and counts as a change, so Save writes it.
    /// </summary>
    public DocumentPropertyActions DocumentProperties => _tools.Properties;

    /// <summary>Giving another app the document as it is on screen (#2695).</summary>
    public DocumentShareActions ShareOut => _tools.ShareOut;

    /// <summary>Document ▸ Reduce File Size… (#1550).</summary>
    public ReduceFileSizeActions ReduceSize => _tools.ReduceSize;

    /// <summary>Exporting and importing comments and form data.</summary>
    public FormsDataActions FormsData => _tools.FormsData;

    /// <summary>Links on the page, and what is under the pointer.</summary>
    public LinkActions Links => _tools.Links;

    /// <summary>The Help menu.</summary>
    public HelpActions Help => _tools.Help;

    /// <summary>Print…, its scaling preference, commands and whether it is enabled.</summary>
    public PrintActions Printing => _tools.Printing;

    /// <summary>Set, change or remove password protection, writing a new file.</summary>
    public DocumentSecurityActions Security => _tools.Security;

    /// <summary>The banner for a document repaired to open (#2276); XAML binds to it directly.</summary>
    public RepairNoticeViewModel RepairNotice => _tools.RepairNotice;

    // Files

    internal DocumentOpenActions DocumentOpen => _files.Open;

    internal DocumentLoadActions DocumentLoad => _files.Load;

    /// <summary>Saving where the open file is the app's copy of a document kept elsewhere (#2679).</summary>
    internal WriteBackActions WriteBack => _files.WriteBack;

    internal FileDropActions FileDrop => _files.Drop;

    /// <summary>The recovery copy, the unsaved-work list, and putting work back.</summary>
    public RecoveryActions RecoveryActions => _files.Recovery;

    internal UnsavedChangesGuard UnsavedChanges => _files.UnsavedChanges;

    internal DocumentSaveActions DocumentSave => _files.Save;

    internal DocumentCloseActions DocumentClose => _files.Close;

    internal ReadingPlaceActions ReadingPlace => _files.ReadingPlace;
}
