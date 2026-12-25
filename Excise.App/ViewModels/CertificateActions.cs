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
            ? $"The certificate is saved, but it could not be added to {installed.PlaceName}. Choose its file when you sign."
            : "Your certificate is ready. Keep its file and password: together they are the only backup.";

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
            Title = "Choose a Certificate to Trust",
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
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            logger.LogWarning(ex, "Not a certificate: {Path}", path);
            return "That file is not a certificate.";
        }

        using (certificate)
        {
            if (certificate.NotAfter < DateTime.Now)
                return $"{CertificateText.NameOf(certificate)}'s certificate has expired. Ask for a current one.";
            // A chain must end at a certificate that vouches for itself.
            if (CertificateText.IsIssuer(certificate) && !CertificateText.IsSelfIssued(certificate))
                return $"This certificate was itself issued by {CertificateText.IssuerOf(certificate)}. Add that issuer's certificate instead.";
            return await TrustAsync(certificate) switch
            {
                true => $"You now trust {CertificateText.NameOf(certificate)}.",
                null => "The change could not be saved. Check that your disk is not full.",
                false => null,
            };
        }
    }
}
