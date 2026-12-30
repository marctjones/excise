using System.Reactive.Linq;
using Avalonia.Controls;
using Avalonia.Headless;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Forms;
using Excise.Objects.Primitives;
using Excise.Signatures;
using AwesomeAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using System.Security.Cryptography.X509Certificates;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// #1415: saving edits to an already-signed document silently invalidated
/// the signature with no warning at all. The save path must now ask for
/// confirmation once per document-session before the first save, and must
/// never ask for an unsigned document.
/// </summary>
[Collection("AvaloniaTests")]
public class SignedDocumentEditWarningTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"excise-signed-edit-warning-{Guid.NewGuid():N}");

    public SignedDocumentEditWarningTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); }
        catch { }
    }

    private sealed class FakeUserDialogService : IUserDialogService
    {
        public int ConfirmCallCount { get; private set; }
        public bool ConfirmResult { get; set; }
        public string? LastTitle { get; private set; }
        public string? LastMessage { get; private set; }

        public Task ShowMessageAsync(string title, string message) => Task.CompletedTask;

        public Task<bool> ShowConfirmAsync(string title, string message)
        {
            ConfirmCallCount++;
            LastTitle = title;
            LastMessage = message;
            return Task.FromResult(ConfirmResult);
        }
    }

    private static (MainWindowViewModel vm, FakeUserDialogService dialog) CreateViewModel(
        PdfDocumentService documentService)
    {
        var loggerFactory = NullLoggerFactory.Instance;
        var dialog = new FakeUserDialogService();
        var vm = MainWindowViewModelTestFactory.Create(
            NullLogger<MainWindowViewModel>.Instance,
            loggerFactory,
            documentService,
            new RedactionService(NullLogger<RedactionService>.Instance, loggerFactory),
            new PdfTextExtractionService(NullLogger<PdfTextExtractionService>.Instance),
            new PdfSearchService(NullLogger<PdfSearchService>.Instance),
            new SignatureVerificationService(null),
            new FilenameSuggestionService(),
            new ToastService(),
            dialogService: dialog);
        return (vm, dialog);
    }

    private string CreateSignedPdf()
    {
        var basePath = Path.Combine(_tempDir, "base.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(basePath, "Signed document warning test");

        using var certificate = SigningCertificateFactory.CreateSelfSigned("Signed Edit Warning Test");
        var signer = new SignatureApplicationService(null);
        using var document = PdfDocument.Open(basePath);
        var signedBytes = signer.SignDocument(document, certificate);

        var signedPath = Path.Combine(_tempDir, "signed.pdf");
        File.WriteAllBytes(signedPath, signedBytes);
        return signedPath;
    }

    [Fact]
    public async Task SaveFileAsAsync_SignedSource_AsksForConfirmation_AndProceedsWhenConfirmed()
    {
        var documentService = new PdfDocumentService(NullLogger<PdfDocumentService>.Instance);
        documentService.LoadDocument(CreateSignedPdf());
        documentService.HasSignatures.Should().BeTrue("fixture was signed via SignatureApplicationService");

        var (vm, dialog) = CreateViewModel(documentService);
        dialog.ConfirmResult = true;
        vm.FileState.PageEditsCount = 1;

        var outputPath = Path.Combine(_tempDir, "saved.pdf");
        await vm.SaveFileAsAsync(outputPath);

        dialog.ConfirmCallCount.Should().Be(1, "a signed document must be confirmed once before saving");
        dialog.LastTitle.Should().Contain("Signed");
        File.Exists(outputPath).Should().BeTrue("confirming must let the save proceed");
    }

    [Fact]
    public async Task SaveFileAsAsync_SignedSource_DeclinedConfirmation_DoesNotSave()
    {
        var documentService = new PdfDocumentService(NullLogger<PdfDocumentService>.Instance);
        documentService.LoadDocument(CreateSignedPdf());

        var (vm, dialog) = CreateViewModel(documentService);
        dialog.ConfirmResult = false;
        vm.FileState.PageEditsCount = 1;

        var outputPath = Path.Combine(_tempDir, "declined.pdf");
        await vm.SaveFileAsAsync(outputPath);

        dialog.ConfirmCallCount.Should().Be(1);
        File.Exists(outputPath).Should().BeFalse("declining the warning must block the save");
    }

    [Fact]
    public async Task SaveFileAsAsync_SignedSource_OnlyAsksOnceAcrossMultipleSaves()
    {
        var documentService = new PdfDocumentService(NullLogger<PdfDocumentService>.Instance);
        documentService.LoadDocument(CreateSignedPdf());

        var (vm, dialog) = CreateViewModel(documentService);
        dialog.ConfirmResult = true;

        vm.FileState.PageEditsCount = 1;
        await vm.SaveFileAsAsync(Path.Combine(_tempDir, "first.pdf"));
        vm.FileState.PageEditsCount = 1;
        await vm.SaveFileAsAsync(Path.Combine(_tempDir, "second.pdf"));

        dialog.ConfirmCallCount.Should().Be(1,
            "the user shouldn't be asked again for the same document-session once they've confirmed");
    }

    [Fact]
    public async Task SaveFileAsAsync_UnsignedSource_NeverAsksForConfirmation()
    {
        var blankPath = Path.Combine(_tempDir, "blank.pdf");
        using (var doc = PdfDocument.CreateNew())
        {
            doc.Pages.AddBlank();
            doc.Save(blankPath);
        }

        var documentService = new PdfDocumentService(NullLogger<PdfDocumentService>.Instance);
        documentService.LoadDocument(blankPath);
        documentService.HasSignatures.Should().BeFalse();

        var (vm, dialog) = CreateViewModel(documentService);
        dialog.ConfirmResult = false; // even if it were asked and declined, saving should never be blocked here

        var outputPath = Path.Combine(_tempDir, "blank-saved.pdf");
        await vm.SaveFileAsAsync(outputPath);

        dialog.ConfirmCallCount.Should().Be(0, "an unsigned document must never trigger the signature warning");
        File.Exists(outputPath).Should().BeTrue();
    }

    // ── a signed form (#2593) ───────────────────────────────────────────────

    [Fact]
    public async Task ASignedFileWithoutEdits_IsCopiedByteForByte()
    {
        var signedPath = CreateSignedPdf();
        var (vm, dialog) = Open(signedPath);

        var copy = Path.Combine(_tempDir, "copy.pdf");
        await vm.SaveFileAsAsync(copy);

        dialog.ConfirmCallCount.Should().Be(0, "a copy keeps the signature");
        File.ReadAllBytes(copy).Should().Equal(File.ReadAllBytes(signedPath));
    }

    [Fact]
    public async Task AnswersInASignedForm_AreAddedAndKeepTheSignature()
    {
        var signedPath = CreateSignedForm();
        var original = File.ReadAllBytes(signedPath);
        var (vm, dialog) = Open(signedPath);
        FillIn(vm, "Name", "Bo Ek");

        var output = Path.Combine(_tempDir, "filled.pdf");
        await vm.SaveFileAsAsync(output);

        dialog.ConfirmCallCount.Should().Be(0);
        var saved = File.ReadAllBytes(output);
        saved.AsSpan(0, original.Length).SequenceEqual(original).Should().BeTrue("the signed bytes stay as they were");
        new SignatureVerificationService().VerifySignatures(output).Should().ContainSingle().Which.IsValid.Should().BeTrue();
        using var reopened = PdfDocument.Open(output);
        reopened.GetAcroForm()!.FindField("Name")!.Value.Should().Be("Bo Ek");
        vm.FileState.HasUnsavedChanges.Should().BeFalse();
    }

    [Fact]
    public void AnswersAndMyOwnSignature_AreAddedTogether()
    {
        var signedPath = CreateSignedForm();
        var (vm, dialog) = Open(signedPath);
        FillIn(vm, "Name", "Bo Ek");
        var output = Path.Combine(_tempDir, "both.pdf");
        using var certificate = TestSigningCertificates.CreateSelfSigned("Bo Ek");

        new SignatureApplicationService().SignFile(signedPath, output, certificate,
            new SignatureApplicationOptions { FieldName = "Second" }, FormAnswers.Of(vm.PdfCoreDocument!));

        dialog.ConfirmCallCount.Should().Be(0);
        new SignatureVerificationService().VerifySignatures(output).Should().HaveCount(2).And.OnlyContain(r => r.IsValid);
        using var reopened = PdfDocument.Open(output);
        reopened.GetAcroForm()!.FindField("Name")!.Value.Should().Be("Bo Ek");
    }

    [Fact]
    public async Task ACommentInASignedForm_StillWarns_AndSaysWhy()
    {
        var (vm, dialog) = Open(CreateSignedForm());
        FillIn(vm, "Name", "Bo Ek");
        vm.FileState.AnnotationEditsCount = 1;

        await vm.SaveFileAsAsync(Path.Combine(_tempDir, "commented.pdf"));

        dialog.ConfirmCallCount.Should().Be(1);
        dialog.LastMessage.Should().Contain("you changed comments").And.Contain("Ann Lee's signature");
    }

    /// <summary>#2617: an undone page change is not something the file on disk can be appended with.</summary>
    [Fact]
    public async Task UndoingASavedPageChange_InASignedForm_IsNotSavedAsAnswersOnly()
    {
        var (vm, dialog) = Open(CreateSignedForm());
        dialog.ConfirmResult = true;
        await vm.PageOrganization.RotatePageRightCommand.Execute();
        var output = Path.Combine(_tempDir, "rotated.pdf");
        await vm.SaveFileAsAsync(output);
        FillIn(vm, "Name", "Bo Ek");
        await vm.SaveFileCommand.Execute();

        await vm.History.UndoCommand.Execute();
        await vm.History.UndoCommand.Execute();
        await vm.SaveFileCommand.Execute();

        using var reopened = PdfDocument.Open(File.ReadAllBytes(output));
        reopened.GetPage(1).Rotation.Should().Be(0);
        reopened.GetAcroForm()!.FindField("Name")!.Value.Should().NotBe("Bo Ek");
    }

    /// <summary>#2617: only the answer is undone, so it is added to the file as the earlier save rewrote it.</summary>
    [Fact]
    public async Task UndoingOnlyASavedAnswer_AfterARewrittenSignedForm_PutsTheOldAnswerInTheFile()
    {
        var (vm, dialog) = Open(CreateSignedForm());
        dialog.ConfirmResult = true;
        await vm.PageOrganization.RotatePageRightCommand.Execute();
        FillIn(vm, "Name", "Bo Ek");
        var output = Path.Combine(_tempDir, "answered.pdf");
        await vm.SaveFileAsAsync(output);
        using (var saved = PdfDocument.Open(File.ReadAllBytes(output)))
            saved.GetAcroForm()!.FindField("Name")!.Value.Should().Be("Bo Ek");

        await vm.History.UndoCommand.Execute();
        vm.FileState.UndoneSavedEditsCount.Should().Be(0);
        await vm.SaveFileCommand.Execute();

        vm.HasUnsavedDocumentChanges.Should().BeFalse();
        using var reopened = PdfDocument.Open(File.ReadAllBytes(output));
        reopened.WasRepairedToOpen.Should().BeFalse();
        reopened.GetPage(1).Rotation.Should().Be(90, "the rotation was not undone");
        reopened.GetAcroForm()!.FindField("Name")!.Value.Should().BeNullOrEmpty();
    }

    [Fact]
    public async Task AnAnswerTheSignerLocked_IsRefused()
    {
        var (vm, dialog) = Open(CreateSignedForm(locked: "Name"));

        var field = vm.PdfCoreDocument!.GetAcroForm()!.FindField("Name")!;
        vm.CertificateSigning.RefusalToFill(field).Should().Be("Ann Lee locked this field when signing.");

        field.IsReadOnly.Should().BeTrue("signing makes the locked fields read-only (#2616)");

        // An answer that got there some other way still warns before it breaks the signature.
        var before = field.Value;
        field.RestoreValue("Bo Ek");
        vm.FormFields.OnFormFieldEdited(field, "Bo Ek", before);
        await vm.SaveFileAsAsync(Path.Combine(_tempDir, "locked.pdf"));
        dialog.LastMessage.Should().StartWith("Ann Lee locked this field when signing. Saving will break Ann Lee's signature.");
    }

    /// <summary>The field's input is disabled, so hovering over it is the one way to learn who locked it (#2616).</summary>
    [FixedAvaloniaFact]
    public async Task AFieldTheSignerLocked_SaysWhoInItsTooltip_ThoughDisabled()
    {
        using var document = PdfDocument.Open(CreateSignedForm(locked: "Name"));
        var field = document.GetAcroForm()!.FindField("Name")!;
        var input = FormFieldInputFactory.Build(field, 200, 20, 0, new NoSink())!;
        input.IsEnabled.Should().BeFalse();
        ToolTip.GetTip(input).Should().Be("Ann Lee locked this field when signing.");

        ToolTip.SetShowDelay(input, 0);
        var window = new Window { Width = 400, Height = 100, Content = input };
        window.Show();
        window.MouseMove(new global::Avalonia.Point(200, 50));
        for (var i = 0; i < 40 && !ToolTip.GetIsOpen(input); i++)
            await Task.Delay(25);
        ToolTip.GetIsOpen(input).Should().BeTrue("a disabled input shows its tooltip");
        window.Close();
    }

    private sealed class NoSink : IFormFieldEditSink
    {
        public bool AdmitEdit() => true;
        public void EditStored(PdfField field, string? newValue, string? oldValue) { }
        public void EditRejected(string fieldName, string message) { }
    }

    private static (MainWindowViewModel vm, FakeUserDialogService dialog) Open(string path)
    {
        var documentService = new PdfDocumentService(NullLogger<PdfDocumentService>.Instance);
        documentService.LoadDocument(path);
        var (vm, dialog) = CreateViewModel(documentService);
        vm.PdfCoreDocument = documentService.GetCurrentDocument();
        vm.FileState.SetDocument(path);
        return (vm, dialog);
    }

    private static void FillIn(MainWindowViewModel vm, string name, string value)
    {
        var field = vm.PdfCoreDocument!.GetAcroForm()!.FindField(name)!;
        var before = field.Value;
        field.Fill(value);
        vm.FormFields.OnFormFieldEdited(field, value, before);
    }

    private string CreateSignedForm(string? locked = null)
    {
        var unsigned = Path.Combine(_tempDir, "form.pdf");
        using (var document = PdfDocument.CreateNew())
        {
            document.Pages.AddBlank();
            document.AddTextField(1, new PdfRectangle(100, 500, 300, 520), "Name");
            var signature = document.AddSignatureField(1, new PdfRectangle(100, 100, 300, 160), "First");
            document.AddSignatureField(1, new PdfRectangle(100, 200, 300, 260), "Second");
            if (locked != null)
            {
                signature.RawDictionary["Lock"] = new PdfDictionary
                {
                    ["Action"] = new PdfName("Include"),
                    ["Fields"] = new PdfArray(new PdfString(locked)),
                };
            }
            document.Save(unsigned);
        }
        var signed = Path.Combine(_tempDir, "form_signed.pdf");
        using var certificate = TestSigningCertificates.CreateSelfSigned("Ann Lee");
        new SignatureApplicationService().SignFile(unsigned, signed, certificate, new SignatureApplicationOptions { FieldName = "First" });
        return signed;
    }
}
