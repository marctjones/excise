using System;
using System.IO;
using System.Linq;
using System.Reactive;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.Core.IO;
using Excise.Core.Signatures;
using Microsoft.Extensions.Logging;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>A certificate the user just made.</summary>
/// <param name="Certificate">Without its private key (DER).</param>
/// <param name="KeyFile">The password-protected file that has the key.</param>
/// <param name="InstalledThumbprint">Its fingerprint in the system's list, or null when it is only in the file.</param>
/// <param name="IsInstallFailed">It should have been installed too, but was not.</param>
internal sealed record NewCertificate(byte[] Certificate, string KeyFile, string? InstalledThumbprint, bool IsInstallFailed);

/// <summary>
/// The New Certificate window: a self-signed certificate, saved as a file with a password, which is the
/// backup, and installed where the system keeps certificates, which saves typing it at each signing.
/// </summary>
internal sealed class NewCertificateDialogViewModel : ReactiveObject
{
    internal const int ShortestPassword = 8;

    private readonly ILogger _logger;
    private readonly IFilePicker _filePicker;
    private readonly IInstalledCertificates _installed;

    public NewCertificateDialogViewModel(ILogger logger, IFilePicker filePicker, IInstalledCertificates installed)
    {
        _logger = logger;
        _filePicker = filePicker;
        _installed = installed;
        CreateCommand = ReactiveCommand.CreateFromTask(CreateAsync);
        CancelCommand = ReactiveCommand.Create(() => CloseRequested?.Invoke(this, EventArgs.Empty));
    }

    private string _name = string.Empty;
    public string Name { get => _name; set => Set(ref _name, value); }

    private string _organization = string.Empty;
    public string Organization { get => _organization; set => Set(ref _organization, value); }

    private string _email = string.Empty;
    public string Email { get => _email; set => Set(ref _email, value); }

    private string _password = string.Empty;

    /// <summary>Protects the file. Never saved or logged.</summary>
    public string Password { get => _password; set => Set(ref _password, value); }

    private string _repeatedPassword = string.Empty;
    public string RepeatedPassword { get => _repeatedPassword; set => Set(ref _repeatedPassword, value); }

    public string PasswordHelp => $"At least {ShortestPassword} characters. Nobody can recover it, so keep it somewhere safe.";

    /// <summary>Where the certificate goes.</summary>
    public string PlaceText => _installed.PlaceName is { } place
        ? $"You choose where to save the file next. The certificate is also added to {place}, so that you don't need the file each time you sign."
        : "You choose where to save the file next. You need the file and its password each time you sign.";

    public bool CanCreate => !IsBusy && Name.Trim().Length > 0 && Password.Length > 0;

    private bool _isBusy;
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isBusy, value);
            this.RaisePropertyChanged(nameof(CanCreate));
        }
    }

    private string? _problem;
    public string? Problem { get => _problem; private set => this.RaiseAndSetIfChanged(ref _problem, value); }

    /// <summary>Null when the window was cancelled.</summary>
    public NewCertificate? Result { get; private set; }

    public event EventHandler? CloseRequested;

    public ReactiveCommand<Unit, Unit> CreateCommand { get; }
    public ReactiveCommand<Unit, Unit> CancelCommand { get; }

    private void Set(ref string field, string? value, [System.Runtime.CompilerServices.CallerMemberName] string? property = null)
    {
        this.RaiseAndSetIfChanged(ref field, value ?? string.Empty, property);
        Problem = null;
        this.RaisePropertyChanged(nameof(CanCreate));
    }

    private string? WhatIsWrong()
    {
        var email = Email.Trim();
        // A certificate holds an address as plain ASCII.
        if (email.Length > 0 && (!email.All(c => char.IsAscii(c) && c > ' ') || email.IndexOf('@', StringComparison.Ordinal) is < 1 || email.EndsWith('@')))
            return "The email address is not complete.";
        if (Password.Length < ShortestPassword)
            return $"The password needs at least {ShortestPassword} characters.";
        return Password == RepeatedPassword ? null : "The two passwords are not the same.";
    }

    private async Task CreateAsync()
    {
        if (!CanCreate)
            return;
        Problem = WhatIsWrong();
        if (Problem != null)
            return;

        var (name, organization, email, password) = (Name.Trim(), Organization.Trim(), Email.Trim(), Password);
        IsBusy = true;
        try
        {
            var path = await _filePicker.SaveFileAsync(new SaveFileRequest
            {
                Title = "Save Your Certificate",
                DefaultExtension = "p12",
                // The year keeps a renewed certificate from replacing the one it follows.
                SuggestedFileName = AttachmentFileNames.ToSafeFileName(
                    string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{name.Replace('/', '-').Replace('\\', '-')} certificate {DateTime.Now:yyyy}.p12"), 1),
                Filters = [FilePickerFilters.Pkcs12Certificate],
            });
            if (string.IsNullOrEmpty(path))
                return;
            Result = await Task.Run(() => Create(name, organization, email, password, path));
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            _logger.LogError(ex, "Could not make a certificate");
            Problem = $"The certificate could not be saved. {ex.Message}";
            return;
        }
        finally
        {
            IsBusy = false;
        }
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private NewCertificate Create(string name, string organization, string email, string password, string path)
    {
        using var certificate = SigningCertificateFactory.CreateForPerson(name, organization, email);
        var file = SigningCertificateFactory.ToPkcs12(certificate, password);
        // The file first: without it there would be no backup of an installed key.
        AtomicFileReplace.Write(path, stream => stream.Write(file));
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        if (_installed.PlaceName == null)
            return new NewCertificate(certificate.RawData, path, null, IsInstallFailed: false);
        try
        {
            _installed.Add(file, password);
            return new NewCertificate(certificate.RawData, path, certificate.Thumbprint, IsInstallFailed: false);
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            _logger.LogWarning(ex, "The new certificate could not be installed");
            return new NewCertificate(certificate.RawData, path, null, IsInstallFailed: true);
        }
    }

    /// <summary>The window has closed.</summary>
    internal void Closed() => _password = _repeatedPassword = string.Empty;
}
