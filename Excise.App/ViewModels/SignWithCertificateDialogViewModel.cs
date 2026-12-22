using Avalonia.Media;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.Core.Signatures;
using ReactiveUI;
using System;
using System.IO;
using System.Reactive;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace Excise.App.ViewModels;

/// <summary>What the Sign with Certificate window starts with (#2557).</summary>
/// <param name="CertificatePath">The certificate file used last, or null.</param>
/// <param name="Shows">What the signature showed last.</param>
/// <param name="Picture">The user's usual signature picture, or null when none is saved.</param>
/// <param name="IsNewField">The signature gets a box of its own, placed next, rather than a form's.</param>
/// <param name="HasBox">Something can show: false for a form's field that has no size.</param>
/// <param name="Note">What becomes of the signatures already in the file, or null.</param>
internal sealed record SigningChoices(
    string? CertificatePath, SignatureShows Shows, DecodedStampImage? Picture, bool IsNewField, bool HasBox, string? Note);

/// <summary>
/// The Sign with Certificate window (#2557): which certificate, what shows on the page, and why. It
/// signs nothing; the caller reads <see cref="Result"/> and goes on to placing and saving.
/// </summary>
internal sealed class SignWithCertificateDialogViewModel : ReactiveObject
{
    private readonly IFilePicker _filePicker;
    private readonly SigningChoices _start;

    public SignWithCertificateDialogViewModel(IFilePicker filePicker, SigningChoices start)
    {
        _filePicker = filePicker;
        _start = start;
        _certificatePath = start.CertificatePath;
        _shows = start.HasBox ? start.Shows : SignatureShows.Nothing;

        ChooseFileCommand = ReactiveCommand.CreateFromTask(ChooseFileAsync);
        ConfirmCommand = ReactiveCommand.CreateFromTask(ConfirmAsync);
        CancelCommand = ReactiveCommand.Create(() => CloseRequested?.Invoke(this, EventArgs.Empty));
        RefreshPreview();
    }

    public string? Note => _start.Note;

    public bool HasBox => _start.HasBox;

    // ── Certificate ─────────────────────────────────────────────────────────

    private string? _certificatePath;

    /// <summary>The chosen PKCS#12 file.</summary>
    public string? CertificatePath
    {
        get => _certificatePath;
        private set
        {
            this.RaiseAndSetIfChanged(ref _certificatePath, value);
            this.RaisePropertyChanged(nameof(CertificateText));
            this.RaisePropertyChanged(nameof(HasCertificate));
            RaiseCanConfirm();
        }
    }

    public bool HasCertificate => CertificatePath != null;

    public string CertificateText => CertificatePath is { } path
        ? Path.GetFileName(path)
        : "None chosen. It is a file ending in .p12 or .pfx.";

    private string _password = string.Empty;

    /// <summary>The certificate file's password. Never saved or logged.</summary>
    public string Password
    {
        get => _password;
        set
        {
            this.RaiseAndSetIfChanged(ref _password, value ?? string.Empty);
            Problem = null;
        }
    }

    private async Task ChooseFileAsync()
    {
        var files = await _filePicker.OpenFilesAsync(new OpenFilesRequest
        {
            Title = "Choose a Certificate",
            AllowMultiple = false,
            Filters = [FilePickerFilters.Pkcs12Certificate],
        });
        if (files is not [{ Length: > 0 } path, ..])
            return;
        CertificatePath = path;
        Password = string.Empty;
    }

    // ── What shows on the page ──────────────────────────────────────────────

    private SignatureShows _shows;
    public SignatureShows Shows
    {
        get => _shows;
        set
        {
            this.RaiseAndSetIfChanged(ref _shows, value);
            this.RaisePropertyChanged(nameof(ShowsNameAndDate));
            this.RaisePropertyChanged(nameof(ShowsPicture));
            this.RaisePropertyChanged(nameof(ShowsNothing));
            this.RaisePropertyChanged(nameof(ShowsExplanation));
            this.RaisePropertyChanged(nameof(ConfirmText));
            RefreshPreview();
        }
    }

    // A radio button that is turned off says so too; only the one turned on chooses.
    public bool ShowsNameAndDate
    {
        get => Shows == SignatureShows.NameAndDate;
        set => Choose(value, SignatureShows.NameAndDate);
    }

    public bool ShowsPicture
    {
        get => Shows == SignatureShows.PictureNameAndDate;
        set => Choose(value, SignatureShows.PictureNameAndDate);
    }

    public bool ShowsNothing
    {
        get => Shows == SignatureShows.Nothing;
        set => Choose(value, SignatureShows.Nothing);
    }

    private void Choose(bool isOn, SignatureShows shows)
    {
        if (isOn)
            Shows = shows;
    }

    /// <summary>A signature picture has to be made before it can show.</summary>
    public bool NeedsPicture => ShowsPicture && _start.Picture == null;

    public string? ShowsExplanation => Shows switch
    {
        SignatureShows.Nothing when HasBox => "The signature is as valid, and readers list it, but the page looks unsigned.",
        SignatureShows.Nothing => "This form's signature field has no box on the page.",
        SignatureShows.PictureNameAndDate when _start.Picture == null => "You have no signature picture yet. You make one in the next step.",
        _ => null,
    };

    private string _reason = string.Empty;
    public string Reason
    {
        get => _reason;
        set
        {
            this.RaiseAndSetIfChanged(ref _reason, value ?? string.Empty);
            RefreshPreview();
        }
    }

    private string _location = string.Empty;
    public string Location
    {
        get => _location;
        set
        {
            this.RaiseAndSetIfChanged(ref _location, value ?? string.Empty);
            RefreshPreview();
        }
    }

    private IImage? _preview;

    /// <summary>The box as it will look, with a stand-in for the name until the certificate is open.</summary>
    public IImage? Preview { get => _preview; private set => this.RaiseAndSetIfChanged(ref _preview, value); }

    private void RefreshPreview() => Preview = Shows == SignatureShows.Nothing
        ? null
        : new SignatureBox("Your Name", DateTimeOffset.Now, Reason, Location, ShowsPicture ? _start.Picture : null).Preview();

    // ── Continue ────────────────────────────────────────────────────────────

    /// <summary>A click on the page comes next, unless a form's box is signed or nothing shows.</summary>
    public string ConfirmText => (_start.IsNewField && Shows != SignatureShows.Nothing) || NeedsPicture ? "Continue" : "Sign...";

    public bool CanConfirm => HasCertificate && !IsBusy;

    private bool _isBusy;
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isBusy, value);
            RaiseCanConfirm();
        }
    }

    private string? _problem;
    public string? Problem { get => _problem; private set => this.RaiseAndSetIfChanged(ref _problem, value); }

    /// <summary>The opened certificate, which the caller disposes; null when the window was cancelled.</summary>
    public SigningCertificate? Result { get; private set; }

    private async Task ConfirmAsync()
    {
        if (!CanConfirm || CertificatePath is not { } path)
            return;
        IsBusy = true;
        Problem = null;
        try
        {
            var password = Password;
            var certificate = await Task.Run(() => SigningCertificate.FromFile(path, password));
            if (certificate.Problem(DateTimeOffset.Now) is { } problem)
            {
                certificate.Dispose();
                Problem = $"This certificate can't sign. {problem}";
                return;
            }
            Result = certificate;
        }
        catch (CryptographicException)
        {
            Problem = "The password is wrong, or this is not a certificate file.";
            return;
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            Problem = $"The certificate could not be opened. {ex.Message}";
            return;
        }
        finally
        {
            IsBusy = false;
        }

        if (_isClosed)
        {
            // Cancelled while the file was being opened.
            Result.Dispose();
            Result = null;
            return;
        }
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private bool _isClosed;

    /// <summary>The window has closed, by whichever way.</summary>
    internal void Closed()
    {
        _isClosed = true;
        _password = string.Empty;
    }

    private void RaiseCanConfirm() => this.RaisePropertyChanged(nameof(CanConfirm));

    /// <summary>Raised when the window should close.</summary>
    public event EventHandler? CloseRequested;

    public ReactiveCommand<Unit, Unit> ChooseFileCommand { get; }
    public ReactiveCommand<Unit, Unit> ConfirmCommand { get; }
    public ReactiveCommand<Unit, Unit> CancelCommand { get; }
}
