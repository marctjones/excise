using Excise.Authoring.Editing;
using Excise.App.Services;
using Excise.Redaction;

namespace Excise.App.ViewModels;

/// <summary>
/// What the user typed or marked and the document does not hold yet. A command that reads the document, or
/// lets a copy of it leave the app, asks here first.
/// </summary>
internal sealed class UnwrittenWork : IOutgoingCopyHost
{
    private readonly FeatureContext _context;
    private readonly TypewriterActions _typewriter;

    internal UnwrittenWork(
        FeatureContext context, TypewriterActions typewriter, RedactionWorkflowService redactions,
        RedactedCopyDialogFormatter reportFormatter)
    {
        _context = context;
        _typewriter = typewriter;
        Copies = new OutgoingCopyActions(
            context.Logger, context.DocumentService, redactions, context.Marks, context.Messages, reportFormatter, this);
    }

    /// <summary>Writes the copies that leave the app.</summary>
    internal OutgoingCopyActions Copies { get; }

    /// <summary>
    /// What is open for typing or drawing on the page. <see cref="CommentsFeature"/> sets it, because most of
    /// it is comments, and those are built after the first users of this.
    /// </summary>
    internal PageTyping Typing { get; set; } = null!;

    /// <summary>Unsaved Add Text boxes.</summary>
    public IEnumerable<PdfTypewriterTextOperation> TypewriterTextOperations => _typewriter.TypewriterTextOperations;

    public RedactionOptions RedactionOptions => _context.Marks.Preferences.ToOptions();

    public string OperationStatus
    {
        get => _context.Status.OperationStatus;
        set => _context.Status.OperationStatus = value;
    }

    public Task FinishTypingOnPage() => Typing.Finish();

    /// <summary>Point every pending redaction mark at where its page is now.</summary>
    public void SyncPendingRedactionPages()
    {
        if (_context.DocumentService.GetCurrentDocument() is { } document)
            _context.Marks.SyncPages(document);
    }

    /// <summary>Fix the marks on a page to its present geometry before it is rotated or cropped.</summary>
    internal void FreezeMarksOnPage(int pageIndex)
    {
        if (_context.DocumentService.GetCurrentDocument() is { } document)
            _context.Marks.FreezeToPageCoordinates(document, pageIndex + 1);
    }
}
