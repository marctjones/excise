using System.Reactive;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Services.Host;
using Microsoft.Extensions.Logging;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The notice over a file signed with a certificate (#2558), and the window behind its Details button.
/// The check starts once the first page is up, runs off the UI thread and ends when the file closes.
/// It reads the file on disk: that is what was signed, whatever has been edited since.
/// </summary>
internal sealed class SignatureNoticeViewModel : ViewModelBase, IDisposable
{
    private readonly ILogger _logger;
    private readonly PdfDocumentService _documentService;
    private readonly SignatureVerificationWorkflowService _signatureWorkflowService;
    private readonly IDialogPresenter _dialogs;
    private readonly ToastService _toastService;
    private readonly Func<byte[], Task<bool>> _trust;
    private readonly ISignatureNoticeHost _host;

    /// <param name="trust">Shows a signer's certificate and asks whether to trust it.</param>
    public SignatureNoticeViewModel(
        ILogger logger, PdfDocumentService documentService, SignatureVerificationWorkflowService signatureWorkflowService,
        IDialogPresenter dialogs, ToastService toastService, Func<byte[], Task<bool>> trust, ISignatureNoticeHost host)
    {
        _logger = logger;
        _documentService = documentService;
        _signatureWorkflowService = signatureWorkflowService;
        _dialogs = dialogs;
        _toastService = toastService;
        _trust = trust;
        _host = host;
        VerifySignaturesCommand = ReactiveCommand.CreateFromTask(CheckAgainAsync);
    }

    public ReactiveCommand<Unit, Unit> VerifySignaturesCommand { get; }

    private CancellationTokenSource? _signatureCheckCancellation;
    private SignatureReport? _signatureReport;

    /// <summary>How many signatures the notice says were not checked; 0 for the usual notice.</summary>
    private int _unchecked;

    /// <summary>The check in progress or last finished; a test awaits it.</summary>
    internal Task Check { get; private set; } = Task.CompletedTask;

    private bool _isSignatureNoticeOpen;

    /// <summary>Whether the notice is showing; its close button writes false back.</summary>
    public bool IsSignatureNoticeOpen
    {
        get => _isSignatureNoticeOpen;
        set => this.RaiseAndSetIfChanged(ref _isSignatureNoticeOpen, value);
    }

    public NoticeSeverity SignatureNoticeSeverity => _signatureReport?.Severity ?? NoticeSeverity.Informational;

    public string SignatureNoticeTitle => _unchecked > 0 ? Strings.SignaturesNotChecked : _signatureReport?.Title ?? Strings.SignedWithACertificate;

    public string SignatureNoticeMessage => _unchecked switch
    {
        0 => _signatureReport?.Message ?? Strings.Checking,
        1 => Strings.TheFileYouOpenedHoldsAn,
        _ => UiText.Format(Strings.TheFileYouOpenedHoldsElectronic, _unchecked),
    };

    /// <summary>No button until there is something to show.</summary>
    public string? SignatureNoticeActionLabel => _signatureReport == null ? null : Strings.Details3;

    /// <summary>There are certificate signatures in the PDF, or around it.</summary>
    private bool HasSignatures => _documentService.HasSignatures || _host.SignedFilePath != null;

    /// <summary>Check the file just opened or saved; one without certificate signatures shows no notice.</summary>
    public void StartCheck()
    {
        Clear();
        if (!HasSignatures)
        {
            ShowUnchecked(_host.UncheckedSignatures);
            return;
        }
        var cancellation = _signatureCheckCancellation = new CancellationTokenSource();
        IsSignatureNoticeOpen = true;
        Check = CheckSignaturesAsync(_host.WorkingFilePath, _host.SignedFilePath, cancellation);
    }

    /// <summary>Say that the file has signatures Excise cannot check, so that a seal on a page does not pass for a checked one.</summary>
    private void ShowUnchecked(int count)
    {
        _unchecked = count;
        SetSignatureReport(null);
        IsSignatureNoticeOpen = count > 0;
    }

    private async Task CheckSignaturesAsync(string path, string? signedFilePath, CancellationTokenSource cancellation)
    {
        try
        {
            var report = await _signatureWorkflowService.CheckAsync(path, signedFilePath, _documentService.CurrentUserPassword, cancellation.Token);
            if (!cancellation.IsCancellationRequested)
                SetSignatureReport(report);
        }
        catch (OperationCanceledException)
        {
            // The document was closed or saved over.
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "The signature check of {Path} failed", path);
            if (!cancellation.IsCancellationRequested)
                SetSignatureReport(new SignatureReport([new() { StatusMessage = ex.Message }]));
        }
#pragma warning restore CA1031
        finally
        {
            if (ReferenceEquals(_signatureCheckCancellation, cancellation))
                _signatureCheckCancellation = null;
            cancellation.Dispose();
        }
    }

    private void SetSignatureReport(SignatureReport? report)
    {
        _signatureReport = report;
        this.RaisePropertyChanged(nameof(SignatureNoticeSeverity));
        this.RaisePropertyChanged(nameof(SignatureNoticeTitle));
        this.RaisePropertyChanged(nameof(SignatureNoticeMessage));
        this.RaisePropertyChanged(nameof(SignatureNoticeActionLabel));
    }

    /// <summary>Stop a check that is running and hide the notice; the file it was about is gone or replaced.</summary>
    public void Clear()
    {
        _signatureCheckCancellation?.Cancel();
        _signatureCheckCancellation?.Dispose();
        _signatureCheckCancellation = null;
        IsSignatureNoticeOpen = false;
        _unchecked = 0;
        SetSignatureReport(null);
    }

    /// <summary>The window's session is over; closing its document has already stopped the check.</summary>
    public void Dispose() => _signatureCheckCancellation?.Dispose();

    /// <summary>Tools ▸ Check Certificate Signatures…: check the file on disk again, then show the result.</summary>
    public async Task CheckAgainAsync()
    {
        if (!_documentService.IsDocumentLoaded)
            return;
        StartCheck();
        await Check;
        if (_unchecked > 0)
            return;
        if (!HasSignatures)
            SetSignatureReport(new SignatureReport([]));
        await ShowDetailsAsync();
    }

    /// <summary>The Certificate Signatures window, and what was chosen in it.</summary>
    public async Task ShowDetailsAsync()
    {
        string path;
        CertificateSignaturesDialogViewModel dialog;
        while (true)
        {
            if (_signatureReport is not { } report)
                return;
            path = _host.WorkingFilePath;
            dialog = new CertificateSignaturesDialogViewModel(report, _signatureWorkflowService.TechnicalDetails, PageOfSignature);
            await _dialogs.ShowDialogAsync(dialog);
            if (dialog.CertificateToTrust is not { } certificate)
                break;
            if (await _trust(certificate))
            {
                StartCheck();
                await Check;
            }
        }

        if (dialog.PageToShow is { } page)
            _host.JumpToPage(page - 1);
        else if (dialog.VersionToOpen is { } length)
            await OpenSignedVersionAsync(path, length);
    }

    /// <summary>The page a signature is drawn on; null for one that shows nowhere.</summary>
    private int? PageOfSignature(string fieldName) =>
        _documentService.GetCurrentDocument()?.GetAcroForm()?.Fields
            .FirstOrDefault(f => f.FullName == fieldName) is { Rect: { } rect, PageNumber: { } page }
        && rect.Normalize() is { Width: > 0, Height: > 0 }
            ? page
            : null;

    /// <summary>
    /// The file as it was when one signature was made: its first bytes, since later changes are only added
    /// after them. It opens as a temporary copy, so Save asks where to keep it.
    /// </summary>
    private async Task OpenSignedVersionAsync(string path, long length)
    {
        try
        {
            var copy = PrivateTempFile.CreateUntilExit("excise-signed-", UiText.Format(Strings.AsSignedPdf, Path.GetFileNameWithoutExtension(_host.DocumentPath)));
            await Task.Run(() =>
            {
                using var from = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var to = new FileStream(copy, FileMode.CreateNew, FileAccess.Write);
                var buffer = new byte[81920];
                for (var left = length; left > 0;)
                {
                    var read = from.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
                    if (read == 0)
                        throw new EndOfStreamException(Strings.TheFileIsShorterThanIt);
                    to.Write(buffer, 0, read);
                    left -= read;
                }
            });
            await _host.OpenPathAsync(copy);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not open the signed version of {Path}", path);
            _toastService.ShowError(Strings.TheSignedVersionCouldNotBe, ex.Message);
        }
#pragma warning restore CA1031
    }
}
