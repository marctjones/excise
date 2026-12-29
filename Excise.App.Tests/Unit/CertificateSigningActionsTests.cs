using System;
using System.Collections.Generic;
using System.IO;
using System.Reactive.Linq;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using AwesomeAssertions;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.App.Tests.Utilities;
using Excise.App.Tests.Utilities.Fakes;
using Excise.App.ViewModels;
using Excise.Core.Signatures;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>
/// <see cref="CertificateSigningActions"/> against a fake host (#2666): the ways out, each of which writes
/// nothing and releases the certificate. Signing through the main view-model is pinned by
/// <c>CertificateSigningTests</c>.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class CertificateSigningActionsTests : IDisposable
{
    private const string Password = "test only";

    private readonly string _dir = Directory.CreateTempSubdirectory("excise-signing-actions-").FullName;
    private readonly string _contract;
    private readonly byte[] _before;
    private readonly PdfDocumentService _documents = new(NullLogger<PdfDocumentService>.Instance);
    private readonly DocumentStateManager _fileState = new();
    private readonly Picker _picker = new();
    private readonly List<ToastService.ToastEventArgs> _toasts = [];
    private readonly Presenter _dialogs = new();
    private readonly FakeHost _host;
    private readonly CertificateSigningActions _signing;
    private int _picturesAskedFor;

    private string Output => Path.Combine(_dir, "signed.pdf");

    public CertificateSigningActionsTests()
    {
        ClearSignatureStore();
        _contract = Path.Combine(_dir, "contract.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(_contract, "A contract");
        _before = File.ReadAllBytes(_contract);
        _documents.LoadDocument(_contract);
        _picker.Certificate = Path.Combine(_dir, "ann.pfx");
        using (var certificate = TestSigningCertificates.CreateSelfSigned("Ann Lee"))
            File.WriteAllBytes(_picker.Certificate, certificate.Export(X509ContentType.Pkcs12, Password));

        _host = new FakeHost(_documents) { WorkingFilePath = _contract };
        var toasts = new ToastService();
        toasts.ToastRequested += (_, toast) => _toasts.Add(toast);
        var workflow = new SignatureVerificationWorkflowService(
            new SignatureVerificationService(null), new SignatureVerificationSummaryFormatter());
        var settings = new InMemorySettingsStore();
        var certificates = new CertificateActions(
            NullLogger.Instance, new KnownCertificates(NullLogger<KnownCertificates>.Instance), new NoInstalledCertificates(),
            _picker, _dialogs, new FakeTextClipboard(), settings);
        _signing = new CertificateSigningActions(
            NullLogger.Instance, _documents, workflow, new SignatureStore(NullLogger<SignatureStore>.Instance),
            new NoInstalledCertificates(), _picker, _dialogs, new NullUserDialogService(), toasts,
            settings, _fileState,
            new SignatureNoticeViewModel(NullLogger.Instance, _documents, workflow, _dialogs, toasts, certificates.TrustAsync, _host),
            () =>
            {
                _picturesAskedFor++;
                return Task.FromResult<DecodedStampImage?>(null);
            },
            certificates, _host);
    }

    public void Dispose()
    {
        ClearSignatureStore();
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private static void ClearSignatureStore()
    {
        if (Directory.Exists(AppPaths.SignaturesDir))
            Directory.Delete(AppPaths.SignaturesDir, recursive: true);
    }

    /// <summary>Choose the certificate in the window, and what shows.</summary>
    private void WillChoose(SignatureShows shows) => _dialogs.AnswerAsync = async window =>
    {
        await window.ChooseFileCommand.Execute();
        window.Password = Password;
        window.Shows = shows;
        await window.ConfirmCommand.Execute();
        window.Problem.Should().BeNull();
    };

    private async Task PlaceAsync()
    {
        _host.Placing.ClickPage(1, 300, 400);
        _host.Placing.Finish();
        await _signing.Signing;
    }

    private void NothingIsWritten()
    {
        File.Exists(Output).Should().BeFalse();
        File.ReadAllBytes(_contract).Should().Equal(_before);
        _host.Opened.Should().BeEmpty();
    }

    private void TheCertificateIsReleased() =>
        _dialogs.Window!.Result!.Certificate.Handle.Should().Be(IntPtr.Zero, "a disposed certificate has no handle");

    [FixedAvaloniaFact]
    public async Task Signing_WritesTheCopy_OpensIt_AndReleasesTheCertificate()
    {
        WillChoose(SignatureShows.NameAndDate);
        _picker.SaveTo = () => Output;

        await _signing.SignAsync();
        await PlaceAsync();

        new SignatureVerificationService(null).VerifySignatures(Output).Should().ContainSingle().Which.IsValid.Should().BeTrue();
        File.ReadAllBytes(_contract).Should().Equal(_before);
        _host.Opened.Should().Equal(Output);
        TheCertificateIsReleased();
    }

    [FixedAvaloniaFact]
    public async Task CancellingTheQuestionAboutUnsavedChanges_OpensNoWindow()
    {
        _fileState.AnnotationEditsCount = 1;

        await _signing.SignAsync();

        _dialogs.Window.Should().BeNull();
        _host.Saves.Should().Be(0);
        NothingIsWritten();
    }

    [FixedAvaloniaFact]
    public async Task CancellingTheWindow_PlacesNothing()
    {
        _dialogs.AnswerAsync = async window => await window.CancelCommand.Execute();

        await _signing.SignAsync();

        _host.Placing.Placement.Should().BeNull();
        NothingIsWritten();
    }

    [FixedAvaloniaFact]
    public async Task CancellingThePicture_PlacesNothing_AndReleasesTheCertificate()
    {
        WillChoose(SignatureShows.PictureNameAndDate);

        await _signing.SignAsync();

        _picturesAskedFor.Should().Be(1);
        _host.Placing.Placement.Should().BeNull();
        NothingIsWritten();
        TheCertificateIsReleased();
    }

    [FixedAvaloniaFact]
    public async Task EscapeWhilePlacing_AsksForNoFile_AndReleasesTheCertificate()
    {
        WillChoose(SignatureShows.NameAndDate);
        await _signing.SignAsync();
        _host.Placing.ClickPage(1, 300, 400);

        _host.Placing.Escape();
        await _signing.Signing;

        _picker.SaveRequests.Should().Be(0);
        NothingIsWritten();
        TheCertificateIsReleased();
    }

    [FixedAvaloniaFact]
    public async Task CancellingTheSavePanel_ReleasesTheCertificate()
    {
        WillChoose(SignatureShows.NameAndDate);

        await _signing.SignAsync();
        await PlaceAsync();

        _picker.SaveRequests.Should().Be(1);
        _toasts.Should().BeEmpty();
        NothingIsWritten();
        TheCertificateIsReleased();
    }

    [FixedAvaloniaFact]
    public async Task ASigningThatFails_SaysSo_AndReleasesTheCertificate()
    {
        WillChoose(SignatureShows.NameAndDate);
        _picker.SaveTo = () => Path.Combine(_dir, "no such folder", "signed.pdf");

        await _signing.SignAsync();
        await PlaceAsync();

        _toasts.Should().ContainSingle().Which.Message.Should().Be("Signing failed");
        NothingIsWritten();
        TheCertificateIsReleased();
    }

    [FixedAvaloniaTheory]
    [InlineData("edited", false)]
    [InlineData("edited", true)]
    [InlineData("another file", false)]
    [InlineData("another file", true)]
    public async Task ADocumentThatChangedWhileSigning_IsNotSigned(string change, bool whileSaving)
    {
        void Change()
        {
            if (change == "edited")
                _host.EditRevision = (1, 0);
            else
                _host.WorkingFilePath = Path.Combine(_dir, "other.pdf");
        }

        WillChoose(SignatureShows.NameAndDate);
        _picker.SaveTo = () =>
        {
            if (whileSaving)
                Change();
            return Output;
        };

        await _signing.SignAsync();
        if (!whileSaving)
            Change();
        await PlaceAsync();

        _toasts.Should().ContainSingle().Which.Message.Should().Be("The document changed while you were signing");
        _picker.SaveRequests.Should().Be(whileSaving ? 1 : 0);
        NothingIsWritten();
        TheCertificateIsReleased();
    }

    private sealed class FakeHost(PdfDocumentService documents) : ICertificateSigningHost, ISignatureNoticeHost
    {
        public int UncheckedSignatures => 0;

        public string? SignedFilePath => null;

        public PlacementActions Placing { get; } = new(documents, new DocumentLifecycle());
        public List<string> Opened { get; } = [];
        public int Saves { get; private set; }

        public string WorkingFilePath { get; set; } = string.Empty;
        public string SuggestionPath => WorkingFilePath;
        public string DocumentPath => WorkingFilePath;
        public (int, int) EditRevision { get; set; }

        public System.Threading.Tasks.Task FinishTypingOnPage() => System.Threading.Tasks.Task.CompletedTask;

        public (FormAnswers? Answers, string? Reason) AnswersForSignedFile() => (null, null);

        public Task SaveFileAsync(SaveOverOriginalDecision? original)
        {
            Saves++;
            return Task.CompletedTask;
        }

        public Task BeginPlacementAsync(PlacementRequest request, int? pageNumber)
        {
            Placing.Begin(request, pageNumber ?? 1);
            return Task.CompletedTask;
        }

        public Task OpenSavedFileAsync(string path)
        {
            Opened.Add(path);
            return Task.CompletedTask;
        }

        public void JumpToPage(int pageIndex) { }

        public Task OpenPathAsync(string path) => OpenSavedFileAsync(path);
    }

    private sealed class Picker : IFilePicker
    {
        public string Certificate { get; set; } = string.Empty;
        public Func<string?> SaveTo { get; set; } = () => null;
        public int SaveRequests { get; private set; }

        public Task<IReadOnlyList<string>> OpenFilesAsync(OpenFilesRequest request) =>
            Task.FromResult<IReadOnlyList<string>>([Certificate]);

        public Task<string?> SaveFileAsync(SaveFileRequest request)
        {
            SaveRequests++;
            return Task.FromResult(SaveTo());
        }

        public Task<string?> PickFolderAsync(string title) => Task.FromResult<string?>(null);
    }

    private sealed class Presenter : IDialogPresenter
    {
        public SignWithCertificateDialogViewModel? Window { get; private set; }
        public Func<SignWithCertificateDialogViewModel, Task>? AnswerAsync { get; set; }

        public bool HasOwner => true;

        public Task ShowDialogAsync(object dialogViewModel)
        {
            Window = (SignWithCertificateDialogViewModel)dialogViewModel;
            return AnswerAsync?.Invoke(Window) ?? Task.CompletedTask;
        }

        public void ShowAbout() { }

        public void ShowKeyboardShortcuts(KeyboardShortcutSheet sheet) { }

        public void ShowUserGuide(UserGuide guide) { }
        public bool TryCloseInvoiceData() => false;
        public void ShowInvoiceData(Excise.App.Models.InvoiceReport report) { }
    }
}
