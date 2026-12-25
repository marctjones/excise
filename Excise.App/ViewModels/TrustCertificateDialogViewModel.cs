using System;
using System.Reactive;
using System.Security.Cryptography.X509Certificates;
using Excise.App.Services;
using Excise.Core.Signatures;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The Trust window: whose certificate it says it is, and its fingerprint to compare with the owner.
/// A name in a certificate proves nothing by itself, so Trust waits until the user says they compared.
/// </summary>
internal sealed class TrustCertificateDialogViewModel : ReactiveObject
{
    public TrustCertificateDialogViewModel(X509Certificate2 certificate, DateTimeOffset now)
    {
        Name = CertificateText.NameOf(certificate);
        IsIssuer = CertificateText.IsIssuer(certificate);
        Detail = CertificateText.Detail(certificate, now);
        Fingerprint = CertificateFingerprint.Of(certificate.RawData);
        TrustCommand = ReactiveCommand.Create(() =>
        {
            if (!HasCompared)
                return;
            IsTrusted = true;
            CloseRequested?.Invoke(this, EventArgs.Empty);
        });
        CancelCommand = ReactiveCommand.Create(() => CloseRequested?.Invoke(this, EventArgs.Empty));
    }

    public string Name { get; }

    public bool IsIssuer { get; }

    public string Detail { get; }

    public string Fingerprint { get; }

    public string Heading => $"Trust {Name}?";

    public string Explanation => IsIssuer
        ? $"Anyone can make a certificate with this name on it. Ask the people who run {Name} for its SHA-256 fingerprint, by phone or in person, and compare it with this one. Excise will then recognise every certificate it issued."
        : $"Anyone can make a certificate with this name on it. Ask {Name} for the SHA-256 fingerprint of their certificate, by phone or in person, and compare it with this one. Don't use a phone number or address from the PDF itself.";

    private bool _hasCompared;

    /// <summary>The user says the two fingerprints are the same.</summary>
    public bool HasCompared { get => _hasCompared; set => this.RaiseAndSetIfChanged(ref _hasCompared, value); }

    /// <summary>The user chose Trust.</summary>
    public bool IsTrusted { get; private set; }

    public event EventHandler? CloseRequested;

    public ReactiveCommand<Unit, Unit> TrustCommand { get; }
    public ReactiveCommand<Unit, Unit> CancelCommand { get; }
}
