using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reactive;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.Core.Signatures;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>One row of the Certificates window.</summary>
internal sealed class CertificateItem : ReactiveObject
{
    /// <param name="known">What Excise keeps about it; null for one that is only installed.</param>
    internal CertificateItem(X509Certificate2 certificate, KnownCertificate? known, bool isInstalled, CertificatesDialogViewModel owner)
    {
        var now = DateTimeOffset.Now;
        Known = known;
        Certificate = certificate.RawData;
        Name = CertificateText.NameOf(certificate);
        Detail = CertificateText.Detail(certificate, now);
        IsWarning = CertificateText.IsExpiringOrExpired(certificate, now);
        Fingerprint = CertificateFingerprint.Of(certificate.RawData);
        var isMine = known is null or { Role: CertificateRole.Mine };
        Note = known switch
        {
            { Role: CertificateRole.Issuer } => "Issuer: every certificate it issued is trusted.",
            { KeyFile: { } file } => $"Its private key is in {file}",
            _ => null,
        };
        CanExport = isMine;
        // An installed one is the system's to delete.
        CanRemove = known != null && !(isMine && isInstalled);
        RemoveText = isMine ? "Remove from List" : "Stop Trusting";
        RemoveQuestion = isMine ? "Remove it from this list? Its file is not deleted." : "Stop trusting it?";
        CopyCommand = ReactiveCommand.CreateFromTask(() => owner.CopyFingerprintAsync(this));
        ExportCommand = ReactiveCommand.CreateFromTask(() => owner.ExportAsync(this));
        AskRemoveCommand = ReactiveCommand.Create(() => { IsConfirmingRemoval = true; });
        KeepCommand = ReactiveCommand.Create(() => { IsConfirmingRemoval = false; });
        RemoveCommand = ReactiveCommand.Create(() => owner.Remove(this));
    }

    internal KnownCertificate? Known { get; }

    internal byte[] Certificate { get; }

    public string Name { get; }

    public string Detail { get; }

    /// <summary>It has expired, or soon will.</summary>
    public bool IsWarning { get; }

    public string? Note { get; }

    public string Fingerprint { get; }

    public bool CanExport { get; }

    public bool CanRemove { get; }

    public string RemoveText { get; }

    public string RemoveQuestion { get; }

    private bool _isConfirmingRemoval;

    /// <summary>The row asks before it goes.</summary>
    public bool IsConfirmingRemoval
    {
        get => _isConfirmingRemoval;
        private set => this.RaiseAndSetIfChanged(ref _isConfirmingRemoval, value);
    }

    public ReactiveCommand<Unit, Unit> CopyCommand { get; }
    public ReactiveCommand<Unit, Unit> ExportCommand { get; }
    public ReactiveCommand<Unit, Unit> AskRemoveCommand { get; }
    public ReactiveCommand<Unit, Unit> KeepCommand { get; }
    public ReactiveCommand<Unit, Unit> RemoveCommand { get; }
}

/// <summary>
/// The Certificates window: the user's own, to sign with, and the people and issuers they trust. Making
/// one and trusting one happen after it closes, through <see cref="WantsNew"/> and <see cref="WantsToTrust"/>.
/// </summary>
internal sealed class CertificatesDialogViewModel : ReactiveObject
{
    private readonly KnownCertificates _known;
    private readonly IFilePicker _filePicker;
    private readonly ITextClipboard _clipboard;

    /// <param name="status">What came of the last thing the user did, or null.</param>
    public CertificatesDialogViewModel(
        KnownCertificates known, IInstalledCertificates installed, IFilePicker filePicker, ITextClipboard clipboard, string? status = null)
    {
        _known = known;
        _filePicker = filePicker;
        _clipboard = clipboard;
        _status = status;
        NewCommand = ReactiveCommand.Create(() =>
        {
            WantsNew = true;
            RequestClose();
        });
        TrustCommand = ReactiveCommand.Create(() =>
        {
            WantsToTrust = true;
            RequestClose();
        });
        CloseCommand = ReactiveCommand.Create(RequestClose);
        Loading = LoadAsync(installed);
    }

    public ObservableCollection<CertificateItem> Mine { get; } = [];

    public ObservableCollection<CertificateItem> Trusted { get; } = [];

    /// <summary>Reading the certificates, which goes on after the window has opened.</summary>
    internal Task Loading { get; }

    private string? _mineText = "Looking for certificates on this computer...";

    /// <summary>What the first list says instead of certificates, or null.</summary>
    public string? MineText { get => _mineText; private set => this.RaiseAndSetIfChanged(ref _mineText, value); }

    public bool IsNobodyTrusted => Trusted.Count == 0;

    private string? _status;
    public string? Status { get => _status; private set => this.RaiseAndSetIfChanged(ref _status, value); }

    public bool WantsNew { get; private set; }

    public bool WantsToTrust { get; private set; }

    public event EventHandler? CloseRequested;

    public ReactiveCommand<Unit, Unit> NewCommand { get; }
    public ReactiveCommand<Unit, Unit> TrustCommand { get; }
    public ReactiveCommand<Unit, Unit> CloseCommand { get; }

    private async Task LoadAsync(IInstalledCertificates installed)
    {
        var known = _known.List();
        foreach (var trusted in known.Where(c => c.Role != CertificateRole.Mine))
            AddRow(Trusted, trusted.Certificate, trusted, isInstalled: false);

        List<byte[]> found = [];
        var isUnread = false;
        try
        {
            found = await Task.Run(() =>
            {
                var usable = installed.Read().Usable;
                var certificates = usable.Select(c => c.Certificate.RawData).ToList();
                foreach (var certificate in usable)
                    certificate.Dispose();
                return certificates;
            });
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            isUnread = true;
        }

        var mine = known.Where(c => c.Role == CertificateRole.Mine).ToList();
        foreach (var certificate in found)
            AddRow(Mine, certificate, mine.Find(c => c.Certificate.AsSpan().SequenceEqual(certificate)), isInstalled: true);
        foreach (var file in mine.Where(c => !found.Exists(f => f.AsSpan().SequenceEqual(c.Certificate))))
            AddRow(Mine, file.Certificate, file, isInstalled: false);
        MineText = isUnread ? "The certificates on this computer could not be read." : NoneOfMine;
    }

    private string? NoneOfMine => Mine.Count == 0 ? "You have no certificate to sign with yet." : null;

    private void AddRow(ObservableCollection<CertificateItem> rows, byte[] certificate, KnownCertificate? known, bool isInstalled)
    {
        try
        {
            using var read = X509CertificateLoader.LoadCertificate(certificate);
            rows.Add(new CertificateItem(read, known, isInstalled, this));
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            Status = "One certificate could not be read.";
        }
    }

    internal async Task CopyFingerprintAsync(CertificateItem item) =>
        Status = await _clipboard.SetTextAsync(new CopiedText(item.Fingerprint, null))
            ? $"The fingerprint of {item.Name}'s certificate is copied."
            : "The fingerprint could not be copied.";

    /// <summary>Save the certificate without its private key, to send to somebody.</summary>
    internal async Task ExportAsync(CertificateItem item)
    {
        var path = await _filePicker.SaveFileAsync(new SaveFileRequest
        {
            Title = "Save Certificate to Share",
            DefaultExtension = "cer",
            SuggestedFileName = AttachmentFileNames.ToSafeFileName($"{item.Name.Replace('/', '-').Replace('\\', '-')}.cer", 1),
            Filters = [FilePickerFilters.PublicCertificate],
        });
        if (string.IsNullOrEmpty(path))
            return;
        try
        {
            Excise.Core.IO.AtomicFileReplace.Write(path, stream => stream.Write(item.Certificate));
            Status = $"Saved {Path.GetFileName(path)}. It holds no private key, so you can send it to anyone.";
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            Status = $"The certificate could not be saved. {ex.Message}";
        }
    }

    internal void Remove(CertificateItem item)
    {
        if (item.Known is not { } known)
            return;
        if (!_known.Remove(known))
        {
            Status = "The change could not be saved. Check that your disk is not full.";
            return;
        }
        Mine.Remove(item);
        Trusted.Remove(item);
        Status = null;
        MineText = NoneOfMine;
        this.RaisePropertyChanged(nameof(IsNobodyTrusted));
    }

    private void RequestClose() => CloseRequested?.Invoke(this, EventArgs.Empty);
}
