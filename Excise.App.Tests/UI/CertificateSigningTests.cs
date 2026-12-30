using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Tasks;
using AwesomeAssertions;
using Avalonia;
using Avalonia.Controls;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.App.Tests.Utilities;
using Excise.App.Tests.Utilities.Fakes;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Core.Document;
using Excise.Core.Document.Signing;
using Excise.Forms;
using Excise.Objects.Primitives;
using Excise.Signatures;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>Sign with Certificate from the menu to the signed file (#2557).</summary>
[Collection("AvaloniaTests")]
public sealed class CertificateSigningTests : IDisposable
{
    private const string Password = "test only";

    private readonly string _dir = Directory.CreateTempSubdirectory("excise-signing-").FullName;
    private readonly ShownWindowTracker _windows = new();
    private readonly Presenter _dialogs = new();
    private readonly Asker _asker = new();
    private readonly RecordingFilePicker _picker = new();
    private readonly InMemorySettingsStore _settings = new();
    private readonly FakeStore _installed = new();

    private string Output => Path.Combine(_dir, "signed.pdf");

    public CertificateSigningTests() => ClearSignatureStore();

    public void Dispose()
    {
        _windows.Dispose();
        ClearSignatureStore();
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private static void ClearSignatureStore()
    {
        if (Directory.Exists(AppPaths.SignaturesDir))
            Directory.Delete(AppPaths.SignaturesDir, recursive: true);
    }

    private string Contract(int rotation = 0, bool signatureField = false)
    {
        var path = Path.Combine(_dir, "contract.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(path, "A contract");
        using var document = PdfDocument.Open(File.ReadAllBytes(path));
        document.GetPage(1).Rotation = rotation;
        if (signatureField)
            document.AddSignatureField(1, new PdfRectangle(100, 100, 300, 140), "Buyer");
        File.WriteAllBytes(path, document.SaveToBytes());
        return path;
    }

    private string CertificateFile(string name)
    {
        var path = Path.Combine(_dir, $"{Guid.NewGuid():N}.pfx");
        using var certificate = TestSigningCertificates.CreateSelfSigned(name);
        File.WriteAllBytes(path, certificate.Export(X509ContentType.Pkcs12, Password));
        return path;
    }

    private async Task<MainWindowViewModel> OpenAsync(string path)
    {
        var vm = MainWindowViewModelTestFactory.Create(
            dialogPresenter: _dialogs, dialogService: _asker, filePicker: _picker, settingsStore: _settings,
            thumbnailPrewarmEnabled: false, installedCertificates: _installed);
        await vm.LoadDocumentAsync(path);
        return vm;
    }

    /// <summary>Answer the window with a certificate and the given choices.</summary>
    private void WillChoose(string certificateFile, Action<SignWithCertificateDialogViewModel>? choices = null)
    {
        _picker.WillOpen(certificateFile);
        _dialogs.WillAnswer(async dialog =>
        {
            var window = (SignWithCertificateDialogViewModel)dialog;
            await window.ChooseFileCommand.Execute();
            window.Password = Password;
            choices?.Invoke(window);
            await window.ConfirmCommand.Execute();
            window.Problem.Should().BeNull();
        });
    }

    private static PdfField OnlySignature(PdfDocument document) =>
        document.GetAcroForm()!.Fields.Single(f => f.FieldType == PdfFieldType.Signature);

    private static PdfStream? Appearance(PdfDocument document, PdfField field) =>
        field.RawDictionary.GetOptional("AP") is { } ap && document.Resolve(ap) is PdfDictionary dictionary
            ? (PdfStream)document.Resolve(dictionary.GetOptional("N")!)
            : null;

    private static string Content(PdfStream stream) => Encoding.ASCII.GetString(stream.DecodedData);

    private static void MustBeValid(string path) =>
        new SignatureVerificationService(null).VerifySignatures(path).Should().OnlyContain(r => r.IsValid);

    /// <summary>#2663: locking is off until chosen, and says which other signers it shuts out.</summary>
    [FixedAvaloniaFact]
    public async Task LockingTheDocument_WarnsOfEmptyBoxes_AndNobodyCanSignTheCopy()
    {
        var path = Contract(signatureField: true);
        using (var document = PdfDocument.Open(File.ReadAllBytes(path)))
        {
            document.AddSignatureField(1, new PdfRectangle(320, 100, 500, 140), "Seller");
            File.WriteAllBytes(path, document.SaveToBytes());
        }
        var vm = await OpenAsync(path);
        WillChoose(CertificateFile("Ann Lee"), w =>
        {
            var view = _windows.Show(new SignWithCertificateDialog { DataContext = w });
            var box = view.FindControl<CheckBox>("SignLocksDocument")!;
            var warning = view.FindControl<TextBlock>("SignLockWarning")!;
            (box.IsChecked, warning.IsVisible).Should().Be((false, false));
            box.IsChecked = true;
            warning.Text.Should().StartWith("This form has another signature box, which is still empty.");
            warning.IsVisible.Should().BeTrue();
            w.Shows = SignatureShows.Nothing;
        });
        _picker.WillSave(Output);

        await vm.CertificateSigning.SignAsync("Buyer");

        MustBeValid(Output);
        using var signed = PdfDocument.Open(Output);
        SigningRules.For(signed).Refusal.Should().Be("Ann Lee locked this file when signing. Nobody can add a signature.");
    }

    [FixedAvaloniaTheory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public async Task AClick_PlacesTheSignature_UprightWhereItWasClicked_AndTheSignedCopyOpens(int rotation)
    {
        var contract = Contract(rotation);
        var before = File.ReadAllBytes(contract);
        var vm = await OpenAsync(contract);
        WillChoose(CertificateFile("Ann Lee"), w => w.Reason = "I agree");
        _picker.WillSave(Output);

        await vm.CertificateSigning.SignAsync();
        vm.Placing.Placement.Should().NotBeNull();
        vm.Placing.ClickPage(1, 300, 400);
        vm.Placing.Finish();
        await vm.CertificateSigning.Signing;

        MustBeValid(Output);
        File.ReadAllBytes(contract).Should().Equal(before, "the unsigned file is kept");
        vm.DocumentPath.Should().Be(Output);
        _picker.LastSaveRequest!.SuggestedFileName.Should().Be("contract_signed.pdf");

        using var signed = PdfDocument.Open(Output);
        var field = OnlySignature(signed);
        var rect = field.Rect!.Value.Normalize();
        ((rect.Left + rect.Right) / 2).Should().BeApproximately(300, 0.1);
        ((rect.Bottom + rect.Top) / 2).Should().BeApproximately(400, 0.1);
        var signature = (PdfDictionary)signed.Resolve(field.RawDictionary.GetOptional("V")!);
        signature.GetDirectStringOrNull("Reason").Should().Be("I agree");
        signature.ContainsKey("Location").Should().BeFalse("none was given");

        var appearance = Appearance(signed, field)!;
        Content(appearance).Should().Contain("Digitally signed by Ann Lee").And.Contain("Reason: I agree");
        var bbox = (PdfArray)appearance["BBox"];
        var sideways = rotation is 90 or 270;
        bbox.GetDirectNumber(2).Should().BeApproximately(sideways ? rect.Height : rect.Width, 0.01);
        appearance.ContainsKey("Matrix").Should().Be(rotation != 0);
    }

    [FixedAvaloniaFact]
    public async Task WithNothingGiven_NoReasonIsWritten()
    {
        var vm = await OpenAsync(Contract());
        WillChoose(CertificateFile("Ann Lee"), w => w.Shows = SignatureShows.Nothing);
        _picker.WillSave(Output);

        await vm.CertificateSigning.SignAsync();

        vm.Placing.Placement.Should().BeNull("an invisible signature is not placed");
        MustBeValid(Output);
        using var signed = PdfDocument.Open(Output);
        var field = OnlySignature(signed);
        Appearance(signed, field).Should().BeNull();
        ((PdfDictionary)signed.Resolve(field.RawDictionary.GetOptional("V")!)).ContainsKey("Reason").Should().BeFalse();
    }

    [FixedAvaloniaFact]
    public async Task AFormsBox_IsSignedWhereItIs_WithThePicture()
    {
        new SignatureStore(Microsoft.Extensions.Logging.Abstractions.NullLogger<SignatureStore>.Instance).Add(
            SignaturePictures.FromStrokes([[new Point(10, 10), new Point(60, 30), new Point(110, 10)]], NewSignatureDialogViewModel.BlueInk)!,
            "Mine", initials: false);
        var vm = await OpenAsync(Contract(signatureField: true));
        WillChoose(CertificateFile("Ann Lee"), w =>
        {
            w.Shows = SignatureShows.PictureNameAndDate;
            w.ConfirmText.Should().Be("Sign...", "a form's box needs no placing");
        });
        _picker.WillSave(Output);

        await vm.CertificateSigning.SignAsync("Buyer");

        vm.Placing.Placement.Should().BeNull();
        MustBeValid(Output);
        using var signed = PdfDocument.Open(Output);
        var field = OnlySignature(signed);
        field.FullName.Should().Be("Buyer");
        field.Rect!.Value.Normalize().Should().Be(new PdfRectangle(100, 100, 300, 140));
        Content(Appearance(signed, field)!).Should().Contain("/Pic Do").And.Contain("Ann Lee");
    }

    [FixedAvaloniaFact]
    public async Task ASecondSigner_AddsABox_AndTheFirstSignatureStaysValid()
    {
        var first = Path.Combine(_dir, "first.pdf");
        using (var ann = TestSigningCertificates.CreateSelfSigned("Ann Lee"))
            new SignatureApplicationService(null).SignFile(Contract(), first, ann);
        var vm = await OpenAsync(first);
        WillChoose(CertificateFile("Bo Chen"), w => w.Note.Should().Be("Ann Lee's signature will stay valid."));
        _picker.WillSave(Output);

        await vm.CertificateSigning.SignAsync();
        vm.Placing.ClickPage(1, 300, 200);
        vm.Placing.Finish();
        await vm.CertificateSigning.Signing;

        new SignatureVerificationService(null).VerifySignatures(Output).Should().HaveCount(2).And.OnlyContain(r => r.IsValid);
        File.ReadAllBytes(Output).Take((int)new FileInfo(first).Length).Should().Equal(File.ReadAllBytes(first));
    }

    [FixedAvaloniaTheory]
    [InlineData("window")]
    [InlineData("placing")]
    [InlineData("saving")]
    public async Task Cancelling_WritesNothing(string step)
    {
        var vm = await OpenAsync(Contract());
        if (step == "window")
            _dialogs.Answer = dialog => ((SignWithCertificateDialogViewModel)dialog).CancelCommand.Execute().Subscribe();
        else
            WillChoose(CertificateFile("Ann Lee"));
        _picker.WillSave(null);

        await vm.CertificateSigning.SignAsync();
        if (step == "placing")
        {
            vm.Placing.ClickPage(1, 300, 400);
            vm.Placing.Escape();
        }
        else if (step == "saving")
        {
            vm.Placing.ClickPage(1, 300, 400);
            vm.Placing.Finish();
        }
        await vm.CertificateSigning.Signing;

        vm.Placing.Placement.Should().BeNull();
        Directory.GetFiles(_dir, "*.pdf").Should().ContainSingle();
        _picker.SaveRequests.Should().HaveCount(step == "saving" ? 1 : 0);
    }

    [FixedAvaloniaFact]
    public async Task TheFileBeingSigned_IsNeverOverwritten()
    {
        var contract = Contract();
        var before = File.ReadAllBytes(contract);
        var vm = await OpenAsync(contract);
        WillChoose(CertificateFile("Ann Lee"), w => w.Shows = SignatureShows.Nothing);
        _picker.WillSave(contract).WillSave(Output);

        await vm.CertificateSigning.SignAsync();

        File.ReadAllBytes(contract).Should().Equal(before);
        _asker.Messages.Should().Equal("Choose Another Name");
        MustBeValid(Output);
    }

    /// <summary>Capitals alone don't make another file on macOS and Windows.</summary>
    [FixedAvaloniaFact]
    public async Task ANameThatDiffersOnlyInCapitals_IsTheFileBeingSigned()
    {
        Assert.SkipWhen(OperatingSystem.IsLinux(), "Linux tells the two names apart");
        var contract = Contract();
        var before = File.ReadAllBytes(contract);
        var vm = await OpenAsync(contract);
        WillChoose(CertificateFile("Ann Lee"), w => w.Shows = SignatureShows.Nothing);
        _picker.WillSave(Path.Combine(_dir, "CONTRACT.pdf")).WillSave(null);

        await vm.CertificateSigning.SignAsync();

        File.ReadAllBytes(contract).Should().Equal(before);
        _asker.Messages.Should().Equal("Choose Another Name");
    }

    [FixedAvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFileAnotherProgramChanged_IsNotSigned(bool whilePlacing)
    {
        var contract = Contract();
        var vm = await OpenAsync(contract);
        WillChoose(CertificateFile("Ann Lee"));
        _picker.WillSave(Output);
        void Change()
        {
            using var other = PdfDocument.Open(File.ReadAllBytes(contract));
            other.Pages.AddBlank();
            File.WriteAllBytes(contract, other.SaveToBytes());
        }

        if (!whilePlacing) Change();
        await vm.CertificateSigning.SignAsync();
        if (whilePlacing)
        {
            vm.Placing.ClickPage(1, 300, 400);
            Change();
            vm.Placing.Finish();
            await vm.CertificateSigning.Signing;
        }

        _dialogs.Shown.Should().HaveCount(whilePlacing ? 1 : 0);
        File.Exists(Output).Should().BeFalse();
    }

    /// <summary>One edit taken back and another made leave the same number of unsaved changes.</summary>
    [FixedAvaloniaFact]
    public async Task AnotherEditWhilePlacing_IsNotSignedOver()
    {
        var vm = await OpenAsync(Contract());
        vm.FileState.AnnotationEditsCount = 1;
        _asker.Unsaved = UnsavedChangesDecision.Discard;
        WillChoose(CertificateFile("Ann Lee"));
        _picker.WillSave(Output);
        await vm.CertificateSigning.SignAsync();
        vm.Placing.ClickPage(1, 300, 400);

        vm.FileState.AnnotationEditsCount = 0;
        vm.FileState.AnnotationEditsCount = 1;
        vm.Placing.Finish();
        await vm.CertificateSigning.Signing;

        File.Exists(Output).Should().BeFalse();
    }

    [FixedAvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnsavedChanges_AreAskedAboutFirst(bool signsWithoutThem)
    {
        var vm = await OpenAsync(Contract());
        vm.FileState.AnnotationEditsCount = 1;
        _asker.Unsaved = signsWithoutThem ? UnsavedChangesDecision.Discard : UnsavedChangesDecision.Cancel;

        await vm.CertificateSigning.SignAsync();

        _asker.SaveActions.Should().Equal("Save"); // an original: one question with Replace Original and Save a Copy (#2614)
        _dialogs.Shown.Should().HaveCount(signsWithoutThem ? 1 : 0);
    }

    [FixedAvaloniaFact]
    public async Task ASaveWhilePlacing_DropsTheFrame_AndDoesNotSign()
    {
        var vm = await OpenAsync(Contract());
        WillChoose(CertificateFile("Ann Lee"));
        await vm.CertificateSigning.SignAsync();
        vm.Placing.ClickPage(1, 300, 400);

        ((ISaveParticipant)vm.Placing).PrepareForSave(vm.PdfCoreDocument!).Should().BeFalse();

        vm.Placing.Placement.Should().BeNull();
        await vm.CertificateSigning.Signing;
        _picker.SaveRequests.Should().BeEmpty();
    }

    [FixedAvaloniaFact]
    public async Task ABoxTooSmallToRead_IsAskedAbout_AndNoPutsTheFrameBack()
    {
        var vm = await OpenAsync(Contract());
        WillChoose(CertificateFile("Ann Lee"));
        await vm.CertificateSigning.SignAsync();
        vm.Placing.ClickPage(1, 300, 400);
        vm.Placing.Placement!.ScaleBy(0.2);

        vm.Placing.Finish();
        await vm.CertificateSigning.Signing;

        _asker.Confirmations.Should().Equal("Too Small to Read");
        vm.Placing.Placement.Should().NotBeNull();
        _picker.SaveRequests.Should().BeEmpty();
        vm.Placing.Cancel();
    }

    [FixedAvaloniaFact]
    public async Task TheNextTime_RemembersTheFileAndTheChoice_ButNoSecretsOrReason()
    {
        var file = CertificateFile("Ann Lee");
        var vm = await OpenAsync(Contract());
        WillChoose(file, w =>
        {
            w.Shows = SignatureShows.Nothing;
            w.Reason = "Private reason";
        });
        await vm.CertificateSigning.SignAsync();

        _settings.Current.SigningCertificatePath.Should().Be(file);
        var json = System.Text.Json.JsonSerializer.Serialize(_settings.Current, ExciseJsonContext.Default.WindowSettings);
        json.Should().NotContain(Password).And.NotContain("Private reason");

        SignWithCertificateDialogViewModel? again = null;
        _dialogs.Answer = dialog => again = (SignWithCertificateDialogViewModel)dialog;
        await vm.CertificateSigning.SignAsync();
        again!.CertificatePath.Should().Be(file);
        again.Shows.Should().Be(SignatureShows.Nothing);
        again.Password.Should().BeEmpty();
        again.Reason.Should().BeEmpty();
    }

    [FixedAvaloniaFact]
    public async Task TheWindow_SaysWhenThePasswordIsWrong_AndStaysOpen()
    {
        _picker.WillOpen(CertificateFile("Ann Lee"));
        var vm = new SignWithCertificateDialogViewModel(_picker, new NoInstalledCertificates(),
            new SigningChoices(null, null, SignatureShows.PictureNameAndDate, Picture: null, IsNewField: true, HasBox: true, Note: null));
        var window = _windows.Show(new SignWithCertificateDialog { DataContext = vm });
        vm.CanConfirm.Should().BeFalse("no certificate is chosen");
        vm.ShowsExplanation.Should().Contain("next step");
        await vm.ChooseFileCommand.Execute();

        vm.Password = "wrong";
        await vm.ConfirmCommand.Execute();

        vm.Problem.Should().StartWith("The password is wrong");
        vm.Result.Should().BeNull();
        window.IsVisible.Should().BeTrue();

        vm.Password = Password;
        await vm.ConfirmCommand.Execute();
        vm.Result!.Name.Should().Be("Ann Lee");
        window.IsVisible.Should().BeFalse();
        vm.Result.Dispose();
    }

    // ── installed certificates (#2559) ──────────────────────────────────────

    [FixedAvaloniaFact]
    public async Task AnInstalledCertificate_SignsWithoutAPassword_AndIsSelectedTheNextTime()
    {
        _installed.Certificates = () => [Installed("Bo Chen"), Installed("Ann Lee"), Installed("Old Name", expired: true)];
        var vm = await OpenAsync(Contract());
        SignWithCertificateDialogViewModel? window = null;
        _dialogs.WillAnswer(async dialog =>
        {
            window = (SignWithCertificateDialogViewModel)dialog;
            await window.Loading;
            window.Certificates.Select(c => c.Name).Should().Equal("Ann Lee", "Bo Chen");
            window.LeftOut.Should().ContainSingle().Which.Should().StartWith("Old Name: It expired on");
            window.Selected = window.Certificates[1];
            window.NeedsPassword.Should().BeFalse();
            window.Shows = SignatureShows.Nothing;
            await window.ConfirmCommand.Execute();
        });
        _picker.WillSave(Output);

        await vm.CertificateSigning.SignAsync();

        MustBeValid(Output);
        new SignatureVerificationService(null).VerifySignatures(Output)[0].SignedBy.Should().Contain("Bo Chen");
        _settings.Current.SigningCertificateThumbprint.Should().NotBeNullOrEmpty();
        _settings.Current.SigningCertificatePath.Should().BeNull();

        _dialogs.WillAnswer(async dialog =>
        {
            window = (SignWithCertificateDialogViewModel)dialog;
            await window.Loading;
        });
        await vm.CertificateSigning.SignAsync();
        window!.Selected!.Name.Should().Be("Bo Chen");
    }

    [FixedAvaloniaFact]
    public async Task WithNoneInstalled_TheListSaysSo_AndAFileStillWorks()
    {
        var vm = new SignWithCertificateDialogViewModel(_picker, _installed,
            new SigningChoices(null, null, SignatureShows.NameAndDate, null, IsNewField: true, HasBox: true, Note: null));
        _windows.Show(new SignWithCertificateDialog { DataContext = vm });
        await vm.Loading;
        vm.ListText.Should().Be("No signing certificates on this computer.");
        vm.CanConfirm.Should().BeFalse();

        _picker.WillOpen(CertificateFile("Ann Lee"));
        await vm.ChooseFileCommand.Execute();
        vm.NeedsPassword.Should().BeTrue();
        vm.CanConfirm.Should().BeTrue();
    }

    [Fact]
    public void OnlyCertificatesThatCanSign_AreOffered()
    {
        var now = DateTimeOffset.Now;
        using var withKey = Installed("No Key");
        var list = InstalledCertificates.Sort(
        [
            X509CertificateLoader.LoadCertificate(withKey.RawData),
            Installed("Expired", expired: true),
            Installed("Encrypts", usage: X509KeyUsageFlags.KeyEncipherment),
            Installed("Signs", usage: X509KeyUsageFlags.DigitalSignature),
            Installed("Any Use", usage: null),
        ], now);

        list.Usable.Select(c => c.Name).Should().Equal("Any Use", "Signs");
        list.LeftOut.Should().HaveCount(3).And.Contain("Encrypts: It is not meant for signing.").And.Contain("No Key: It has no private key.");
        foreach (var certificate in list.Usable)
            certificate.Dispose();
    }

    [Theory]
    [InlineData(-128, true)]
    [InlineData(unchecked((int)0x80090036), true)]
    [InlineData(-25293, false)]
    public void ACancelledSystemPrompt_IsNotAnError(int code, bool cancelled)
    {
        var system = new System.Security.Cryptography.CryptographicException(code);
        SigningCertificate.WasCancelled(new InvalidOperationException("wrapped", system)).Should().Be(cancelled);
    }

    private static readonly Dictionary<string, byte[]> InstalledByName = [];

    /// <summary>A certificate whose key may not be copied, as an office installs them; the same one for the same name.</summary>
    private static X509Certificate2 Installed(string name, bool expired = false, X509KeyUsageFlags? usage = X509KeyUsageFlags.NonRepudiation)
    {
        if (InstalledByName.TryGetValue(name, out var known))
            return X509CertificateLoader.LoadPkcs12(known, Password);
        using var key = System.Security.Cryptography.RSA.Create(2048);
        var request = new CertificateRequest($"CN={name}", key,
            System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1);
        if (usage is { } flags)
            request.CertificateExtensions.Add(new X509KeyUsageExtension(flags, critical: true));
        using var made = request.CreateSelfSigned(DateTimeOffset.Now.AddYears(-2), DateTimeOffset.Now.AddYears(expired ? -1 : 1));
        InstalledByName[name] = made.Export(X509ContentType.Pkcs12, Password);
        return X509CertificateLoader.LoadPkcs12(InstalledByName[name], Password);
    }

    private sealed class FakeStore : IInstalledCertificates
    {
        public Func<IEnumerable<X509Certificate2>> Certificates { get; set; } = () => [];

        public InstalledCertificateList Read() => InstalledCertificates.Sort(Certificates(), DateTimeOffset.Now);

        public string? PlaceName => null;

        public void Add(byte[] pkcs12, string password) => throw new NotSupportedException();
    }

    [FixedAvaloniaTheory]
    [InlineData("Ελένη Παπαδοπούλου")]
    [InlineData("Іван Петренко")]
    public void ANameTheStandardFontsLack_IsDrawnAsItsOwnLetters(string name)
    {
        using var document = PdfDocument.CreateNew();
        var content = Content(new SignatureBox(name, DateTimeOffset.Now, null, null, null).Draw(document, 200, 40));

        content.Should().NotContain("?");
        content.Should().Contain(" c\n").And.Contain("f Q", "the letters are outlines");
        content.Should().Contain("(Date: ", "a line the font has stays text");
    }

    [Fact]
    public void TheText_FitsTheBox_WhateverItsShape()
    {
        var box = new SignatureBox("Ann Lee", DateTimeOffset.Now, "I have read this contract and agree to all of its terms", "Hartford", null);
        var (width, height) = box.SizeFor(9);
        box.TextSizeIn(width, height).Should().BeGreaterThanOrEqualTo(8.99);
        box.TextSizeIn(width, height / 3).Should().BeLessThan(9);
        // A narrow box breaks the lines rather than shrink them to its width.
        box.TextSizeIn(100, 200).Should().BeGreaterThan(box.TextSizeIn(100, 20));
    }

    private sealed class Asker : IUserDialogService
    {
        public UnsavedChangesDecision Unsaved { get; set; }
        public List<string> SaveActions { get; } = [];
        public List<string> Messages { get; } = [];
        public List<string> Confirmations { get; } = [];

        public Task ShowMessageAsync(string title, string message)
        {
            Messages.Add(title);
            return Task.CompletedTask;
        }

        public Task<bool> ShowConfirmAsync(string title, string message)
        {
            Confirmations.Add(title);
            return Task.FromResult(false);
        }

        public Task<UnsavedChangesDecision> ShowUnsavedChangesAsync(string title, string message, string saveActionText)
        {
            SaveActions.Add(saveActionText);
            return Task.FromResult(Unsaved);
        }
    }

    private sealed class Presenter : IDialogPresenter
    {
        public List<object> Shown { get; } = [];
        public Func<object, Task>? AnswerAsync { get; private set; }

        public Action<object>? Answer
        {
            set => AnswerAsync = dialog =>
            {
                value?.Invoke(dialog);
                return Task.CompletedTask;
            };
        }

        public void WillAnswer(Func<object, Task> answer) => AnswerAsync = answer;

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
