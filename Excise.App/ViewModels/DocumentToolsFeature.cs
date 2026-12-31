using Excise.Authoring.Editing;
using Excise.App.Services.Printing;
using Excise.Redaction;
using Microsoft.Extensions.Logging;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// What the document's menus do with it as a whole: print, protect, describe, share and shrink it, move form
/// data in and out, and report what was repaired. Links and help are here too.
/// </summary>
internal sealed class DocumentToolsFeature : ViewModelBase, IPrintHost, IDocumentSecurityHost
{
    private readonly FeatureContext _context;
    private readonly UnwrittenWork _unwritten;

    internal DocumentToolsFeature(
        FeatureContext context, UnwrittenWork unwritten, FormsFeature forms, CommentsFeature comments, PanesFeature panes,
        DocumentPrintWorkflowService printWorkflow)
    {
        _context = context;
        _unwritten = unwritten;
        var (logger, document, service, history, copies) =
            (context.Logger, context.Document, context.DocumentService, context.History.Store, unwritten.Copies);
        document.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(OpenDocument.IsLoaded) or nameof(OpenDocument.Pdf))
                this.RaisePropertyChanged(nameof(IsDocumentLoaded));
        };
        Printing = new PrintActions(
            logger, service, printWorkflow ?? throw new ArgumentNullException(nameof(printWorkflow)), context.Messages,
            context.Toasts, context.WindowHost, context.FilePicker, context.Permissions, context.Marks, copies, this);
        Security = new DocumentSecurityActions(
            logger, service, context.FilePicker, context.Messages, context.Toasts, copies, this);
        Properties = new DocumentPropertyActions(
            logger, document, service, context.Permissions, Security, history, context.AppDialogs.ShowAsync);
        ShareOut = new DocumentShareActions(logger, document, service, copies, context.Messages, context.Toasts);
        ReduceSize = new ReduceFileSizeActions(
            logger, document, service, context.FilePicker, context.Dialogs, context.Messages,
            status => context.Status.OperationStatus = status);
        FormsData = new FormsDataActions(
            logger, service, context.FilePicker, copies, history, context.FileState, comments.Edits, context.Messages,
            context.Toasts, forms, document);
        RepairNotice = new RepairNoticeViewModel(
            logger, document, service,
            new SafetyCopyActions(logger, service, copies, context.FilePicker, context.AppDialogs.ShowAsync, context.Toasts, panes),
            context.AppDialogs.ShowAsync);
        context.Lifecycle.Closing += (_, _) => RepairNotice.Clear(); // #2276
        context.Lifecycle.OpenFailed += (_, _) => RepairNotice.Clear();
        Links = new LinkActions(logger, context.Messages);
        Help = new HelpActions(logger, context.Dialogs);
    }

    internal PrintActions Printing { get; }

    internal DocumentSecurityActions Security { get; }

    internal DocumentPropertyActions Properties { get; }

    internal DocumentShareActions ShareOut { get; }

    internal ReduceFileSizeActions ReduceSize { get; }

    internal FormsDataActions FormsData { get; }

    internal RepairNoticeViewModel RepairNotice { get; }

    internal LinkActions Links { get; }

    internal HelpActions Help { get; }

    public bool IsDocumentLoaded => _context.Document.IsLoaded;

    string IPrintHost.DocumentName => _context.Document.Name;

    string IPrintHost.CurrentFilePath => _context.Document.WorkingPath;

    Task IPrintHost.OpenSavedFileAsync(string filePath) => _context.Files.OpenSavedFileAsync(filePath);

    IEnumerable<PdfTypewriterTextOperation> IPrintHost.TypewriterTextOperations => _unwritten.TypewriterTextOperations;

    RedactionOptions IPrintHost.PrintRedactionOptions => _unwritten.RedactionOptions;

    string IPrintHost.OperationStatus
    {
        get => _context.Status.OperationStatus;
        set => _context.Status.OperationStatus = value;
    }

    Task IPrintHost.FinishTypingOnPage() => _unwritten.FinishTypingOnPage();

    void IPrintHost.SyncPendingRedactionPages() => _unwritten.SyncPendingRedactionPages();

    string IDocumentSecurityHost.DocumentName => _context.Document.Name;

    async Task IDocumentSecurityHost.ShowSecurityDialogAsync(SecurityDialogViewModel dialog)
    {
        if (!_context.Dialogs.HasOwner)
        {
            _context.Logger.LogWarning("Could not get main window for Document Security dialog");
            return;
        }
        await _context.Dialogs.ShowDialogAsync(dialog);
    }

    Task IDocumentSecurityHost.OpenSavedFileAsync(string path) => _context.Files.OpenSavedFileAsync(path);
}
