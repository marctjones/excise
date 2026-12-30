using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using AwesomeAssertions;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.App.Tests.Utilities;
using Excise.App.Tests.Utilities.Fakes;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Signatures;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>Tools > Certificates: making one, sharing it, and trusting other people's.</summary>
[Collection("AvaloniaTests")]
public sealed class CertificatesTests : IDisposable
{
    private const string Password = "long enough";

    private readonly string _dir = Directory.CreateTempSubdirectory("excise-certificates-").FullName;
    private readonly ShownWindowTracker _windows = new();
    private readonly Presenter _dialogs = new();
    private readonly RecordingFilePicker _picker = new();
    private readonly FakeTextClipboard _clipboard = new();
    private readonly InMemorySettingsStore _settings = new();
    private readonly Store _installed = new();
    private readonly KnownCertificates _known = new(NullLogger<KnownCertificates>.Instance);
    private readonly CertificateActions _certificates;

    public CertificatesTests()
    {
        File.Delete(AppPaths.CertificatesPath);
        _certificates = new CertificateActions(NullLogger.Instance, _known, _installed, _picker, _dialogs, _clipboard, _settings);
    }

    public void Dispose()
    {
        _windows.Dispose();
        File.Delete(AppPaths.CertificatesPath);
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private string KeyFile => Path.Combine(_dir, "ann.p12");

    private async Task<NewCertificate?> MakeAsync(string name = "Lee, Ann = Partner")
    {
        _picker.WillSave(KeyFile);
        _dialogs.AnswerAsync = async dialog =>
        {
            var window = (NewCertificateDialogViewModel)dialog;
            (window.Name, window.Organization, window.Email) = (name, "Lee & Co", "ann@example.com");
            window.Password = window.RepeatedPassword = Password;
            await window.CreateCommand.Execute();
            window.Problem.Should().BeNull();
        };
        return await _certificates.CreateAsync();
    }

    // ── making one ──────────────────────────────────────────────────────────

    [FixedAvaloniaFact]
    public async Task ANewCertificate_IsSavedWithItsPassword_AndInstalled()
    {
        _installed.PlaceName = "your keychain";

        var made = await MakeAsync();

        using var file = SigningCertificate.FromFile(KeyFile, Password);
        file.Name.Should().Be("Lee, Ann = Partner", "the name is taken as it was typed");
        file.Problem(DateTimeOffset.Now).Should().BeNull();
        file.Certificate.GetNameInfo(X509NameType.EmailName, forIssuer: false).Should().Be("ann@example.com");
        file.Certificate.NotAfter.Should().BeAfter(DateTime.Now.AddYears(2));
        AWrongPasswordIsRefused(KeyFile);
        if (!OperatingSystem.IsWindows())
            File.GetUnixFileMode(KeyFile).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite, "it holds a private key");

        _installed.Added.Should().ContainSingle();
        made!.IsInstallFailed.Should().BeFalse();
        _settings.Current.SigningCertificateThumbprint.Should().Be(file.Certificate.Thumbprint, "signing offers it first");
        _known.List().Should().ContainSingle().Which.Role.Should().Be(CertificateRole.Mine);
        File.ReadAllText(AppPaths.CertificatesPath).Should().NotContain(Password);
    }

    private static void AWrongPasswordIsRefused(string path) =>
        ((Action)(() => SigningCertificate.FromFile(path, "wrong").Dispose())).Should().Throw<CryptographicException>();

    [FixedAvaloniaFact]
    public async Task WhenItCannotBeInstalled_TheFileIsKept_AndOfferedForSigning()
    {
        _installed.PlaceName = "your keychain";
        _installed.Fails = true;

        var made = await MakeAsync();

        made!.IsInstallFailed.Should().BeTrue();
        _certificates.Describe(made).Should().Contain("could not be added to your keychain");
        File.Exists(KeyFile).Should().BeTrue();
        _settings.Current.SigningCertificatePath.Should().Be(KeyFile);
        _settings.Current.SigningCertificateThumbprint.Should().BeNull();
    }

    [FixedAvaloniaTheory]
    [InlineData("short", "short", "", "at least 8")]
    [InlineData(Password, "something else", "", "not the same")]
    [InlineData(Password, Password, "ann", "email")]
    public async Task AMistake_IsNamed_AndNothingIsWritten(string password, string again, string email, string problem)
    {
        var vm = new NewCertificateDialogViewModel(NullLogger.Instance, _picker, _installed);
        var window = _windows.Show(new NewCertificateDialog { DataContext = vm });
        vm.CanCreate.Should().BeFalse();
        (vm.Name, vm.Password, vm.RepeatedPassword, vm.Email) = ("Ann Lee", password, again, email);

        await vm.CreateCommand.Execute();

        vm.Problem.Should().Contain(problem);
        _picker.SaveRequests.Should().BeEmpty();
        window.IsVisible.Should().BeTrue();
    }

    [FixedAvaloniaFact]
    public async Task CancellingTheFile_MakesNothing()
    {
        var vm = new NewCertificateDialogViewModel(NullLogger.Instance, _picker, _installed)
        { Name = "Ann Lee", Password = Password, RepeatedPassword = Password };
        await vm.CreateCommand.Execute();
        vm.Result.Should().BeNull();
        vm.CanCreate.Should().BeTrue();
    }

    // ── the list ────────────────────────────────────────────────────────────

    [FixedAvaloniaFact]
    public async Task TheList_ShowsACertificateOnce_AndSharesItWithoutItsKey()
    {
        _installed.PlaceName = "your keychain";
        await MakeAsync("Ann Lee");
        var vm = new CertificatesDialogViewModel(_known, _installed, _picker, _clipboard);
        _windows.Show(new CertificatesDialog { DataContext = vm });
        await vm.Loading;

        var row = vm.Mine.Should().ContainSingle("the installed one and the file are the same certificate").Subject;
        row.Name.Should().Be("Ann Lee");
        row.Detail.Should().StartWith("Self-signed, expires");
        row.CanRemove.Should().BeFalse("it is installed");
        await row.CopyCommand.Execute();
        _clipboard.Text.Should().Be(row.Fingerprint).And.MatchRegex("^([0-9A-F]{4} ){15}[0-9A-F]{4}$");

        var shared = Path.Combine(_dir, "ann.cer");
        _picker.WillSave(shared);
        await row.ExportCommand.Execute();
        using var sent = X509CertificateLoader.LoadCertificateFromFile(shared);
        sent.HasPrivateKey.Should().BeFalse();
        CertificateFingerprint.Of(sent.RawData).Should().Be(row.Fingerprint);
    }

    [FixedAvaloniaFact]
    public async Task ACertificateKeptOnlyInAFile_IsListed_AndCanBeForgotten()
    {
        await MakeAsync("Ann Lee");
        var vm = new CertificatesDialogViewModel(_known, _installed, _picker, _clipboard);
        await vm.Loading;
        vm.Mine[0].Note.Should().Contain(KeyFile);

        await vm.Mine[0].AskRemoveCommand.Execute();
        await vm.Mine[0].RemoveCommand.Execute();

        vm.Mine.Should().BeEmpty();
        vm.MineText.Should().NotBeNull();
        _known.List().Should().BeEmpty();
        File.Exists(KeyFile).Should().BeTrue("the file is the user's");
    }

    [Theory]
    [InlineData(400, false, "expires")]
    [InlineData(12, true, "in 12 days")]
    [InlineData(-2, true, "expired")]
    public void ExpiryIsSaidInTime(int days, bool warns, string text)
    {
        var now = DateTimeOffset.Now;
        using var certificate = Certificate("CN=Ann Lee", until: now.AddDays(days).AddMinutes(-1));
        CertificateText.IsExpiringOrExpired(certificate, now).Should().Be(warns);
        CertificateText.Detail(certificate, now).Should().Contain(text);
    }

    [Fact]
    public void ADamagedList_TrustsNobody_AndIsSetAside()
    {
        File.WriteAllText(AppPaths.CertificatesPath, "{ not json");
        _known.List().Should().BeEmpty();
        File.Exists(AppPaths.CertificatesPath + ".damaged").Should().BeTrue();
        File.Delete(AppPaths.CertificatesPath + ".damaged");
    }

    // ── trusting ────────────────────────────────────────────────────────────

    [FixedAvaloniaFact]
    public async Task TrustingASigner_TurnsTheNoticeGreen_ButNotForAnotherCertificateWithTheirName()
    {
        using var ann = Certificate("CN=Ann Lee");
        using var impostor = Certificate("CN=Ann Lee");
        var vm = MainWindowViewModelTestFactory.Create(
            dialogPresenter: _dialogs, thumbnailPrewarmEnabled: false,
            signatureService: new SignatureVerificationService(null, new UserTrustEvaluator(_known)));
        await vm.LoadDocumentAsync(Signed(ann));
        await vm.SignatureNotice.Check;
        vm.SignatureNotice.SignatureNoticeSeverity.Should().Be(NoticeSeverity.Warning);

        var compared = false;
        _dialogs.AnswerAsync = async dialog =>
        {
            if (dialog is TrustCertificateDialogViewModel trust)
            {
                trust.Fingerprint.Should().Be(CertificateFingerprint.Of(ann.RawData));
                await trust.TrustCommand.Execute();
                trust.IsTrusted.Should().BeFalse("nothing was compared yet");
                trust.HasCompared = compared = true;
                await trust.TrustCommand.Execute();
            }
            else if (!compared)
            {
                await ((CertificateSignaturesDialogViewModel)dialog).Items[0].TrustCommand.Execute();
            }
        };
        await vm.SignatureNotice.ShowDetailsAsync();

        vm.SignatureNotice.SignatureNoticeSeverity.Should().Be(NoticeSeverity.Success);
        vm.SignatureNotice.SignatureNoticeTitle.Should().Be("Signed by Ann Lee");
        _dialogs.Shown.OfType<CertificateSignaturesDialogViewModel>().Last().Items[0].CanTrust.Should().BeFalse();

        await vm.LoadDocumentAsync(Signed(impostor));
        await vm.SignatureNotice.Check;
        vm.SignatureNotice.SignatureNoticeTitle.Should().Be("Signed, signer not confirmed");
    }

    [Fact]
    public void ATrustedIssuer_CoversWhatItIssued_AndNothingElse()
    {
        using var firm = Certificate("CN=Firm CA", isIssuer: true);
        using var employee = Certificate("CN=Bo Chen", issuer: firm);
        using var namesake = Certificate("CN=Firm CA", isIssuer: true);
        using var forged = Certificate("CN=Bo Chen", issuer: namesake);
        var evaluator = new UserTrustEvaluator(_known);
        evaluator.Evaluate(employee.RawData, [firm.RawData]).Status.Should().Be(SignatureTrustStatus.Untrusted);

        _known.Add(new KnownCertificate { Role = CertificateRole.Issuer, Certificate = firm.RawData });

        evaluator.Evaluate(employee.RawData, []).Status.Should().Be(SignatureTrustStatus.Trusted);
        evaluator.Evaluate(forged.RawData, [namesake.RawData]).Status.Should().Be(SignatureTrustStatus.Untrusted);
    }

    [Fact]
    public void MyOwnCertificate_IsNotTrustedByBeingInTheList_AndATrustedOneStillExpires()
    {
        using var mine = Certificate("CN=Ann Lee");
        using var old = Certificate("CN=Bo Chen", until: DateTimeOffset.Now.AddDays(-1));
        _known.Add(new KnownCertificate { Role = CertificateRole.Mine, Certificate = mine.RawData });
        _known.Add(new KnownCertificate { Role = CertificateRole.Person, Certificate = old.RawData });
        var evaluator = new UserTrustEvaluator(_known);

        evaluator.Evaluate(mine.RawData, []).Status.Should().Be(SignatureTrustStatus.Untrusted);
        var expired = evaluator.Evaluate(old.RawData, []);
        expired.Status.Should().Be(SignatureTrustStatus.Untrusted);
        expired.ExpiredOn.Should().NotBeNull();
        expired.IsIssuerRecognised.Should().BeTrue();
    }

    [FixedAvaloniaFact]
    public async Task ACertificateFile_IsTrustedAfterComparing_AndCanBeRemovedAgain()
    {
        using var ann = Certificate("CN=Ann Lee");
        var file = Path.Combine(_dir, "ann.cer");
        File.WriteAllText(file, ann.ExportCertificatePem());
        _picker.WillOpen(file);
        var lists = new List<CertificatesDialogViewModel>();
        _dialogs.AnswerAsync = async dialog =>
        {
            if (dialog is TrustCertificateDialogViewModel trust)
            {
                _windows.Show(new TrustCertificateDialog { DataContext = trust });
                trust.HasCompared = true;
                await trust.TrustCommand.Execute();
                return;
            }
            var list = (CertificatesDialogViewModel)dialog;
            lists.Add(list);
            await list.Loading;
            if (lists.Count == 1)
                await list.TrustCommand.Execute();
        };

        await _certificates.ManageAsync();

        lists.Should().HaveCount(2);
        lists[1].Status.Should().Be("You now trust Ann Lee.");
        var row = lists[1].Trusted.Should().ContainSingle().Subject;
        await row.RemoveCommand.Execute();
        lists[1].IsNobodyTrusted.Should().BeTrue();
        _known.List().Should().BeEmpty();
    }

    [FixedAvaloniaFact]
    public async Task AnIssuerThatHasItsOwnIssuer_IsRefused_AndSoIsAFileThatIsNoCertificate()
    {
        using var root = Certificate("CN=Root", isIssuer: true);
        using var middle = Certificate("CN=Middle", isIssuer: true, issuer: root);
        var file = Path.Combine(_dir, "middle.cer");
        File.WriteAllBytes(file, middle.RawData);
        var text = Path.Combine(_dir, "notes.cer");
        File.WriteAllText(text, "hello");
        _picker.WillOpen(file).WillOpen(text);
        var statuses = new List<string?>();
        _dialogs.AnswerAsync = async dialog =>
        {
            var list = (CertificatesDialogViewModel)dialog;
            await list.Loading;
            statuses.Add(list.Status);
            if (statuses.Count < 3)
                await list.TrustCommand.Execute();
        };

        await _certificates.ManageAsync();

        statuses[1].Should().Contain("issued by Root");
        statuses[2].Should().Be("That file is not a certificate.");
        _known.List().Should().BeEmpty();
    }

    // ── helpers ─────────────────────────────────────────────────────────────

    private string Signed(X509Certificate2 certificate)
    {
        var path = Path.Combine(_dir, "contract.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(path, "A contract");
        var signed = Path.Combine(_dir, $"{Guid.NewGuid():N}.pdf");
        new SignatureApplicationService(null).SignFile(path, signed, certificate, new SignatureApplicationOptions { FieldName = "Signature1" });
        return signed;
    }

    private static X509Certificate2 Certificate(
        string subject, bool isIssuer = false, X509Certificate2? issuer = null, DateTimeOffset? until = null)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        if (isIssuer)
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        else
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        var from = DateTimeOffset.Now.AddDays(-60);
        var to = until ?? DateTimeOffset.Now.AddDays(isIssuer ? 400 : 300);
        using var made = issuer == null
            ? request.CreateSelfSigned(from, to)
            : request.Create(issuer, from.AddDays(1), to.AddDays(-1), [1, 2, 3, 4]);
        using var withKey = made.HasPrivateKey ? X509CertificateLoader.LoadCertificate(made.RawData).CopyWithPrivateKey(key) : made.CopyWithPrivateKey(key);
        return X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pkcs12, "x"), "x", X509KeyStorageFlags.Exportable);
    }

    private sealed class Store : IInstalledCertificates
    {
        public List<byte[]> Added { get; } = [];
        public bool Fails { get; set; }
        public string? PlaceName { get; set; }

        public InstalledCertificateList Read() =>
            InstalledCertificates.Sort(Added.Select(p => X509CertificateLoader.LoadPkcs12(p, Password)), DateTimeOffset.Now);

        public void Add(byte[] pkcs12, string password)
        {
            if (Fails)
                throw new CryptographicException("no keychain");
            Added.Add(pkcs12);
        }
    }

    private sealed class Presenter : IDialogPresenter
    {
        public List<object> Shown { get; } = [];
        public Func<object, Task>? AnswerAsync { get; set; }
        public bool HasOwner => true;

        public Task ShowDialogAsync(object dialogViewModel)
        {
            Shown.Add(dialogViewModel);
            return AnswerAsync?.Invoke(dialogViewModel) ?? Task.CompletedTask;
        }

        public void ShowAbout() { }

        public void ShowKeyboardShortcuts(KeyboardShortcutSheet sheet) { }

        public void ShowUserGuide(UserGuide guide) { }
        public bool TryCloseInvoiceData() => false;
        public void ShowInvoiceData(Excise.App.Models.InvoiceReport report) { }
    }
}
