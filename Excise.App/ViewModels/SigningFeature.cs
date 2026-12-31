using Excise.Signatures;
using Excise.Core.Document;
using Excise.App.Services;

namespace Excise.App.ViewModels;

/// <summary>Signing: with a picture, with a certificate, and the marks and pictures put down the same way.</summary>
internal sealed class SigningFeature : ISignatureHost, ICertificateSigningHost
{
    private readonly FeatureContext _context;
    private readonly UnwrittenWork _unwritten;
    private readonly FormsFeature _forms;
    private readonly CommentsFeature _comments;

    internal SigningFeature(
        FeatureContext context, UnwrittenWork unwritten, PagesFeature pages, FormsFeature forms, CommentsFeature comments,
        SignatureCheckFeature check, SignatureStore store, IInstalledCertificates installedCertificates,
        SignatureVerificationWorkflowService workflow, AnnotationWorkflowService annotationWorkflow)
    {
        ArgumentNullException.ThrowIfNull(store);
        _context = context;
        _unwritten = unwritten;
        _forms = forms;
        _comments = comments;
        var (logger, service, history) = (context.Logger, context.DocumentService, context.History.Store);
        Signatures = new SignatureActions(
            logger, service, store, context.FilePicker, context.Dialogs, context.Toasts, history, comments.Edits, this,
            context.ContextMenu);
        QuickMarks = new QuickMarkActions(logger, service, context.Toasts, comments.Edits, this);
        Certificates = new CertificateSigningActions(
            logger, service, workflow, store, installedCertificates, context.FilePicker, context.Dialogs, context.Messages,
            context.Toasts, context.Settings, context.FileState, check.Notice, Signatures.MakePictureAsync,
            check.Certificates, this);
        forms.RefusalToFill = Certificates.RefusalToFill;
        context.Lifecycle.Closing += (_, _) => Certificates.ResetSignedDocumentWarning();
        PictureDrop = new PictureDropActions(
            logger, service, annotationWorkflow, Signatures, context.Toasts, history, comments.Edits, this, pages);
    }

    internal SignatureActions Signatures { get; }

    internal QuickMarkActions QuickMarks { get; }

    internal CertificateSigningActions Certificates { get; }

    internal PictureDropActions PictureDrop { get; }

    Task ISignatureHost.BeginPlacementAsync(PlacementRequest request, int? pageNumber) =>
        _comments.BeginPlacementAsync(request, pageNumber);

    void ISignatureHost.RedrawPages() => _context.Document.RequestRender();

    bool ISignatureHost.HasFormFields => _forms.Fields.HasFormFields;

    Func<int, IReadOnlyList<PdfField>> ISignatureHost.FormFieldsForPage => _forms.Fields.FormFieldsForPage;

    string ICertificateSigningHost.WorkingFilePath => _context.Document.WorkingPath;

    string ICertificateSigningHost.SuggestionPath => _context.Document.SuggestionPath;

    (int, int) ICertificateSigningHost.EditRevision => _context.History.EditRevision;

    Task ICertificateSigningHost.FinishTypingOnPage() => _unwritten.FinishTypingOnPage();

    (FormAnswers? Answers, string? Reason) ICertificateSigningHost.AnswersForSignedFile() =>
        _context.Document.AnswersForSignedFile();

    Task ICertificateSigningHost.SaveFileAsync(SaveOverOriginalDecision? original) => _context.Files.SaveFileAsync(original);

    Task ICertificateSigningHost.BeginPlacementAsync(PlacementRequest request, int? pageNumber) =>
        _comments.BeginPlacementAsync(request, pageNumber);

    Task ICertificateSigningHost.OpenSavedFileAsync(string path) => _context.Files.OpenSavedFileAsync(path);
}
