using Excise.Core.Document;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.Objects.Encryption;

namespace Excise.App.ViewModels;

/// <summary>
/// Comments: the tools that make them, the one selected, the notes and text boxes being typed, the pane that
/// lists them, and putting something down on the page.
/// </summary>
internal sealed class CommentsFeature : IAnnotationToolHost, IAnnotationSelectionHost, ICommentsPaneHost
{
    private readonly FeatureContext _context;
    private readonly PageViewFeature _view;

    internal CommentsFeature(
        FeatureContext context, PageViewFeature view, UnwrittenWork unwritten, TextFeature text, FormsFeature forms,
        DocumentReloadActions reload, AnnotationWorkflowService workflow, IAnnotationClipboard annotationClipboard,
        ITextClipboard textClipboard)
    {
        _context = context;
        _view = view;
        var (logger, document, service, history) = (context.Logger, context.Document, context.DocumentService, context.History.Store);
        Tools = new AnnotationToolModes(context.Tool, this);
        Edits = new AnnotationEdits(
            document, service, history, context.TextSelection, reload, context.Permissions, view.Navigation, Tools);
        StickyNotes = new StickyNoteActions(logger, service, workflow, context.Toasts, history, Edits);
        Annotations = new AnnotationActions(
            logger, service, workflow, context.FilePicker, context.Messages, context.Toasts, history, Edits);
        Selection = new AnnotationSelectionActions(
            logger, service, Annotations,
            annotationClipboard ?? throw new ArgumentNullException(nameof(annotationClipboard)),
            context.Toasts, history, Edits, this);
        Typing = new PageTyping(document, Tools, Annotations, view.Placing, StickyNotes, forms.Fields.XfaRuns);
        unwritten.Typing = Typing;
        Gestures = new AnnotationGestureActions(
            context.TextSelection, context.Tool, Tools, Annotations, StickyNotes, view.Placing, text.Copy,
            context.Permissions, context.Toasts);
        ContextAnnotation = new ContextAnnotationActions(context.ContextMenu, Annotations, StickyNotes);
        ClipboardEdit = new ClipboardEditActions(
            logger, document, context.TextSelection, Selection, text.Copy, context.ContextMenu, context.Tool, Tools);
        Pane = new CommentsPaneViewModel(
            logger, service, workflow, textClipboard, context.Toasts, this, context.Lifecycle);
        context.Annotations.CommentsRead += (_, comments) => Pane.Show(comments);
    }

    internal AnnotationToolModes Tools { get; }

    /// <summary>What every feature that writes a comment, stamp or signature shares: its undo step, count and redraw.</summary>
    internal AnnotationEdits Edits { get; }

    internal StickyNoteActions StickyNotes { get; }

    internal AnnotationActions Annotations { get; }

    /// <summary>The annotation selected on the page (#2643, #2752).</summary>
    internal AnnotationSelectionActions Selection { get; }

    internal PageTyping Typing { get; }

    internal AnnotationGestureActions Gestures { get; }

    internal ContextAnnotationActions ContextAnnotation { get; }

    internal ClipboardEditActions ClipboardEdit { get; }

    internal CommentsPaneViewModel Pane { get; }

    /// <summary>Another annotation tool, or none, is armed.</summary>
    internal event EventHandler? ArmedToolChanged;

    /// <summary>
    /// Starts placing something on the page. Without <paramref name="pageNumber"/> it goes on the page a
    /// command acts on.
    /// </summary>
    internal async Task BeginPlacementAsync(PlacementRequest request, int? pageNumber = null)
    {
        await Typing.CommitOpenEditorsAsync();
        // The frame takes every click on the page, so no other tool is armed while it is open.
        _context.Tool.Activate(ActiveTool.None);
        _view.Placing.Begin(request, pageNumber ?? _view.CommandTargetPageIndex + 1);
    }

    /// <summary>Puts <paramref name="text"/> on the page as a text box to place.</summary>
    internal Task PlaceTextAsync(string text) =>
        string.IsNullOrWhiteSpace(text)
        || !_context.Permissions.EnsureDocumentPermission(DocumentAction.Annotate, Strings.AddingText)
            ? Task.CompletedTask
            : BeginPlacementAsync(Annotations.PlacementForText(text));

    bool IAnnotationToolHost.EnsureDocumentPermission(DocumentAction action, string actionDescription) =>
        _context.Permissions.EnsureDocumentPermission(action, actionDescription);

    void IAnnotationToolHost.FinishDrawing() => Typing.FinishDrawing();

    void IAnnotationToolHost.RaiseArmedToolChanged() => ArmedToolChanged?.Invoke(this, EventArgs.Empty);

    int IAnnotationSelectionHost.CommandTargetPageIndex => _view.CommandTargetPageIndex;

    global::Avalonia.Point? IAnnotationSelectionHost.ContextMenuPagePoint => _context.ContextMenu.PagePoint;

    bool IAnnotationSelectionHost.CanCopyContent => _context.Permissions.CanCopyContent;

    Task IAnnotationSelectionHost.CommitOpenOnPageEditorsAsync() => Typing.CommitOpenEditorsAsync();

    void IAnnotationSelectionHost.RevealOnPage(PdfPageRect area) => _view.Viewer.RevealArea(area);

    void ICommentsPaneHost.JumpToPage(int pageIndex) => _view.Navigation.JumpTo(pageIndex);

    bool ICommentsPaneHost.EnsureDocumentPermission(DocumentAction action, string actionDescription) =>
        _context.Permissions.EnsureDocumentPermission(action, actionDescription);

    void ICommentsPaneHost.CommentAdded(string description, int pageNumber, PdfAnnotation added, Func<PdfAnnotation> reAdd)
    {
        // Nothing on the page changed, so the viewer does not draw it again.
        Edits.AdjustAnnotationBookkeeping(+1, pageNumber);
        Edits.RecordAnnotationAdd(description, pageNumber, added, reAdd);
    }

    Task ICommentsPaneHost.DeleteAnnotationAsync(int pageNumber, PdfAnnotation annotation) =>
        Annotations.DeleteAnnotationAsync(pageNumber, annotation);
}
