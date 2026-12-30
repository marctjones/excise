using System.Reactive.Linq;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.App.Tests.Utilities.Fakes;
using Excise.App.ViewModels;
using Excise.Authoring.Editing;
using Excise.Core.Document;
using Excise.Core.Document.Signing;
using Excise.Objects.Encryption;
using Excise.Objects.Primitives;
using Excise.Signatures;
using Excise.TestSupport;
using Excise.Rendering.Verification;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// #2561: a new file made while areas are marked for redaction, or while Add Text is unsaved. The
/// written file is searched as saved bytes, not read back by excise's own text extraction alone.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class OutgoingCopyTests : IDisposable
{
    private const string TypedText = "TYPEDNOTE2561";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"excise-outgoing-{Guid.NewGuid():N}");
    private readonly Dialogs _dialogs = new();
    private readonly RecordingFilePicker _picker = new();

    public OutgoingCopyTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
    }

    private sealed class Dialogs : IUserDialogService
    {
        public MarkedAreasDecision Answer { get; set; } = MarkedAreasDecision.Cancel;
        public List<string> Questions { get; } = new();
        public List<string> Messages { get; } = new();

        public Task ShowMessageAsync(string title, string message)
        {
            Messages.Add(message);
            return Task.CompletedTask;
        }

        public bool Confirm { get; set; } = true;
        public List<string> Confirmations { get; } = new();

        public Task<bool> ShowConfirmAsync(string title, string message)
        {
            Confirmations.Add(message);
            return Task.FromResult(Confirm);
        }

        public Task<MarkedAreasDecision> AskAboutMarkedAreasAsync(string title, string message)
        {
            Questions.Add(message);
            return Task.FromResult(Answer);
        }

        public Task<MarkedAreasDecision> AskToSaveMarkedAreasAsync(string title, string message)
        {
            Questions.Add(message);
            return Task.FromResult(Answer);
        }

        public UnsavedChangesDecision CloseAnswer { get; set; } = UnsavedChangesDecision.Cancel;

        public Task<UnsavedChangesDecision> AskToSaveMarkedOnCloseAsync(string title, string message)
        {
            Questions.Add(message);
            return Task.FromResult(CloseAnswer);
        }
    }

    private string Target(string name) => Path.Combine(_dir, name);

    private static string Secret(int page) => $"Secret on Page {page}";

    /// <summary>Three pages, each with its own secret line; <paramref name="markedPage"/> 0 marks none.</summary>
    private async Task<MainWindowViewModel> OpenAsync(int markedPage = 0, bool typed = false, PdfEncryptionOptions? encryption = null)
    {
        var source = Target("source.pdf");
        TestPdfGenerator.CreateMultiPagePdf(source, pageCount: 3);
        if (encryption != null)
        {
            var plain = File.ReadAllBytes(source);
            using var document = PdfDocument.Open(plain);
            document.Save(source, encryption);
        }

        var vm = MainWindowViewModelTestFactory.Create(dialogService: _dialogs, filePicker: _picker);
        await vm.LoadDocumentAsync(source);
        if (markedPage > 0)
        {
            var height = vm.PdfCoreDocument!.GetPage(markedPage).Height;
            vm.RedactionWorkflow.MarkArea(
                PdfPageRect.FromContentPoints(markedPage, new PdfRectangle(90, height - 215, 410, height - 180)),
                Secret(markedPage));
            vm.FileState.PendingRedactionsCount = vm.RedactionWorkflow.PendingCount;
        }

        if (typed)
            vm.Typewriter.TypewriterTextOperations.Add(PdfTypewriterTextOperation.Create(
                1, new PdfRectangle(100, 400, 400, 430), TypedText));
        return vm;
    }

    private static bool Holds(string path, string term) =>
        SavedPdfLeakScanner.FindTerm(File.ReadAllBytes(path), term).Any();

    private static string TextOf(string path)
    {
        using var document = PdfDocument.Open(path);
        return string.Concat(document.Pages.Select(p => p.Text));
    }

    // ---------------------------------------------------------------- Save (#2617)

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Save_OfACopyWithMarks_AsksOnce_AndClosingCanSaveAnyway()
    {
        var vm = await OpenAsync(markedPage: 2);
        var copy = Target("copy.pdf");
        await vm.SaveFileAsAsync(copy);
        vm.PageOrganization.RotatePageRightCommand.Execute().Subscribe();
        vm.FileState.PageEditsCount.Should().Be(1);
        var before = File.ReadAllBytes(copy);

        _dialogs.Answer = MarkedAreasDecision.Cancel;
        await vm.SaveFileCommand.Execute();
        File.ReadAllBytes(copy).Should().Equal(before, "Cancel writes nothing");
        _dialogs.Questions.Should().ContainSingle().Which.Should().Contain("The saved file would still contain");

        _dialogs.Questions.Clear();
        _dialogs.CloseAnswer = UnsavedChangesDecision.SaveWithMarks;
        (await vm.ConfirmDiscardUnsavedChangesAsync("close this document")).Should().BeTrue("the file was saved");
        _dialogs.Questions.Should().ContainSingle("closing asks one question");
        File.ReadAllBytes(copy).Should().NotEqual(before);
        vm.HasUnsavedDocumentChanges.Should().BeFalse("the window's own check must not ask again");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ApplyRedactions_AfterASave_StillRemovesTheMarkedText()
    {
        var vm = await OpenAsync(markedPage: 2);
        await vm.SaveFileAsAsync(Target("copy.pdf"));
        var output = Target("redacted.pdf");
        _picker.WillSave(output);

        await vm.ApplyAllRedactionsCommand.Execute();

        Holds(output, Secret(2)).Should().BeFalse("the mark is still on its page after the save");
        TextOf(output).Should().Contain(Secret(1)).And.Contain(Secret(3));
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task CommandsThatMakeANewFile_RefuseTheOpenDocumentsOwn()
    {
        var vm = await OpenAsync(markedPage: 2);
        _dialogs.Answer = MarkedAreasDecision.Keep;
        var source = Target("source.pdf");
        var before = File.ReadAllBytes(source);

        async Task Refuses(string name, Func<Task> command)
        {
            _dialogs.Messages.Clear();
            _picker.WillSave(source).WillSave(Target(name));
            await command();
            File.ReadAllBytes(source).Should().Equal(before, "{0} must not replace the open file", name);
            File.Exists(Target(name)).Should().BeTrue("the second name is fine");
            _dialogs.Messages.Should().Contain(m => m.StartsWith("That is the document you have open"));
        }

        await Refuses("page.pdf", async () => await vm.PageOrganization.ExtractPagesCommand.Execute());
        await Refuses("unprotected.pdf", () => vm.Security.RemoveProtectionWithPickerAsync());
        await Refuses("redacted.pdf", async () => await vm.ApplyAllRedactionsCommand.Execute());
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Combine_RefusesToReplaceAFileBeingCombined()
    {
        var vm = await OpenAsync();
        var first = Target("first.pdf");
        var second = Target("second.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(first, "First");
        TestPdfGenerator.CreateSimpleTextPdf(second, "Second");
        var before = File.ReadAllBytes(second);
        vm.PickPdfFilesOverride = _ => Task.FromResult<IReadOnlyList<string>>([first, second]);
        var output = Target("both.pdf");
        _picker.WillSave(second).WillSave(output);

        await vm.PageOrganization.CombineDocumentsCommand.Execute();

        File.ReadAllBytes(second).Should().Equal(before);
        TextOf(output).Should().Contain("First").And.Contain("Second");
        _dialogs.Messages.Should().ContainSingle().Which.Should().StartWith("That is one of the files you are combining");
    }

    // ---------------------------------------------------------------- Security

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Security_RedactInTheNewFile_RemovesTheMarkedText_AndKeepsTheMark()
    {
        var vm = await OpenAsync(markedPage: 2);
        _dialogs.Answer = MarkedAreasDecision.Redact;
        var output = Target("unprotected.pdf");
        _picker.WillSave(output);

        (await vm.Security.RemoveProtectionWithPickerAsync()).Should().Be(output);

        Holds(output, Secret(2)).Should().BeFalse("the user chose to redact the new file");
        TextOf(output).Should().Contain(Secret(1)).And.Contain(Secret(3));
        _dialogs.Questions.Should().ContainSingle().Which.Should().StartWith("1 area is marked");
        _dialogs.Messages.Should().ContainSingle().Which.Should().Contain("Verification report:");
        vm.RedactionWorkflow.PendingCount.Should().Be(1, "the open document keeps its marks");
        vm.PdfCoreDocument!.GetPage(2).Text.Should().Contain(Secret(2));
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Security_KeepMarkedContent_WritesItAsBefore()
    {
        var vm = await OpenAsync(markedPage: 2);
        _dialogs.Answer = MarkedAreasDecision.Keep;
        var output = Target("kept.pdf");
        _picker.WillSave(output);

        await vm.Security.RemoveProtectionWithPickerAsync();

        TextOf(output).Should().Contain(Secret(2));
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Security_Cancelled_NeverOpensThePicker()
    {
        var vm = await OpenAsync(markedPage: 2);

        (await vm.Security.RemoveProtectionWithPickerAsync()).Should().BeNull();

        _dialogs.Questions.Should().ContainSingle();
        _picker.SaveRequests.Should().BeEmpty();
    }

    /// <summary>#2895: the file is written beside the window, so the document can change or close meanwhile.</summary>
    [FixedAvaloniaTheory(Timeout = 60000)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ACopyBeingWritten_HoldsTheDocumentAsItWas(bool flattened, bool closes)
    {
        var vm = await OpenAsync();
        var output = Target("copy.pdf");
        _picker.WillSave(output);
        var writes = 0;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(vm.OperationStatus) || !vm.OperationStatus.StartsWith("Writing", StringComparison.Ordinal))
                return;
            writes++;
            if (closes)
                vm._documentService.CloseDocument();
            else
                vm.PdfCoreDocument!.Pages.RemoveAt(1);
        };

        if (flattened)
            await vm.FormFields.SaveFlattenedFormCopyAsAsync(output);
        else
            (await vm.Security.ApplySecurityWithPickerAsync("", "owner", permissions: -4)).Should().Be(output);

        writes.Should().Be(1);
        vm.OperationStatus.Should().BeEmpty();
        TextOf(output).Should().Contain(Secret(1)).And.Contain(Secret(2)).And.Contain(Secret(3));
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ANewFile_IsNotWrittenOnTheWindowsThread()
    {
        var vm = await OpenAsync();
        var window = Environment.CurrentManagedThreadId;
        var writer = window;

        await vm.OutgoingCopies.WriteAsync(() => writer = Environment.CurrentManagedThreadId);

        writer.Should().NotBe(window);
    }

    /// <summary>The prepared copy is unencrypted, so the protection must come from the open document.</summary>
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Security_WithTypedText_IncludesIt_AndKeepsTheDocumentsPermissions()
    {
        var restricted = new PdfEncryptionOptions { UserPassword = "", OwnerPassword = "owner", Permissions = -3392 };
        var vm = await OpenAsync(typed: true, encryption: restricted);
        var output = Target("protected.pdf");

        using (var copy = await vm.OutgoingCopies.PrepareAsync(await vm.OutgoingCopies.AskAsync()))
            copy!.Document.Save(output, DocumentSecurityActions.Protection(copy.Original, "", "new-owner", PdfEncryptionAlgorithm.Aes256));

        _dialogs.Questions.Should().BeEmpty("typed text is included without a question");
        using var written = PdfDocument.Open(output);
        written.IsEncrypted.Should().BeTrue();
        written.Permissions.RawValue.Should().Be(-3392);
        written.GetPage(1).Text.Should().Contain(TypedText);
        vm.Typewriter.TypewriterTextOperations.Should().ContainSingle("the open document keeps its typed text");
    }

    // ------------------------------------------------------- Extract and Split

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Extract_RedactInTheNewFile_RemovesTheMarkedText()
    {
        var vm = await OpenAsync(markedPage: 2);
        _dialogs.Answer = MarkedAreasDecision.Redact;
        var output = Target("extract.pdf");

        await vm.PageOrganization.ExtractPagesToFileAsync(output, [0, 1]);

        Holds(output, Secret(2)).Should().BeFalse();
        TextOf(output).Should().Contain(Secret(1));
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Extract_WithTheMarkOnAnotherPage_DoesNotAsk_AndIncludesTypedText()
    {
        var vm = await OpenAsync(markedPage: 2, typed: true);
        var output = Target("extract-other.pdf");

        await vm.PageOrganization.ExtractPagesToFileAsync(output, [0]);

        _dialogs.Questions.Should().BeEmpty();
        TextOf(output).Should().Contain(Secret(1)).And.Contain(TypedText);
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Extract_Cancelled_WritesNothing()
    {
        var vm = await OpenAsync(markedPage: 2);
        var output = Target("extract-cancelled.pdf");

        await vm.PageOrganization.ExtractPagesToFileAsync(output, [1]);

        File.Exists(output).Should().BeFalse();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Extract_FromAnEncryptedDocument_StaysEncrypted_WhenRedacted()
    {
        var protection = new PdfEncryptionOptions { UserPassword = "", OwnerPassword = "owner", Permissions = -4 };
        var vm = await OpenAsync(markedPage: 2, encryption: protection);
        _dialogs.Answer = MarkedAreasDecision.Redact;
        var output = Target("extract-encrypted.pdf");

        await vm.PageOrganization.ExtractPagesToFileAsync(output, [1]);

        using var written = PdfDocument.Open(output);
        written.IsEncrypted.Should().BeTrue();
        written.GetPage(1).Text.Should().NotContain(Secret(2));
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Split_RedactInTheNewFiles_RemovesTheMarkedText()
    {
        var vm = await OpenAsync(markedPage: 2);
        _dialogs.Answer = MarkedAreasDecision.Redact;
        _picker.WillPickFolder(_dir);
        vm.ShowDialogOverride = async dialog =>
        {
            await ((SplitDocumentDialogViewModel)dialog).ConfirmCommand.Execute();
            return true;
        };

        await vm.PageOrganization.SplitDocumentCommand.Execute();

        var parts = Directory.GetFiles(_dir, "source_*.pdf");
        parts.Should().NotBeEmpty();
        parts.Should().NotContain(p => Holds(p, Secret(2)));
        string.Concat(parts.Select(TextOf)).Should().Contain(Secret(1)).And.Contain(Secret(3));
    }

    /// <summary>#2617: Split names its files itself, so it asks before one of them replaces a file.</summary>
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Split_AsksBeforeReplacingFiles()
    {
        var vm = await OpenAsync();
        _picker.WillPickFolder(_dir);
        vm.ShowDialogOverride = async dialog =>
        {
            await ((SplitDocumentDialogViewModel)dialog).ConfirmCommand.Execute();
            return true;
        };
        File.WriteAllText(Target("source_2.pdf"), "mine");

        _dialogs.Confirm = false;
        await vm.PageOrganization.SplitDocumentCommand.Execute();

        _dialogs.Confirmations.Should().ContainSingle().Which.Should().Contain("source_2.pdf");
        File.ReadAllText(Target("source_2.pdf")).Should().Be("mine");
        File.Exists(Target("source_1.pdf")).Should().BeFalse();

        _dialogs.Confirm = true;
        _picker.WillPickFolder(_dir);
        await vm.PageOrganization.SplitDocumentCommand.Execute();

        TextOf(Target("source_2.pdf")).Should().Contain(Secret(2));
    }

    // ------------------------------ Flattened copy, images, dragging, Combine

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task FlattenedCopy_KeepMarkedContent_LeavesTheMarkedDocumentOpen()
    {
        var vm = await OpenAsync(markedPage: 2);
        _dialogs.Answer = MarkedAreasDecision.Keep;
        var output = Target("flat-kept.pdf");

        await vm.FormFields.SaveFlattenedFormCopyAsAsync(output);

        TextOf(output).Should().Contain(Secret(2));
        vm.FileState.CurrentFilePath.Should().Be(Target("source.pdf"));
        vm.RedactionWorkflow.PendingCount.Should().Be(1);
        vm.HasUnsavedDocumentChanges.Should().BeTrue();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task FlattenedCopy_RedactInTheNewFile_RemovesTheMarkedText_AndTheDocumentStaysOpen()
    {
        var vm = await OpenAsync(markedPage: 2);
        _dialogs.Answer = MarkedAreasDecision.Redact;
        var output = Target("flat-redacted.pdf");

        await vm.FormFields.SaveFlattenedFormCopyAsAsync(output);

        Holds(output, Secret(2)).Should().BeFalse();
        TextOf(output).Should().Contain(Secret(1));
        vm.FileState.CurrentFilePath.Should().Be(Target("source.pdf"));
    }

    /// <summary>A flattened copy cannot match a certificate signature, so it has none, and that is said.</summary>
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task FlattenedCopy_LeavesTheCertificateSignatureOut()
    {
        var (plain, signed, output) = (Target("plain.pdf"), Target("signed.pdf"), Target("flat.pdf"));
        TestPdfGenerator.CreateSimpleTextPdf(plain, "A contract");
        using (var certificate = TestSigningCertificates.CreateSelfSigned("Ann Lee"))
            new SignatureApplicationService().SignFile(plain, signed, certificate, new SignatureApplicationOptions
            {
                Place = (1, new PdfRectangle(100, 200, 300, 260)),
            });
        var vm = MainWindowViewModelTestFactory.Create(dialogService: _dialogs, filePicker: _picker);
        var toasts = new List<string?>();
        vm.ToastService.ToastRequested += (_, e) => toasts.Add(e.Details);
        await vm.LoadDocumentAsync(signed);

        await vm.FormFields.SaveFlattenedFormCopyAsAsync(output);

        System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(output)).Should().NotContain("/ByteRange");
        using var flat = PdfDocument.Open(output);
        flat.GetPage(1).GetAnnotations().Should().BeEmpty();
        TextOf(output).Should().Contain("A contract");
        toasts.Should().Contain(t => t!.StartsWith("Its certificate signature was left out"));
        SignedFieldDetector.HasSignedField(vm.PdfCoreDocument!).Should().BeTrue("the open document is not changed");
    }

    /// <summary>#2589: the document stays open with its form, so its own file must keep it.</summary>
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task FlattenedCopy_IsNotWrittenOverTheOpenFile()
    {
        var vm = await OpenAsync();
        var source = Target("source.pdf");
        var before = File.ReadAllBytes(source);

        await vm.FormFields.SaveFlattenedFormCopyAsAsync(source);

        File.ReadAllBytes(source).Should().Equal(before);
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ImageExport_AsksOnlyForTheExportedPage_AndCancelWritesNothing()
    {
        var vm = await OpenAsync(markedPage: 2);
        var first = Target("one.png");

        await vm.PageImageExport.ExportCurrentPageToImageAsync(first);

        _dialogs.Questions.Should().BeEmpty("page 1 has no marks");
        File.Exists(first).Should().BeTrue();

        await vm.PageImageExport.ExportPagesToImagesAsync(_dir);

        _dialogs.Questions.Should().ContainSingle();
        Directory.GetFiles(_dir, "source_page*.png").Should().BeEmpty();
    }

    /// <summary>#2602: the images are named after the document, and existing ones are not replaced unasked.</summary>
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ImageExport_OfAllPages_AsksBeforeReplacingFiles()
    {
        var vm = await OpenAsync();
        File.WriteAllText(Target("page_001.png"), "another document's");

        await vm.PageImageExport.ExportPagesToImagesAsync(_dir);

        _dialogs.Confirmations.Should().BeEmpty();
        Directory.GetFiles(_dir, "source_page*.png").Should().HaveCount(3);
        File.ReadAllText(Target("page_001.png")).Should().Be("another document's");

        File.WriteAllText(Target("source_page002.png"), "mine");
        _dialogs.Confirm = false;
        await vm.PageImageExport.ExportPagesToImagesAsync(_dir);

        _dialogs.Confirmations.Should().ContainSingle().Which.Should().Contain("source_page001.png").And.Contain("2 more");
        File.ReadAllText(Target("source_page002.png")).Should().Be("mine");

        _dialogs.Confirm = true;
        await vm.PageImageExport.ExportPagesToImagesAsync(_dir);

        File.ReadAllBytes(Target("source_page002.png")).Should().StartWith(new byte[] { 0x89, (byte)'P' });
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ImageExport_DrawsTypedText()
    {
        var plain = Target("plain.png");
        var typed = Target("typed.png");
        await (await OpenAsync()).PageImageExport.ExportCurrentPageToImageAsync(plain);
        await (await OpenAsync(typed: true)).PageImageExport.ExportCurrentPageToImageAsync(typed);

        File.ReadAllBytes(typed).Should().NotEqual(File.ReadAllBytes(plain));
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task DraggedPages_WithAMark_AreRefused_AndOthersIncludeTypedText()
    {
        var vm = await OpenAsync(markedPage: 2, typed: true);

        vm.PageOrganization.CreateDraggedPages([1]).Should().BeNull();
        using var dragged = vm.PageOrganization.CreateDraggedPages([0]);

        dragged.Should().NotBeNull();
        TextOf(dragged!.Path).Should().Contain(TypedText).And.Contain(Secret(1));
    }

    [Theory]
    [InlineData(0, "The saved file: unsaved changes are not included")]
    [InlineData(1, "The saved file: unsaved changes and 1 redaction mark are not included")]
    [InlineData(3, "The saved file: unsaved changes and 3 redaction marks are not included")]
    public void Combine_NamesTheOpenDocumentsMarks(int marks, string detail)
    {
        var open = Target("open.pdf");
        var dialog = new CombineDocumentsDialogViewModel(
            [open], () => Task.FromResult<IReadOnlyList<string>>([]), open, openDocumentHasUnsavedChanges: true, marks);

        dialog.Files.Should().ContainSingle().Which.Detail.Should().Be(detail);
    }
}
