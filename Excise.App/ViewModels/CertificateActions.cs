using System.Reactive;
using ReactiveUI;
using System;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using Excise.App.Services;
using Excise.App.Services.Host;
using Microsoft.Extensions.Logging;

namespace Excise.App.ViewModels;

/// <summary>
/// Tools ▸ Certificates…: the user's own certificates, making one, and whom they trust. Signing with one is
/// <see cref="CertificateSigningActions"/>'s, checking signatures <see cref="SignatureNoticeViewModel"/>'s.
/// </summary>
internal sealed class CertificateActions(
    ILogger logger, KnownCertificates known, IInstalledCertificates installed, IFilePicker filePicker,
    IDialogPresenter dialogs, ITextClipboard clipboard, ISettingsStore settingsStore)
{
    /// <summary>Tools ▸ Certificates.</summary>
    public ReactiveCommand<Unit, Unit> ManageCertificatesCommand => field ??= ReactiveCommand.CreateFromTask(ManageAsync);

    /// <summary>The list, and what was chosen in it, until it is closed.</summary>
    public async Task ManageAsync()
    {
        string? status = null;
        while (true)
        {
            var list = new CertificatesDialogViewModel(known, installed, filePicker, clipboard, status);
            await dialogs.ShowDialogAsync(list);
            status = null;
            if (list.WantsNew)
                status = await CreateAsync() is { } made ? Describe(made) : null;
            else if (list.WantsToTrust)
                status = await TrustFileAsync();
            else
                return;
        }
    }

    /// <summary>Ask for a new certificate, which Sign with Certificate then offers first. Null when cancelled.</summary>
    public async Task<NewCertificate?> CreateAsync()
    {
        var dialog = new NewCertificateDialogViewModel(logger, filePicker, installed);
        await dialogs.ShowDialogAsync(dialog);
        if (dialog.Result is not { } made)
            return null;
        known.Add(new KnownCertificate { Role = CertificateRole.Mine, Certificate = made.Certificate, KeyFile = made.KeyFile });
        settingsStore.Update(s =>
        {
            s.SigningCertificateThumbprint = made.InstalledThumbprint;
            s.SigningCertificatePath = made.InstalledThumbprint == null ? made.KeyFile : null;
        });
        return made;
    }

    /// <summary>What to know about a certificate just made.</summary>
    internal string Describe(NewCertificate made) =>
        made.IsInstallFailed
            ? UiText.Format(Strings.TheCertificateIsSavedButIt, installed.PlaceName)
            : Strings.YourCertificateIsReadyKeepIts;

    /// <summary>Show a certificate and its fingerprint, and keep it as trusted if the user says so.</summary>
    public async Task<bool> TrustAsync(byte[] certificate)
    {
        using var read = X509CertificateLoader.LoadCertificate(certificate);
        return await TrustAsync(read) == true;
    }

    /// <summary>True when trusted, null when it could not be saved.</summary>
    private async Task<bool?> TrustAsync(X509Certificate2 certificate)
    {
        var dialog = new TrustCertificateDialogViewModel(certificate, DateTimeOffset.Now);
        await dialogs.ShowDialogAsync(dialog);
        if (!dialog.IsTrusted)
            return false;
        return known.Add(new KnownCertificate
        {
            Role = dialog.IsIssuer ? CertificateRole.Issuer : CertificateRole.Person,
            Certificate = certificate.RawData,
        }) ? true : null;
    }

    private async Task<string?> TrustFileAsync()
    {
        var files = await filePicker.OpenFilesAsync(new OpenFilesRequest
        {
            Title = Strings.ChooseACertificateToTrust,
            AllowMultiple = false,
            Filters = [FilePickerFilters.PublicCertificate],
        });
        if (files is not [{ Length: > 0 } path, ..])
            return null;

        X509Certificate2 certificate;
        try
        {
            certificate = await Task.Run(() => X509CertificateLoader.LoadCertificateFromFile(path));
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            logger.LogWarning(ex, "Not a certificate: {Path}", path);
            return Strings.ThatFileIsNotACertificate;
        }

        using (certificate)
        {
            if (certificate.NotAfter < DateTime.Now)
                return UiText.Format(Strings.SCertificateHasExpiredAskFor, CertificateText.NameOf(certificate));
            // A chain must end at a certificate that vouches for itself.
            if (CertificateText.IsIssuer(certificate) && !CertificateText.IsSelfIssued(certificate))
                return UiText.Format(Strings.ThisCertificateWasItselfIssuedBy, CertificateText.IssuerOf(certificate));
            return await TrustAsync(certificate) switch
            {
                true => UiText.Format(Strings.YouNowTrust, CertificateText.NameOf(certificate)),
                null => Strings.TheChangeCouldNotBeSaved,
                false => null,
            };
        }
    }
}
