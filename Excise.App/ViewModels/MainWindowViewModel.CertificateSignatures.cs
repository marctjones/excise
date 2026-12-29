using System.ComponentModel;
using System.Threading.Tasks;
using Excise.App.Models;
using Excise.App.Services;
using Excise.Core.Document;
using Excise.Core.Signatures;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// Certificate signatures on the main view-model (#2666, #2814): signing lives in
/// <see cref="CertificateSigningActions"/>, the check and its notice in <see cref="SignatureNoticeViewModel"/>.
/// These members forward under their original names.
/// </summary>
internal partial class MainWindowViewModel : ICertificateSigningHost, ISignatureNoticeHost
{
    /// <summary>File > Sign with Certificate (#2557).</summary>
    internal CertificateSigningActions CertificateSigning { get; private set; }

    /// <summary>Tools > Certificates: the user's own, and whom they trust.</summary>
    internal CertificateActions Certificates { get; private set; }

    /// <summary>The notice over a signed file (#2558). Raises the same property names as the forwarding members below.</summary>
    internal SignatureNoticeViewModel SignatureNotice { get; private set; }

    /// <summary>A signed file that holds no PDF.</summary>
    internal SignedFileContentActions SignedFileContents { get; private set; }

    /// <inheritdoc cref="CertificateSigningActions.SignAsync"/>
    public Task SignDocumentAsync(string? fieldName = null) => CertificateSigning.SignAsync(fieldName);

    /// <inheritdoc cref="CertificateSigningActions.Signing"/>
    internal Task Signing => CertificateSigning.Signing;

    /// <inheritdoc cref="CertificateSigningActions.SuggestSignedFilename"/>
    internal static string SuggestSignedFilename(string currentFilePath) =>
        CertificateSigningActions.SuggestSignedFilename(currentFilePath);

    /// <inheritdoc cref="SignatureNoticeViewModel.Check"/>
    internal Task SignatureCheck => SignatureNotice.Check;

    /// <inheritdoc cref="SignatureNoticeViewModel.IsSignatureNoticeOpen"/>
    public bool IsSignatureNoticeOpen
    {
        get => SignatureNotice.IsSignatureNoticeOpen;
        set => SignatureNotice.IsSignatureNoticeOpen = value;
    }

    public NoticeSeverity SignatureNoticeSeverity => SignatureNotice.SignatureNoticeSeverity;

    public string SignatureNoticeTitle => SignatureNotice.SignatureNoticeTitle;

    public string SignatureNoticeMessage => SignatureNotice.SignatureNoticeMessage;

    /// <inheritdoc cref="SignatureNoticeViewModel.SignatureNoticeActionLabel"/>
    public string? SignatureNoticeActionLabel => SignatureNotice.SignatureNoticeActionLabel;

    /// <inheritdoc cref="SignatureNoticeViewModel.ShowDetailsAsync"/>
    internal Task ShowSignatureDetailsAsync() => SignatureNotice.ShowDetailsAsync();

    /// <summary>Re-raises the notice's property changes under the same names.</summary>
    private void OnSignatureNoticePropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        this.RaisePropertyChanged(e.PropertyName);

    /// <inheritdoc cref="CertificateSigningActions.RefusalToFill"/>
    internal string? RefusalToFill(PdfField field) => CertificateSigning.RefusalToFill(field);

    string ICertificateSigningHost.WorkingFilePath => Document.WorkingPath;

    string ICertificateSigningHost.SuggestionPath => SuggestionPath;

    (int, int) ICertificateSigningHost.EditRevision => EditRevision;

    Task ICertificateSigningHost.FinishTypingOnPage() => FinishTypingOnPage();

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
