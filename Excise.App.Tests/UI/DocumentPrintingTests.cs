using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.Services.Printing;
using Excise.App.Tests.Utilities.Fakes;
using Excise.App.ViewModels;
using Excise.App.Models;
using Excise.App.Tests.Utilities;
using Excise.Authoring.Editing;
using Excise.Commands;
using Excise.Core.Document;
using Excise.Drawing;
using Excise.Fonts;
using Excise.Objects.Encryption;
using Excise.Objects.Primitives;
using Excise.TestSupport;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// #1545: File ▸ Print… / Cmd+P through the platform-neutral print workflow,
/// with a fake printer in place of PDFKit. What is pinned:
/// <list type="bullet">
/// <item>the printer receives a copy of the document AS CURRENTLY EDITED, and
/// the copy is gone afterwards on every outcome (printed, cancelled, failed,
/// thrown);</item>
/// <item>pending redactions are REMOVED from the printed copy, proven by the
/// carrier-agnostic leak scanner and by mutool, with a planted-leak control
/// showing both oracles can fail;</item>
/// <item>/P bit 3 (and bit 12) gate the command and the menu item;</item>
/// <item>a platform without a printer says so.</item>
/// </list>
/// </summary>
[Collection("AvaloniaTests")]
public class DocumentPrintingTests : IDisposable
{
    private const string Secret = "PRINTSECRET1545";
    private const string Survivor = "PRINTSURVIVOR1545";

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "excise-1545-print", Guid.NewGuid().ToString("N"));
    private readonly string _printDir;

    public DocumentPrintingTests()
    {
        Directory.CreateDirectory(_tempDir);
        _printDir = Path.Combine(_tempDir, "print-copies");
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch (IOException) { }
    }

    private sealed class RecordingDialog : IUserDialogService
    {
        public List<(string Title, string Message)> Messages { get; } = new();

        public Task ShowMessageAsync(string title, string message)
        {
            Messages.Add((title, message));
            return Task.CompletedTask;
        }

        public bool ConfirmAnswer { get; set; }

        public List<string> Confirms { get; } = new();

        public Task<bool> ShowConfirmAsync(string title, string message)
        {
            Confirms.Add(title);
            return Task.FromResult(ConfirmAnswer);
        }
    }

    private sealed record Harness(
        MainWindowViewModel Vm,
        RecordingDocumentPrinter Printer,
        RecordingDialog Dialog,
        List<ToastService.ToastEventArgs> Toasts,
        PdfDocumentService DocumentService);

    private Harness Create(RecordingDocumentPrinter? printer = null, RecordingFilePicker? picker = null)
    {
        printer ??= new RecordingDocumentPrinter();
        var loggerFactory = NullLoggerFactory.Instance;
        var documentService = new PdfDocumentService(NullLogger<PdfDocumentService>.Instance);
        var redactionService = new RedactionService(NullLogger<RedactionService>.Instance, loggerFactory);
        var extraction = new PdfTextExtractionService(NullLogger<PdfTextExtractionService>.Instance);
        var redactionWorkflow = new RedactionWorkflowService(
            redactionService, NullLogger<RedactionWorkflowService>.Instance);
        var toastService = new ToastService();
        var toasts = new List<ToastService.ToastEventArgs>();
        toastService.ToastRequested += (_, args) => toasts.Add(args);
        var dialog = new RecordingDialog();
        var workflow = new DocumentPrintWorkflowService(
            redactionWorkflow, printer, NullLogger<DocumentPrintWorkflowService>.Instance, () => _printDir);

        var vm = MainWindowViewModelTestFactory.Create(
            documentService: documentService,
            redactionService: redactionService,
            textExtractionService: extraction,
            redactionWorkflowService: redactionWorkflow,
            toastService: toastService,
            dialogService: dialog,
            settingsStore: new InMemorySettingsStore(),
            filePicker: picker,
            printWorkflow: workflow);
        return new Harness(vm, printer, dialog, toasts, documentService);
    }

    private string CreateTwoTokenPdf(string name)
    {
        var path = Path.Combine(_tempDir, name);
        using var doc = PdfDocument.CreateNew();
        var page = doc.Pages.AddBlank();
        using (var g = page.GetGraphics())
        {
            var font = PdfFont.Helvetica(18);
            g.DrawString(Secret, font, PdfBrush.Black, 100, 700);
            g.DrawString(Survivor, font, PdfBrush.Black, 100, 120);
            g.Flush();
        }
        doc.Pages.AddBlank();
        doc.Save(path);
        return path;
    }

    /// <summary>Cancel at the password prompt opens the PDF for reading, and reading includes printing (#2742).</summary>
    [Fact]
    public async Task APdfWithProtectedAttachments_PrintsWithoutThePassword()
    {
        var path = Path.Combine(_tempDir, "attached.pdf");
        await File.WriteAllBytesAsync(path, AlteredEncryptedFixtures.ProtectedAttachmentOnThePage());
        var harness = Create();
        await harness.Vm.LoadDocumentAsync(path);

        await harness.Vm.Printing.PrintCommand.Execute();

        harness.Dialog.Messages.Should().BeEmpty();
        using var printed = PdfDocument.Open(harness.Printer.CopyBytes.Should().ContainSingle().Subject);
        printed.GetPage(1).Text.Should().Contain(AlteredEncryptedFixtures.PageText);
    }

    private string SaveEncrypted(string plainPath, string name, string userPassword, long permissions)
    {
        var path = Path.Combine(_tempDir, name);
        using var doc = PdfDocument.Open(File.ReadAllBytes(plainPath));
        doc.Save(path, new PdfEncryptionOptions
        {
            UserPassword = userPassword,
            OwnerPassword = "owner-1545",
            Permissions = permissions,
        });
        return path;
    }

    private string WriteSnapshot(byte[] bytes, string name)
    {
        var path = Path.Combine(_tempDir, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private void AssertNoPrintCopiesLeft()
    {
        if (!Directory.Exists(_printDir))
            return;
        Directory.GetFiles(_printDir).Should().BeEmpty("the print copy must be deleted once the print operation is over");
    }

    private static void MarkSecret(MainWindowViewModel vm)
    {
        vm.IsRedactionMode = true;
        vm.RedactionWorkflow.MarkArea(PdfPageRect.FromContentPoints(1, new PdfRectangle(40, 675, 500, 750)), Secret);
        vm.RedactionWorkflow.PendingCount.Should().Be(1);
    }

    // ── the copy: current state in, deleted afterwards ──────────────────

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Print_HandsThePrinterTheCurrentState_AndDeletesTheCopy()
    {
        var h = Create();
        await h.Vm.LoadDocumentAsync(CreateTwoTokenPdf("state.pdf"));

        // Unsaved edits: drop page 2 and add a pending type-over box.
        h.DocumentService.RemovePage(1);
        h.Vm.Typewriter.TypewriterTextOperations.Add(PdfTypewriterTextOperation.Create(
            1, new PdfRectangle(100, 400, 400, 430), "TYPEDONPRINT1545"));

        await h.Vm.Printing.PrintCommand.Execute();

        h.Printer.Requests.Should().ContainSingle();
        var request = h.Printer.Requests[0];
        h.Printer.CopyExistedDuringPrint[0].Should().BeTrue("the printer must be able to read the copy while it prints");
        request.JobTitle.Should().Be("state.pdf");
        request.Scaling.Should().Be(PrintScalingMode.ShrinkOversized, "the default scaling shrinks only oversized pages");
        Path.GetDirectoryName(request.PdfPath).Should().Be(_printDir);
        File.Exists(request.PdfPath).Should().BeFalse();
        AssertNoPrintCopiesLeft();

        using var copy = PdfDocument.Open(h.Printer.CopyBytes[0]);
        copy.PageCount.Should().Be(1, "the unsaved page removal is part of what prints");
        copy.GetPage(1).Text.Should().Contain("TYPEDONPRINT1545", "pending type-over text is flattened into the print copy");

        // Printing is not saving or applying: the UI's pending state is untouched.
        h.Vm.Typewriter.TypewriterTextOperations.Should().ContainSingle(o => o.IsPending);
        h.Vm.PdfCoreDocument!.GetPage(1).Text.Should().NotContain("TYPEDONPRINT1545",
            "the live document must not have the type-over text flattened into it by a print");
        h.Dialog.Messages.Should().BeEmpty("a cancelled print sheet needs no dialog");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Print_TheStatusBarCountsThePages_AndIsEmptyAgainAfterwards()
    {
        var h = Create();
        await h.Vm.LoadDocumentAsync(CreateTwoTokenPdf("status.pdf"));
        h.Vm.OperationStatus = string.Empty;
        var shown = new List<string>();
        h.Vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(h.Vm.OperationStatus))
                shown.Add(h.Vm.OperationStatus);
        };

        await h.Vm.Printing.PrintCommand.Execute();
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        shown.Should().Equal(
            "Preparing page 1 of 2 for printing…", "Preparing page 2 of 2 for printing…", string.Empty);
    }

    /// <summary>#2561: text still being typed on the page is on the screen, so it prints.</summary>
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Print_IncludesTextStillBeingTyped()
    {
        var h = Create();
        await h.Vm.LoadDocumentAsync(CreateTwoTokenPdf("typing.pdf"));
        // As the viewer does with an open form field: it stores the text when asked to.
        h.Vm.PageTyping.CommitFormFieldTypingRequested += (_, _) => h.Vm.Typewriter.TypewriterTextOperations.Add(
            PdfTypewriterTextOperation.Create(1, new PdfRectangle(100, 400, 400, 430), "STILLTYPING2561"));

        await h.Vm.Printing.PrintCommand.Execute();

        using var copy = PdfDocument.Open(h.Printer.CopyBytes.Should().ContainSingle().Subject);
        copy.GetPage(1).Text.Should().Contain("STILLTYPING2561");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Print_UsesTheScalingPreference()
    {
        var h = Create();
        await h.Vm.LoadDocumentAsync(CreateTwoTokenPdf("scaling.pdf"));
        h.Vm.Printing.ApplyPrintScalingPreference("ActualSize");

        await h.Vm.Printing.PrintCommand.Execute();

        h.Printer.Requests.Single().Scaling.Should().Be(PrintScalingMode.ActualSize);

        h.Vm.Printing.ApplyPrintScalingPreference("not-a-mode");
        h.Vm.Printing.PrintScaling.Should().Be(PrintScalingMode.ActualSize, "an unparseable preference keeps the current value");
    }

    /// <summary>#2374: for a printer that prints letters wrong, each page is one picture and has no text.</summary>
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Print_AsImage_SendsPagesAsPictures_InTheSameSize()
    {
        var h = Create();
        await h.Vm.LoadDocumentAsync(CreateTwoTokenPdf("image.pdf"));

        await h.Vm.Printing.PrintCommand.Execute();
        h.Vm.Printing.PrintAsImage = true;
        await h.Vm.Printing.PrintCommand.Execute();

        using var shapes = PdfDocument.Open(h.Printer.CopyBytes[0]);
        using var pictures = PdfDocument.Open(h.Printer.CopyBytes[1]);
        shapes.GetPage(1).Text.Trim().Should().NotBeEmpty();
        pictures.PageCount.Should().Be(shapes.PageCount);
        for (var page = 1; page <= pictures.PageCount; page++)
        {
            pictures.GetPage(page).Text.Trim().Should().BeEmpty();
            pictures.GetPage(page).VisualWidth.Should().BeApproximately(shapes.GetPage(page).VisualWidth, 0.01);
        }
        using var drawn = new Excise.Rendering.SkiaRenderer().RenderPage(pictures.GetPage(1), new Excise.Rendering.RenderOptions { Dpi = 36 });
        drawn.Pixels.Should().Contain(pixel => pixel.Red < 128, "the words are in the picture");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Print_Printed_DeletesTheCopy()
    {
        var h = Create(new RecordingDocumentPrinter { NextResult = DocumentPrintResult.Printed });
        await h.Vm.LoadDocumentAsync(CreateTwoTokenPdf("printed.pdf"));

        await h.Vm.Printing.PrintCommand.Execute();

        h.Printer.Requests.Should().ContainSingle();
        AssertNoPrintCopiesLeft();
        h.Dialog.Messages.Should().BeEmpty();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Print_PrinterFails_ShowsTheError_AndDeletesTheCopy()
    {
        var h = Create(new RecordingDocumentPrinter { NextResult = DocumentPrintResult.Fail("no printer 1545") });
        await h.Vm.LoadDocumentAsync(CreateTwoTokenPdf("failed.pdf"));

        await h.Vm.Printing.PrintCommand.Execute();

        h.Printer.CopyExistedDuringPrint.Should().Equal(true);
        AssertNoPrintCopiesLeft();
        h.Dialog.Messages.Should().ContainSingle(m => m.Title == "Print" && m.Message == "no printer 1545");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Print_PrinterThrows_ShowsTheError_AndDeletesTheCopy()
    {
        var h = Create(new RecordingDocumentPrinter { ThrowOnPrint = new InvalidOperationException("bridge exploded 1545") });
        await h.Vm.LoadDocumentAsync(CreateTwoTokenPdf("thrown.pdf"));

        await h.Vm.Printing.PrintCommand.Execute();

        h.Printer.CopyExistedDuringPrint.Should().Equal(true);
        AssertNoPrintCopiesLeft();
        h.Dialog.Messages.Should().ContainSingle(m => m.Message.Contains("bridge exploded 1545"));
        h.Vm.IsDocumentLoaded.Should().BeTrue("a failed print leaves the document open");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Print_CopyIsOwnerOnly_WhileItExists()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix file modes do not apply on Windows");

        UnixFileMode? mode = null;
        var printer = new RecordingDocumentPrinter { OnPrint = path => mode = File.GetUnixFileMode(path) };
        var h = Create(printer);
        await h.Vm.LoadDocumentAsync(CreateTwoTokenPdf("mode.pdf"));

        await h.Vm.Printing.PrintCommand.Execute();

        mode.Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite,
            "a plaintext print copy must not be readable by other users");
        AssertNoPrintCopiesLeft();
    }

    [Fact]
    public void StaleSweep_RemovesOldCopies_AndKeepsRecentOnes()
    {
        Directory.CreateDirectory(_printDir);
        var old = Path.Combine(_printDir, "excise-print-old.pdf");
        var recent = Path.Combine(_printDir, "excise-print-recent.pdf");
        var unrelated = Path.Combine(_printDir, "someone-else.pdf");
        foreach (var file in new[] { old, recent, unrelated })
            File.WriteAllText(file, "x");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow - DocumentPrintWorkflowService.StaleCopyAge - TimeSpan.FromMinutes(5));

        var redactionService = new RedactionService(NullLogger<RedactionService>.Instance, NullLoggerFactory.Instance);
        var workflow = new DocumentPrintWorkflowService(
            new RedactionWorkflowService(
                redactionService,
                NullLogger<RedactionWorkflowService>.Instance),
            new RecordingDocumentPrinter(),
            NullLogger<DocumentPrintWorkflowService>.Instance,
            () => _printDir);

        workflow.SweepStaleCopies().Should().Be(1);
        File.Exists(old).Should().BeFalse("a copy older than the stale age is a crash leftover");
        File.Exists(recent).Should().BeTrue("a recent copy may belong to a print still in progress");
        File.Exists(unrelated).Should().BeTrue("only excise's own print copies are swept");
    }

    [Fact]
    public void DefaultPrintDirectory_IsUnderTheAppCache_NotDocuments()
    {
        var redactionService = new RedactionService(NullLogger<RedactionService>.Instance, NullLoggerFactory.Instance);
        var workflow = new DocumentPrintWorkflowService(
            new RedactionWorkflowService(
                redactionService,
                NullLogger<RedactionWorkflowService>.Instance),
            new RecordingDocumentPrinter(),
            NullLogger<DocumentPrintWorkflowService>.Instance);

        workflow.PrintDirectory.Should().Be(Path.Combine(AppPaths.CacheDir, DocumentPrintWorkflowService.PrintDirectoryName));
        workflow.PrintDirectory.Should().NotContain(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) is { Length: > 0 } docs ? docs : "\0");
    }

    // ── redaction safety ────────────────────────────────────────────────

    /// <summary>
    /// A marked-but-not-applied redaction must be REMOVED from what prints.
    /// Both oracles are independent of excise's extractor: the carrier-agnostic
    /// scanner over the saved bytes, and mutool.
    /// </summary>
    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task Print_WithPendingRedaction_TheCopyHoldsNoRedactedText_SavedBytesOracle()
    {
        // The document as Windows gets it. The drawn pages hold glyph numbers, which only mutool can read back.
        var bytes = await PrintCopyAsync(markSecret: true, "pending", printerDrawsPages: true);

        SavedPdfLeakScanner.FindTerm(bytes, Secret).Should().BeEmpty(
            "the pending redaction must be applied to the print copy, not merely drawn over it");
        SavedPdfLeakScanner.FindTerm(bytes, Survivor).Should().NotBeEmpty(
            "content outside the marked area must still print (and proves the scanner reads this file)");
    }

    /// <summary>A save reopens the file; a mark made before it must still be on its page (#2617).</summary>
    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task Print_AfterASave_StillLeavesOutTheTextMarkedBeforeIt()
    {
        var h = Create(new RecordingDocumentPrinter { DrawsPages = true });
        await h.Vm.LoadDocumentAsync(CreateTwoTokenPdf("before-save.pdf"));
        MarkSecret(h.Vm);
        await h.Vm.SaveFileAsAsync(Path.Combine(_tempDir, "after-save.pdf"));

        await h.Vm.Printing.PrintCommand.Execute();

        var bytes = h.Printer.CopyBytes.Should().ContainSingle().Subject;
        SavedPdfLeakScanner.FindTerm(bytes, Secret).Should().BeEmpty("the mark is still on its page after the save");
        SavedPdfLeakScanner.FindTerm(bytes, Survivor).Should().NotBeEmpty("the rest of the page still prints");
    }

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task Print_WithPendingRedaction_TheCopyHoldsNoRedactedText_IndependentExtractor()
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");

        var bytes = await PrintCopyAsync(markSecret: true, "pending-mutool");
        var extracted = MutoolTextExtractor.ExtractPage(WriteSnapshot(bytes, "pending-mutool-copy.pdf"), 1);

        extracted.Should().NotBeNull("mutool must be able to read the print copy");
        extracted!.Should().NotContain(Secret, "an independent extractor must not read the redacted term from the print copy");
        extracted.Should().Contain(Survivor);
    }

    /// <summary>
    /// Planted leak: the same driver with no mark. Both oracles MUST find the
    /// term, or the two tests above could pass on a copy they cannot read.
    /// </summary>
    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task PlantedLeak_WithoutAMark_BothOraclesFindTheTerm()
    {
        var document = await PrintCopyAsync(markSecret: false, "planted", printerDrawsPages: true);
        var drawnPages = await PrintCopyAsync(markSecret: false, "planted-drawn");

        SavedPdfLeakScanner.FindTerm(document, Secret).Should().NotBeEmpty(
            "negative control: an unredacted print copy must read as leaking to the scanner");

        if (MutoolReferenceRenderer.IsAvailable)
        {
            MutoolTextExtractor.ExtractPage(WriteSnapshot(drawnPages, "planted-copy.pdf"), 1)
                .Should().Contain(Secret, "negative control: mutool must read the unredacted term");
        }
    }

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task Print_WithPendingRedaction_LeavesTheDocumentAndThePendingListAlone()
    {
        var h = Create(new RecordingDocumentPrinter { NextResult = DocumentPrintResult.Printed });
        await h.Vm.LoadDocumentAsync(CreateTwoTokenPdf("untouched.pdf"));
        MarkSecret(h.Vm);

        await h.Vm.Printing.PrintCommand.Execute();

        h.Vm.RedactionWorkflow.PendingCount.Should().Be(1, "printing is not applying");
        h.Vm.RedactionWorkflow.AppliedCount.Should().Be(0);
        h.DocumentService.GetCurrentDocument()!.GetPage(1).Text.Should().Contain(Secret,
            "the live document is only redacted by Apply All");
        h.Toasts.Should().Contain(t => t.Message.Contains("pending redactions applied"),
            "the user is told the printout differs from the unapplied document");
        AssertNoPrintCopiesLeft();
    }

    /// <summary>#2374, #2685: the file for macOS and Linux holds the pages as drawn, and nothing hidden.</summary>
    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task Print_TheDrawnPages_HoldWhatIsOnPaper_AndNothingElse()
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        var h = Create();
        await h.Vm.LoadDocumentAsync(WriteSnapshot(Excise.TestSupport.UnsafeFeatureFixtures.HiddenContent(), "hidden.pdf"));

        await h.Vm.Printing.PrintCommand.Execute();

        var bytes = h.Printer.CopyBytes.Should().ContainSingle().Subject;
        var text = MutoolTextExtractor.ExtractPage(WriteSnapshot(bytes, "hidden-copy.pdf"), 1);
        text.Should().Contain("PaperOnlyAnswer").And.Contain("SharedAnswer");
        foreach (var hidden in Excise.TestSupport.UnsafeFeatureFixtures.NotOnPaper)
        {
            text.Should().NotContain(hidden);
            SavedPdfLeakScanner.FindTerm(bytes, hidden).Should().BeEmpty($"{hidden} does not appear on paper");
        }
    }

    private async Task<byte[]> PrintCopyAsync(bool markSecret, string tag, bool printerDrawsPages = false)
    {
        var h = Create(new RecordingDocumentPrinter { DrawsPages = printerDrawsPages });
        await h.Vm.LoadDocumentAsync(CreateTwoTokenPdf($"{tag}.pdf"));
        if (markSecret)
            MarkSecret(h.Vm);

        await h.Vm.Printing.PrintCommand.Execute();

        h.Printer.CopyBytes.Should().ContainSingle();
        AssertNoPrintCopiesLeft();
        return h.Printer.CopyBytes[0];
    }

    // ── Print to PDF ────────────────────────────────────────────────────

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task PrintToPdf_SavesWhatIsOnPaper_AndNotWhatIsMarked()
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        var saved = Path.Combine(_tempDir, "result.pdf");
        var picker = new RecordingFilePicker().WillSave(saved);
        var h = Create(picker: picker);
        await h.Vm.LoadDocumentAsync(CreateTwoTokenPdf("letter.pdf"));
        MarkSecret(h.Vm);

        await h.Vm.Printing.PrintToPdfCommand.Execute();

        picker.LastSaveRequest!.SuggestedFileName.Should().Be("letter_printed.pdf");
        MutoolTextExtractor.ExtractPage(saved, 1).Should().Contain(Survivor).And.NotContain(Secret);
        h.Printer.Requests.Should().BeEmpty("nothing goes to a printer");
        h.Vm.RedactionWorkflow.PendingCount.Should().Be(1, "the open document is not changed");
        h.Toasts.Should().Contain(t => t.Message == "PDF saved");
        h.Dialog.Messages.Should().BeEmpty();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task PrintToPdf_OfAProtectedDocument_KeepsItsPassword()
    {
        var saved = Path.Combine(_tempDir, "protected.pdf");
        var h = Create(picker: new RecordingFilePicker().WillSave(saved));
        h.DocumentService.LoadDocument(
            SaveEncrypted(CreateTwoTokenPdf("plain.pdf"), "locked.pdf", "user-2374", permissions: -4), "user-2374");

        await h.Vm.Printing.PrintToPdfCommand.Execute();

        var openWithout = () => PdfDocument.Open(File.ReadAllBytes(saved));
        openWithout.Should().Throw<Exception>("the copy needs the password too");
        using var copy = PdfDocument.Open(File.ReadAllBytes(saved), new PdfOpenOptions { UserPassword = "user-2374" });
        copy.PageCount.Should().Be(2);
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task PrintToPdf_DoesNotReplaceTheOpenDocument()
    {
        var source = CreateTwoTokenPdf("open.pdf");
        var before = File.ReadAllBytes(source);
        var h = Create(picker: new RecordingFilePicker().WillSave(source).WillSave(null));
        await h.Vm.LoadDocumentAsync(source);

        await h.Vm.Printing.PrintToPdfCommand.Execute();

        File.ReadAllBytes(source).Should().Equal(before);
        h.Dialog.Messages.Should().ContainSingle(m => m.Title == "Choose Another Name");
    }

    // ── encryption ──────────────────────────────────────────────────────

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Print_PasswordProtectedDocument_PrintsAPlaintextCopy_ThatIsDeleted()
    {
        var h = Create();
        var encrypted = SaveEncrypted(CreateTwoTokenPdf("enc-src.pdf"), "enc.pdf", "user-1545", permissions: -4);
        h.DocumentService.LoadDocument(encrypted, "user-1545");
        h.DocumentService.IsEncrypted.Should().BeTrue();

        await h.Vm.Printing.PrintCommand.Execute();

        h.Printer.Requests.Should().ContainSingle();
        using (var copy = PdfDocument.Open(h.Printer.CopyBytes[0]))
        {
            copy.IsEncrypted.Should().BeFalse(
                "the print copy is deliberately plaintext so PDFKit needs no password (see DocumentPrintWorkflowService)");
        }
        AssertNoPrintCopiesLeft();
        File.Exists(encrypted).Should().BeTrue();
        using var source = PdfDocument.Open(File.ReadAllBytes(encrypted), new PdfOpenOptions { UserPassword = "user-1545" });
        source.IsEncrypted.Should().BeTrue("printing must not touch the encrypted source");
    }

    // ── permissions ─────────────────────────────────────────────────────

    // #2409: restrictions are not enforced by default. A print-denied document prints, with no
    // dialog and no toast, and the status bar names the restriction.
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Print_PrintAndCopyDeniedDocument_PrintsByDefault_WithoutAsking_AndTheStatusBarSaysSo()
    {
        var h = Create();
        // Bits 3 (print) and 5 (copy) cleared.
        var restricted = SaveEncrypted(CreateTwoTokenPdf("default-src.pdf"), "default.pdf", "", permissions: -4 & ~4L & ~16L);
        await h.Vm.LoadDocumentAsync(restricted);
        h.DocumentService.GetCurrentDocument()!.EffectivePermissions.Allows(DocumentAction.Print).Should().BeFalse("fixture precondition");

        h.Vm.Permissions.EnforceDocumentRestrictions.Should().BeFalse("restrictions are not enforced by default");
        h.Vm.Printing.CanPrint.Should().BeTrue();
        h.Vm.Permissions.CanCopyContent.Should().BeTrue();
        h.Vm.Permissions.HasDocumentRestrictions.Should().BeTrue("the notice still shows");
        h.Vm.Permissions.DocumentRestrictionsLabel.Should().Be("Not enforced: printing, copying");
        h.Vm.Permissions.DocumentRestrictionsToolTip.Should().Contain("Printing").And.Contain("Copying text and images")
            .And.Contain("does not enforce");

        await h.Vm.Printing.PrintCommand.Execute();

        h.Printer.Requests.Should().ContainSingle("a print-denied document prints by default");
        h.Dialog.Confirms.Should().BeEmpty("nothing asks for confirmation");
        h.Toasts.Should().BeEmpty("no toast on open or on print");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Print_PrintDeniedDocument_WhenEnforced_IsBlockedWithAToast_AndTheMenuItemIsDisabled()
    {
        var h = Create();
        h.Vm.Permissions.EnforceDocumentRestrictions = true;
        // Bit 3 (value 4) cleared; everything else allowed.
        var restricted = SaveEncrypted(CreateTwoTokenPdf("noprint-src.pdf"), "noprint.pdf", "", permissions: -4 & ~4L);
        await h.Vm.LoadDocumentAsync(restricted);
        h.Vm.IsDocumentLoaded.Should().BeTrue("an empty user password opens without a prompt");
        h.DocumentService.GetCurrentDocument()!.EffectivePermissions.Allows(DocumentAction.Print).Should().BeFalse("fixture precondition");

        h.Vm.Printing.CanPrint.Should().BeFalse("Print… must be disabled when /P denies printing and enforcement is on");
        h.Vm.Printing.PrintDisabledReason.Should().Contain("do not allow printing");
        h.Vm.Permissions.DocumentRestrictionsLabel.Should().Be("Restricted: printing");

        await h.Vm.Printing.PrintCommand.Execute();

        h.Printer.Requests.Should().BeEmpty("an enforced print-denied document must never reach the printer");
        h.Toasts.Should().ContainSingle(t =>
            t.Message.Contains("Blocked by document permissions") &&
            t.Details != null && t.Details.Contains("/P bit 3"));
        AssertNoPrintCopiesLeft();

        var raised = new List<string?>();
        h.Vm.Printing.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        h.Vm.Permissions.IgnoreDocumentPermissions = true;
        raised.Should().Contain(nameof(PrintActions.CanPrint));
        h.Vm.Printing.CanPrint.Should().BeTrue("the scripting override re-enables Print…");

        await h.Vm.Printing.PrintCommand.Execute();
        h.Printer.Requests.Should().ContainSingle("the override lets the print through");
    }

    // #2409: Document ▸ Enforce Document Restrictions is a per-session toggle that never asks.
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task EnforceRestrictionsToggle_FlipsEnforcement_WithoutAsking_AndLeavesThePreferenceAlone()
    {
        var h = Create();
        var restricted = SaveEncrypted(CreateTwoTokenPdf("toggle-src.pdf"), "toggle.pdf", "", permissions: -4 & ~4L);
        await h.Vm.LoadDocumentAsync(restricted);
        h.Vm.Printing.CanPrint.Should().BeTrue("fixture precondition: not enforced by default");

        var raised = new List<string?>();
        h.Vm.Permissions.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        h.Vm.Printing.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        await h.Vm.Permissions.ToggleEnforceDocumentRestrictionsCommand.Execute();
        h.Vm.Permissions.EnforceDocumentRestrictions.Should().BeTrue();
        raised.Should().Contain(nameof(DocumentPermissionGate.EnforceDocumentRestrictions), "the menu's check mark follows it");
        raised.Should().Contain([nameof(PrintActions.CanPrint), nameof(PrintActions.PrintToolTip)], "the Print button follows it");
        h.Vm.Printing.CanPrint.Should().BeFalse("the restriction binds");
        h.Vm.Printing.PrintToolTip.Should().Contain("Enforce Document Restrictions", "the disabled button says how to get past it");
        h.Vm.Permissions.EnforceDocumentRestrictionsPreference.Should().BeFalse("the menu toggle is for this session only");

        await h.Vm.Permissions.ToggleEnforceDocumentRestrictionsCommand.Execute();
        h.Vm.Permissions.EnforceDocumentRestrictions.Should().BeFalse();
        h.Vm.Printing.CanPrint.Should().BeTrue();
        h.Dialog.Confirms.Should().BeEmpty("neither direction asks");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public void EnforcePreference_TurnsEnforcementOn_AndIsWrittenToSettings()
    {
        var h = Create();
        h.Vm.Permissions.EnforceDocumentRestrictionsPreference = true;
        h.Vm.Permissions.EnforceDocumentRestrictions.Should().BeTrue("the preference sets the session state");

        var settings = new Excise.App.Models.WindowSettings();
        settings.EnforceDocumentRestrictions.Should().BeFalse("off by default");
        h.Vm.PerformancePrefs.WritePreferencesTo(settings);
        settings.EnforceDocumentRestrictions.Should().BeTrue();

        h.Vm.Permissions.EnforceDocumentRestrictions = false;
        h.Vm.PerformancePrefs.WritePreferencesTo(settings);
        settings.EnforceDocumentRestrictions.Should().BeTrue("the session toggle never changes the stored preference");
    }

    [Fact]
    public void EnforceRestrictionsCommand_IsInTheRegistry()
    {
        var command = Excise.Commands.PdfCommandRegistry.Get(Excise.Commands.PdfCommandIds.EnforceRestrictions);
        command.Should().NotBeNull();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Print_DegradedOnlyDocument_PrintsAtFullQualityByDefault_AndIsBlockedWhenEnforced()
    {
        var h = Create();
        // Bit 12 (value 2048) cleared: printing allowed only in degraded form.
        var degraded = SaveEncrypted(CreateTwoTokenPdf("lowq-src.pdf"), "lowq.pdf", "", permissions: -4 & ~2048L);
        await h.Vm.LoadDocumentAsync(degraded);
        var permissions = h.DocumentService.GetCurrentDocument()!.EffectivePermissions;
        permissions.Allows(DocumentAction.Print).Should().BeTrue("fixture precondition");
        permissions.Allows(DocumentAction.PrintHighQuality).Should().BeFalse("fixture precondition");

        h.Vm.Printing.CanPrint.Should().BeTrue("not enforced by default; excise prints at full quality");
        await h.Vm.Printing.PrintCommand.Execute();
        h.Printer.Requests.Should().ContainSingle();

        h.Vm.Permissions.EnforceDocumentRestrictions = true;
        h.Vm.Printing.CanPrint.Should().BeFalse();
        await h.Vm.Printing.PrintCommand.Execute();

        h.Printer.Requests.Should().ContainSingle("enforced: excise cannot produce degraded output");
        h.Toasts.Should().ContainSingle(t => t.Details != null && t.Details.Contains("/P bit 12"));
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task CanPrint_FollowsTheDocumentLifecycle()
    {
        var h = Create();
        h.Vm.Printing.CanPrint.Should().BeFalse("nothing to print before a document is open");
        h.Vm.Printing.PrintDisabledReason.Should().Be(PrintActions.PrintNeedsDocumentMessage);

        var raised = new List<string?>();
        h.Vm.Printing.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        await h.Vm.LoadDocumentAsync(CreateTwoTokenPdf("lifecycle.pdf"));

        raised.Should().Contain(nameof(PrintActions.CanPrint), "the menu item must be told to re-enable");
        h.Vm.Printing.CanPrint.Should().BeTrue();
        h.Vm.Printing.PrintDisabledReason.Should().BeNull();

        raised.Clear();
        await h.Vm.CloseDocumentCommand.Execute();
        raised.Should().Contain(nameof(PrintActions.CanPrint));
        h.Vm.Printing.CanPrint.Should().BeFalse();
    }

    // ── platforms without a printer ─────────────────────────────────────

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Print_OnAPlatformWithoutAPrinter_ExplainsWhy_AndWritesNothing()
    {
        var h = Create(new RecordingDocumentPrinter { IsSupported = false });
        await h.Vm.LoadDocumentAsync(CreateTwoTokenPdf("unsupported.pdf"));

        h.Vm.Printing.CanPrint.Should().BeTrue("the item stays enabled so the command can explain itself");
        await h.Vm.Printing.PrintCommand.Execute();

        h.Printer.Requests.Should().BeEmpty();
        h.Dialog.Messages.Should().ContainSingle(m =>
            m.Title == "Print" && m.Message == UnsupportedDocumentPrinter.DefaultReason);
        Directory.Exists(_printDir).Should().BeFalse("no copy is written when nothing can print it");
    }

    [Fact]
    public void Factory_PicksThePlatformsPrinter_AndTheHonestRefusalElsewhere()
    {
        var printer = DesktopServices.CreatePrinter(NullLoggerFactory.Instance);
        if (OperatingSystem.IsMacOS())
        {
            printer.Should().BeOfType<MacPdfKitDocumentPrinter>();
            printer.IsSupported.Should().BeTrue();
        }
        else if (OperatingSystem.IsWindows())
        {
            // #1546. Not executed on the macOS dev box.
            printer.Should().BeOfType<WindowsDocumentPrinter>();
            printer.IsSupported.Should().Be(Environment.Is64BitProcess);
        }
        else if (OperatingSystem.IsLinux())
        {
            printer.Should().BeOfType<LinuxDocumentPrinter>();
        }
        else
        {
            printer.Should().BeOfType<UnsupportedDocumentPrinter>();
            printer.IsSupported.Should().BeFalse();
        }
    }
}
