using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reactive;
using Excise.App.Models;
using Excise.App.Services;
using Excise.Core.Primitives;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>One signature in the Certificate Signatures window.</summary>
internal sealed class CertificateSignatureItem
{
    internal CertificateSignatureItem(
        CheckedSignature signature, string technicalDetails, int? pageNumber, CertificateSignaturesDialogViewModel owner)
    {
        var result = signature.Result;
        Signer = signature.Signer ?? (result.IsTimestamp ? "Timestamp service" : "Unknown signer");
        Result = signature.Sentence;
        IsError = signature.Finding == SignatureFinding.DoesNotMatch;
        IsWarning = !IsError && signature.Finding > SignatureFinding.FilledInUnasked;
        Date = result.ClaimedTime is { } time
            ? string.Create(CultureInfo.CurrentCulture, $"{(result.IsTimestamp ? "Dated" : result.SealedBy != null ? "Sealed" : "Signed")} {time.ToLocalTime():f}")
            : null;
        Evidence = string.Join(' ', new[] { SignersRecord(result.SealedBy), OwnDate(result), Timestamp(result), Cancellation(result) }.OfType<string>());
        Reason = string.IsNullOrWhiteSpace(result.Reason) ? null : $"Reason: {UnicodeTextSafety.EscapeForDisplay(result.Reason)}";
        TechnicalDetails = technicalDetails;
        CanShow = pageNumber != null;
        CanOpenVersion = result is { SignedLength: > 0, CoversWholeDocument: false };
        // Nothing is left to doubt but who it is. A timestamp service is nobody to telephone.
        CanTrust = result is { State: Excise.Core.Signatures.SignatureVerificationState.ValidUntrusted, IsTimestamp: false,
            SignerCertificate: not null, IsForAnotherPurpose: false, IsCertificateCancelled: false, ExpiredOn: null };
        TrustCommand = ReactiveCommand.Create(() => owner.Trust(result.SignerCertificate!));
        ShowCommand = ReactiveCommand.Create(() => owner.Show(pageNumber!.Value));
        OpenVersionCommand = ReactiveCommand.Create(() => owner.OpenVersion(result.SignedLength));
    }

    public string Signer { get; }

    public string Result { get; }

    public bool IsWarning { get; }

    public bool IsError { get; }

    public bool IsPlain => !IsWarning && !IsError;

    /// <summary>What the signature says, by the signer's clock.</summary>
    public string? Date { get; }

    /// <summary>What the file itself carries for checking the signature later; empty for nothing.</summary>
    public string Evidence { get; }

    /// <summary>Where the service says who signed, which its seal does not.</summary>
    private static string? SignersRecord(string? service) => service switch
    {
        null => null,
        Services.PlatformSeals.AcrobatSign => "Its Final Audit Report says who signed. That can be at the end of this file or a separate one.",
        _ => "Its Certificate of Completion says who signed. That can be at the end of this file or a separate one.",
    };

    /// <summary>What the green of a seal with an expired certificate rests on.</summary>
    private static string? OwnDate(Excise.Core.Signatures.SignatureVerificationResult result) =>
        result.ExpiredAfterSealing is not { } expired ? null
        : string.Create(CultureInfo.CurrentCulture, $"The date is {result.SealedBy}'s own. Its certificate expired later, on {expired.ToLocalTime():d}.");

    private static string? Timestamp(Excise.Core.Signatures.SignatureVerificationResult result) =>
        result.StampedTime is not { } time ? null
        : string.Create(CultureInfo.CurrentCulture, $"Dated {time.ToLocalTime():f} by {result.StampedBy ?? "a timestamp service"}")
            + (result.IsStampTrusted ? "." : ", a timestamp service this computer does not recognise.");

    /// <summary>Only for an issuer who is recognised: anyone else's word is worth nothing.</summary>
    private static string? Cancellation(Excise.Core.Signatures.SignatureVerificationResult result) =>
        !result.IsIssuerRecognised || result.Cancellation is not { } answer ? null
        : answer.CancelledOn is { } cancelled
            ? result.IsCertificateCancelled ? null
                : string.Create(CultureInfo.CurrentCulture, $"The certificate was cancelled on {cancelled.ToLocalTime():d}, after the signature was made.")
            : string.Create(CultureInfo.CurrentCulture, $"The certificate had not been cancelled on {answer.AsOf.ToLocalTime():d}, according to evidence in the file.");

    public string? Reason { get; }

    public string TechnicalDetails { get; }

    public bool CanShow { get; }

    /// <summary>The file has more in it than this signature covers, so there is an earlier version to see.</summary>
    public bool CanOpenVersion { get; }

    /// <summary>The user can say that they know whose certificate it is.</summary>
    public bool CanTrust { get; }

    public ReactiveCommand<Unit, Unit> TrustCommand { get; }

    public ReactiveCommand<Unit, Unit> ShowCommand { get; }

    public ReactiveCommand<Unit, Unit> OpenVersionCommand { get; }
}

/// <summary>
/// The Certificate Signatures window (#2558): each signature, what the check found and what the signer
/// claims. Showing one on its page or opening an earlier version happens after the window closes, through
/// <see cref="PageToShow"/> and <see cref="VersionToOpen"/>.
/// </summary>
internal sealed class CertificateSignaturesDialogViewModel : ReactiveObject
{
    internal CertificateSignaturesDialogViewModel(
        SignatureReport report, Func<CheckedSignature, string> technicalDetails, Func<string, int?> pageOf)
    {
        Severity = report.Severity;
        Title = report.Title;
        Message = report.Message;
        Items = report.Signatures
            .Select(s => new CertificateSignatureItem(s, technicalDetails(s), s.Result.IsAroundFile ? null : pageOf(s.Result.SignatureName), this))
            .ToList();
        CloseCommand = ReactiveCommand.Create(RequestClose);
    }

    public NoticeSeverity Severity { get; }

    public string Title { get; }

    public string Message { get; }

    /// <summary>In the order they were made.</summary>
    public IReadOnlyList<CertificateSignatureItem> Items { get; }

    /// <summary>The page to go to, from 1; null for none.</summary>
    public int? PageToShow { get; private set; }

    /// <summary>How many bytes of the file make the version to open; null for none.</summary>
    public long? VersionToOpen { get; private set; }

    /// <summary>The certificate to look at and maybe trust; null for none.</summary>
    public byte[]? CertificateToTrust { get; private set; }

    public event EventHandler? CloseRequested;

    public ReactiveCommand<Unit, Unit> CloseCommand { get; }

    internal void Show(int pageNumber)
    {
        PageToShow = pageNumber;
        RequestClose();
    }

    internal void OpenVersion(long length)
    {
        VersionToOpen = length;
        RequestClose();
    }

    internal void Trust(byte[] certificate)
    {
        CertificateToTrust = certificate;
        RequestClose();
    }

    private void RequestClose() => CloseRequested?.Invoke(this, EventArgs.Empty);
}
