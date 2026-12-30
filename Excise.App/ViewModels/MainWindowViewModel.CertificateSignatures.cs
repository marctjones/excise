using System.Threading.Tasks;
using Excise.App.Models;
using Excise.App.Services;
using Excise.Signatures;

namespace Excise.App.ViewModels;

/// <summary>
/// Certificate signatures on the main view-model (#2666, #2814): signing lives in
/// <see cref="CertificateSigningActions"/>, the check and its notice in <see cref="SignatureNoticeViewModel"/>.
/// The views and the macOS menu bind to those directly; here is what they need from the window.
/// </summary>
internal partial class MainWindowViewModel : ICertificateSigningHost, ISignatureNoticeHost
{
    /// <summary>File > Sign with Certificate (#2557).</summary>
    public CertificateSigningActions CertificateSigning { get; private set; }

    /// <summary>Tools > Certificates: the user's own, and whom they trust.</summary>
    public CertificateActions Certificates { get; private set; }

    /// <summary>The notice over a signed file (#2558).</summary>
    public SignatureNoticeViewModel SignatureNotice { get; private set; }

    /// <summary>A signed file that holds no PDF.</summary>
    internal SignedFileContentActions SignedFileContents { get; private set; }

    /// <summary>
    /// #2493: the open document has a signed signature field, so Check Certificate Signatures has
    /// something to check; the command is disabled otherwise instead of opening an alert to say
    /// there is nothing. Raised with <see cref="IsDocumentLoaded"/>.
    /// </summary>
    public bool HasSignatures => _documentService.HasSignatures;

    string ICertificateSigningHost.WorkingFilePath => Document.WorkingPath;

    string ICertificateSigningHost.SuggestionPath => SuggestionPath;

    (int, int) ICertificateSigningHost.EditRevision => History.EditRevision;

    Task ICertificateSigningHost.FinishTypingOnPage() => PageTyping.Finish();

    (FormAnswers? Answers, string? Reason) ICertificateSigningHost.AnswersForSignedFile() => Document.AnswersForSignedFile();

    Task ICertificateSigningHost.SaveFileAsync(SaveOverOriginalDecision? original) => DocumentSave.SaveFileAsync(original);

    Task ICertificateSigningHost.BeginPlacementAsync(PlacementRequest request, int? pageNumber) =>
        BeginPlacementAsync(request, pageNumber);

    string ISignatureNoticeHost.WorkingFilePath => Document.WorkingPath;

    string? ISignatureNoticeHost.SignedFilePath => Document.Image is { IsSignedFile: true } signed ? signed.ImagePath : null;

    int ISignatureNoticeHost.UncheckedSignatures => Document.Image?.UncheckedSignatures ?? 0;

    string ISignatureNoticeHost.DocumentPath => SuggestionPath;

    void ISignatureNoticeHost.JumpToPage(int pageIndex) => Navigation.JumpTo(pageIndex);

    Task ISignatureNoticeHost.OpenPathAsync(string path) => DocumentOpen.OpenPathAsync(path);
}
