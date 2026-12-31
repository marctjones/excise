using Excise.App.Services;
using Excise.App.Services.Host;

namespace Excise.App.ViewModels;

/// <summary>What the signatures already in the open document come to, and the certificates they are judged by.</summary>
internal sealed class SignatureCheckFeature : ISignatureNoticeHost
{
    private readonly FeatureContext _context;
    private readonly PageNavigationViewModel _navigation;

    internal SignatureCheckFeature(
        FeatureContext context, PageViewFeature view, SignatureVerificationWorkflowService workflow,
        KnownCertificates knownCertificates, IInstalledCertificates installedCertificates, ITextClipboard clipboard)
    {
        _context = context;
        _navigation = view.Navigation;
        Certificates = new CertificateActions(
            context.Logger, knownCertificates ?? throw new ArgumentNullException(nameof(knownCertificates)),
            installedCertificates ?? throw new ArgumentNullException(nameof(installedCertificates)),
            context.FilePicker, context.Dialogs, clipboard ?? throw new ArgumentNullException(nameof(clipboard)), context.Settings);
        Notice = new SignatureNoticeViewModel(
            context.Logger, context.DocumentService, workflow, context.Dialogs, context.Toasts, Certificates.TrustAsync, this);
        context.Lifecycle.Closing += (_, _) => Notice.Clear(); // #2558
        SignedContents = new SignedFileContentActions(
            context.Logger, workflow, context.FilePicker, context.Messages, context.Toasts);
    }

    internal CertificateActions Certificates { get; }

    internal SignatureNoticeViewModel Notice { get; }

    internal SignedFileContentActions SignedContents { get; }

    string ISignatureNoticeHost.WorkingFilePath => _context.Document.WorkingPath;

    string? ISignatureNoticeHost.SignedFilePath =>
        _context.Document.Image is { IsSignedFile: true } signed ? signed.ImagePath : null;

    int ISignatureNoticeHost.UncheckedSignatures => _context.Document.Image?.UncheckedSignatures ?? 0;

    string ISignatureNoticeHost.DocumentPath => _context.Document.SuggestionPath;

    void ISignatureNoticeHost.JumpToPage(int pageIndex) => _navigation.JumpTo(pageIndex);

    Task ISignatureNoticeHost.OpenPathAsync(string path) => _context.Files.OpenPathAsync(path);
}
