using Avalonia.Media;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.Core.Signatures;
using ReactiveUI;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reactive;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;

namespace Excise.App.ViewModels;

/// <summary>What the Sign with Certificate window starts with (#2557).</summary>
/// <param name="CertificatePath">The certificate file used last, or null.</param>
/// <param name="InstalledThumbprint">The fingerprint of the installed certificate used last, or null when it was a file.</param>
/// <param name="Shows">What the signature showed last.</param>
/// <param name="Picture">The user's usual signature picture, or null when none is saved.</param>
/// <param name="IsNewField">The signature gets a box of its own, placed next, rather than a form's.</param>
/// <param name="HasBox">Something can show: false for a form's field that has no size.</param>
/// <param name="Note">What becomes of the signatures already in the file, or null.</param>
/// <param name="EmptyBoxesLeft">How many signature boxes stay empty after this signature.</param>
internal sealed record SigningChoices(
    string? CertificatePath, string? InstalledThumbprint, SignatureShows Shows, DecodedStampImage? Picture,
    bool IsNewField, bool HasBox, string? Note, int EmptyBoxesLeft = 0);

/// <summary>A row in the Sign with Certificate window: an installed certificate (#2559) or a file.</summary>
internal sealed class CertificateChoice
{
    public CertificateChoice(SigningCertificate installed)
    {
        Installed = installed;
        Name = installed.Name;
        Detail = CertificateText.Detail(installed.Certificate, DateTimeOffset.Now);
    }

    public CertificateChoice(string path)
    {
        Path = path;
        Name = System.IO.Path.GetFileName(path);
        Detail = "Certificate file";
    }

    public SigningCertificate? Installed { get; }

    public string? Path { get; }

    public string Name { get; }

    public string Detail { get; }

    // What a screen reader says for the row.
    public override string ToString() => $"{Name}, {Detail}";
}

/// <summary>
/// The Sign with Certificate window (#2557): which certificate, what shows on the page, and why. It
/// signs nothing; the caller reads <see cref="Result"/> and goes on to placing and saving.
/// </summary>
internal sealed class SignWithCertificateDialogViewModel : ReactiveObject
{
    private readonly IFilePicker _filePicker;
    private readonly SigningChoices _start;

    public SignWithCertificateDialogViewModel(
        IFilePicker filePicker, IInstalledCertificates installed, SigningChoices start)
    {
        _filePicker = filePicker;
        _start = start;
        if (start.CertificatePath is { } file)
        {
            OfferFile(file);
            if (start.InstalledThumbprint == null)
                _selected = Certificates[^1];
        }
        _shows = start.HasBox ? start.Shows : SignatureShows.Nothing;

        ChooseFileCommand = ReactiveCommand.CreateFromTask(ChooseFileAsync);
        NewCommand = ReactiveCommand.Create(() =>
        {
            WantsNew = true;
            CloseRequested?.Invoke(this, EventArgs.Empty);
        });
        ConfirmCommand = ReactiveCommand.CreateFromTask(ConfirmAsync);
        CancelCommand = ReactiveCommand.Create(() => CloseRequested?.Invoke(this, EventArgs.Empty));
        RefreshPreview();
        Loading = LoadInstalledAsync(installed);
    }

    public string? Note => _start.Note;

    public bool HasBox => _start.HasBox;

    // ── Certificate ─────────────────────────────────────────────────────────

    /// <summary>The installed certificates, then the file chosen last.</summary>
    public ObservableCollection<CertificateChoice> Certificates { get; } = [];

    private CertificateChoice? _selected;
    public CertificateChoice? Selected
    {
        get => _selected;
        set
        {
            if (ReferenceEquals(_selected, value))
                return;
            this.RaiseAndSetIfChanged(ref _selected, value);
            this.RaisePropertyChanged(nameof(HasCertificate));
            this.RaisePropertyChanged(nameof(NeedsPassword));
            Problem = null;
            RaiseCanConfirm();
            RefreshPreview();
        }
    }

    public bool HasCertificate => Selected != null;

    /// <summary>A file asks here; the system asks for an installed one itself, when it wants to.</summary>
    public bool NeedsPassword => Selected?.Path != null;

    /// <summary>The chosen PKCS#12 file, or null.</summary>
    public string? CertificatePath => Selected?.Path;

    /// <summary>The fingerprint of the chosen installed certificate, or null.</summary>
    public string? InstalledThumbprint => Selected?.Installed?.Certificate.Thumbprint;

    /// <summary>Reading the installed certificates, which goes on after the window has opened.</summary>
    internal Task Loading { get; }

    private string? _listText = "Looking for certificates on this computer...";

    /// <summary>What the list says instead of certificates, or null.</summary>
    public string? ListText { get => _listText; private set => this.RaiseAndSetIfChanged(ref _listText, value); }

    private IReadOnlyList<string> _leftOut = [];

    /// <summary>The installed certificates that cannot sign, each with its reason.</summary>
    public IReadOnlyList<string> LeftOut
    {
        get => _leftOut;
        private set
        {
            this.RaiseAndSetIfChanged(ref _leftOut, value);
            this.RaisePropertyChanged(nameof(LeftOutText));
        }
    }

    public string? LeftOutText => LeftOut.Count switch
    {
        0 => null,
        1 => "1 certificate on this computer can't sign",
        var several => string.Create(CultureInfo.CurrentCulture, $"{several} certificates on this computer can't sign"),
    };

    private async Task LoadInstalledAsync(IInstalledCertificates installed)
    {
        InstalledCertificateList found;
        try
        {
            found = await Task.Run(installed.Read);
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            ListText = "The certificates on this computer could not be read.";
            return;
        }

        if (_isClosed)
        {
            foreach (var certificate in found.Usable)
                certificate.Dispose();
            return;
        }
        for (var i = 0; i < found.Usable.Count; i++)
            Certificates.Insert(i, new CertificateChoice(found.Usable[i]));
        LeftOut = found.LeftOut;
        ListText = found.Usable.Count == 0 ? "No signing certificates on this computer." : null;
        // The one used last, unless the user has already chosen.
        Selected ??= Certificates.FirstOrDefault(c => c.Installed is { } i && i.Certificate.Thumbprint == _start.InstalledThumbprint)
            ?? Certificates.FirstOrDefault(c => c.Path != null)
            ?? Certificates.FirstOrDefault();
    }

    private void OfferFile(string path)
    {
        if (Certificates.FirstOrDefault(c => c.Path != null) is { } earlier)
            Certificates.Remove(earlier);
        Certificates.Add(new CertificateChoice(path));
    }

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
        OfferFile(path);
        Selected = Certificates[^1];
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

    // ── Locking ─────────────────────────────────────────────────────────────

    private bool _locksDocument;

    /// <summary>
    /// Allow no changes after this signature (#2663). Off each time the window opens: it cannot be taken back,
    /// and it shuts out whoever signs next.
    /// </summary>
    public bool LocksDocument
    {
        get => _locksDocument;
        set
        {
            this.RaiseAndSetIfChanged(ref _locksDocument, value);
            this.RaisePropertyChanged(nameof(LockWarning));
        }
    }

    /// <summary>Who could not sign any more, when the document gets locked with signature boxes still empty.</summary>
    public string? LockWarning => (LocksDocument, _start.EmptyBoxesLeft) switch
    {
        (false, _) or (_, 0) => null,
        (_, 1) => "This form has another signature box, which is still empty. Nobody can sign there once you lock the document.",
        (_, var several) => string.Create(CultureInfo.CurrentCulture,
            $"This form has {several} other signature boxes, which are still empty. Nobody can sign there once you lock the document."),
    };

    private IImage? _preview;

    /// <summary>The box as it will look, with a stand-in for the name when it is in a file not opened yet.</summary>
    public IImage? Preview { get => _preview; private set => this.RaiseAndSetIfChanged(ref _preview, value); }

    private void RefreshPreview() => Preview = Shows == SignatureShows.Nothing
        ? null
        : new SignatureBox(Selected?.Installed?.Name ?? "Your Name", DateTimeOffset.Now, Reason, Location, ShowsPicture ? _start.Picture : null).Preview();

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
        if (!CanConfirm || Selected is not { } selected)
            return;
        IsBusy = true;
        Problem = null;
        try
        {
            var password = Password;
            var certificate = await Task.Run(() =>
            {
                var chosen = selected.Installed ?? SigningCertificate.FromFile(selected.Path!, password);
                chosen.FindIssuers();
                return chosen;
            });
            if (certificate.Problem(DateTimeOffset.Now) is { } problem)
            {
                if (selected.Installed == null)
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
        if (IsBusy)
            return; // The one being opened is still in use; ConfirmAsync disposes it.
        foreach (var choice in Certificates.Where(c => c.Installed != null && c.Installed != Result))
            choice.Installed!.Dispose();
    }

    private void RaiseCanConfirm() => this.RaisePropertyChanged(nameof(CanConfirm));

    /// <summary>The window closed to make a new certificate, and opens again after that.</summary>
    public bool WantsNew { get; private set; }

    /// <summary>Raised when the window should close.</summary>
    public event EventHandler? CloseRequested;

    public ReactiveCommand<Unit, Unit> ChooseFileCommand { get; }
    public ReactiveCommand<Unit, Unit> NewCommand { get; }
    public ReactiveCommand<Unit, Unit> ConfirmCommand { get; }
    public ReactiveCommand<Unit, Unit> CancelCommand { get; }
}
