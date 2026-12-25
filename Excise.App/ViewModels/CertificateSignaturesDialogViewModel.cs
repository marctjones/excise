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
            ? string.Create(CultureInfo.CurrentCulture, $"{(result.IsTimestamp ? "Dated" : "Signed")} {time.ToLocalTime():f}")
            : null;
        Reason = string.IsNullOrWhiteSpace(result.Reason) ? null : $"Reason: {UnicodeTextSafety.EscapeForDisplay(result.Reason)}";
        TechnicalDetails = technicalDetails;
        CanShow = pageNumber != null;
        CanOpenVersion = result is { SignedLength: > 0, CoversWholeDocument: false };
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

    public string? Reason { get; }

    public string TechnicalDetails { get; }

    public bool CanShow { get; }

    /// <summary>The file has more in it than this signature covers, so there is an earlier version to see.</summary>
    public bool CanOpenVersion { get; }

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
            .Select(s => new CertificateSignatureItem(s, technicalDetails(s), pageOf(s.Result.SignatureName), this))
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

    private void RequestClose() => CloseRequested?.Invoke(this, EventArgs.Empty);
}
