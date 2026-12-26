using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.App.Tests.Utilities;
using Excise.App.Tests.Utilities.Fakes;
using Excise.App.ViewModels;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// The pieces moved out of the main view-model (#2381): page-image export, text copy, link
/// hover and refusal, and the /Redact notice. Each refusal, cancel and
/// failure path is driven through the window's view-model, the way the menus reach them.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class MainWindowChildActionsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"excise-child-actions-{Guid.NewGuid():N}");

    public MainWindowChildActionsTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private string TextPdf(string name, string text) =>
        TestPdfGenerator.CreateSimpleTextPdf(Path.Combine(_dir, name), text);

    /// <summary>A one-page document whose /P clears bit 5 (no extraction), opened with no user password.</summary>
    private string ExtractForbiddenPdf()
    {
        var plain = TextPdf("plain.pdf", "Extract-forbidden text");
        var path = Path.Combine(_dir, "no-extract.pdf");
        using var doc = Excise.Core.Document.PdfDocument.Open(File.ReadAllBytes(plain));
        doc.Save(path, new Excise.Core.Encryption.PdfEncryptionOptions
        {
            UserPassword = "",
            OwnerPassword = "owner-2381",
            Permissions = -4 & ~16L,
        });
        return path;
    }

    private static (MainWindowViewModel Vm, List<ToastService.ToastEventArgs> Toasts) Create(
        IFilePicker? picker = null, ITextClipboard? clipboard = null)
    {
        var toastService = new ToastService();
        var toasts = new List<ToastService.ToastEventArgs>();
        toastService.ToastRequested += (_, e) => toasts.Add(e);
        var vm = MainWindowViewModelTestFactory.Create(
            toastService: toastService, filePicker: picker, clipboard: clipboard, thumbnailPrewarmEnabled: false);
        return (vm, toasts);
    }

    // ── Page-image export ───────────────────────────────────────────────────

    [FixedAvaloniaFact]
    public async Task Export_WithNoDocument_AsksForNothing_AndWritesNothing()
    {
        var picker = new RecordingFilePicker();
        var (vm, _) = Create(picker);
        var output = Path.Combine(_dir, "none.png");

        await vm.PageImageExport.ExportCurrentPageAsync();
        await vm.PageImageExport.ExportPagesAsync();
        await vm.PageImageExport.ExportCurrentPageToImageAsync(output);
        await vm.PageImageExport.ExportPagesToImagesAsync(_dir);

        picker.SaveRequests.Should().BeEmpty();
        picker.FolderTitles.Should().BeEmpty();
        File.Exists(output).Should().BeFalse();
        Directory.GetFiles(_dir, "*.png").Should().BeEmpty();
    }

    [FixedAvaloniaFact]
    public async Task Export_PickerCancelled_WritesNothing_AndSuggestsThePageInTheName()
    {
        var picker = new RecordingFilePicker().WillSave(null).WillPickFolder(null);
        var (vm, _) = Create(picker);
        await vm.LoadDocumentHeadlessAsync(TextPdf("report.pdf", "Hello"));

        await vm.PageImageExport.ExportCurrentPageAsync();
        await vm.PageImageExport.ExportPagesAsync();

        picker.LastSaveRequest!.SuggestedFileName.Should().Be("report_page1.png");
        picker.FolderTitles.Should().ContainSingle();
        Directory.GetFiles(_dir, "*.png").Should().BeEmpty("both pickers were cancelled");
    }

    [FixedAvaloniaFact]
    public async Task Export_ExtractForbidden_RefusesAtEveryEntryPoint()
    {
        var picker = new RecordingFilePicker();
        var (vm, toasts) = Create(picker);
        vm.EnforceDocumentRestrictions = true;
        await vm.LoadDocumentHeadlessAsync(ExtractForbiddenPdf());
        var output = Path.Combine(_dir, "forbidden.png");

        await vm.PageImageExport.ExportCurrentPageAsync();
        await vm.PageImageExport.ExportPagesAsync();
        await vm.PageImageExport.ExportCurrentPageToImageAsync(output);
        await vm.PageImageExport.ExportPagesToImagesAsync(_dir);

        picker.SaveRequests.Should().BeEmpty("the refusal comes before the picker");
        picker.FolderTitles.Should().BeEmpty();
        File.Exists(output).Should().BeFalse();
        toasts.Should().HaveCount(4).And.OnlyContain(t => t.Message.Contains("Blocked by document permissions"));
    }

    [FixedAvaloniaFact]
    public async Task Export_SaysWhatWasWritten()
    {
        var (vm, toasts) = Create();
        await vm.LoadDocumentHeadlessAsync(TextPdf("report.pdf", "Hello"));

        await vm.PageImageExport.ExportCurrentPageToImageAsync(Path.Combine(_dir, "one.png"));
        await vm.PageImageExport.ExportPagesToImagesAsync(_dir);

        toasts.Select(t => t.Message).Should().Equal(
            "Exported page 1 to one.png", $"Exported 1 page to {Path.GetFileName(_dir)}");
        File.Exists(Path.Combine(_dir, "report_page001.png")).Should().BeTrue();
    }

    [FixedAvaloniaFact]
    public async Task Export_WriteFailure_IsContained_AndShown()
    {
        var (vm, toasts) = Create();
        await vm.LoadDocumentHeadlessAsync(TextPdf("fails.pdf", "Hello"));
        var notAFolder = TextPdf("not-a-folder.pdf", "x");

        var page = () => vm.PageImageExport.ExportCurrentPageToImageAsync(Path.Combine(notAFolder, "p.png"));
        var pages = () => vm.PageImageExport.ExportPagesToImagesAsync(notAFolder);

        await page.Should().NotThrowAsync("a failed export is shown, not thrown into the menu command");
        await pages.Should().NotThrowAsync();
        toasts.Select(t => t.Message).Should().Equal("Failed to export the page", "Failed to export the pages");
    }

    // ── Text copy ───────────────────────────────────────────────────────────

    [FixedAvaloniaFact]
    public async Task Copy_WithNoSelection_CopiesThePageText_AndPublishesItAsTheSelection()
    {
        var clipboard = new FakeTextClipboard();
        var (vm, _) = Create(clipboard: clipboard);

        await vm.TextCopy.CopyTextAsync();
        clipboard.SetCount.Should().Be(0, "nothing is open");

        await vm.LoadDocumentHeadlessAsync(TextPdf("copy.pdf", "Whole page words"));
        vm.SelectedText = "";
        await vm.TextCopy.CopyTextAsync();

        clipboard.Text.Should().Contain("Whole page words");
        vm.SelectedText.Should().Be(clipboard.Text);
    }

    [FixedAvaloniaFact]
    public async Task Copy_OfABlankPage_PutsNothingOnTheClipboard()
    {
        var clipboard = new FakeTextClipboard();
        var (vm, _) = Create(clipboard: clipboard);
        var blank = Path.Combine(_dir, "blank.pdf");
        using (var doc = Excise.Core.Document.PdfDocument.CreateNew())
        {
            doc.Pages.AddBlank();
            doc.Save(blank);
        }
        await vm.LoadDocumentHeadlessAsync(blank);

        await vm.TextCopy.CopyTextAsync();

        clipboard.SetCount.Should().Be(0);
    }

    [FixedAvaloniaFact]
    public async Task Copy_WhenThePageCannotBeRead_ShowsAnError()
    {
        var clipboard = new FakeTextClipboard();
        var (vm, toasts) = Create(clipboard: clipboard);
        var path = TextPdf("gone.pdf", "Soon deleted");
        await vm.LoadDocumentHeadlessAsync(path);
        File.Delete(path);

        await vm.TextCopy.CopyTextAsync();

        clipboard.SetCount.Should().Be(0);
        toasts.Should().ContainSingle(t => t.Message == "Failed to copy text");
    }

    [FixedAvaloniaFact]
    public async Task Copy_WhenTheClipboardThrows_IsContained()
    {
        var (vm, _) = Create(clipboard: new ThrowingClipboard());
        await vm.LoadDocumentHeadlessAsync(TextPdf("throws.pdf", "Hello"));

        var copy = () => vm.SetSelectedTextAndCopyAsync("Hello");

        await copy.Should().NotThrowAsync();
        vm.SelectedText.Should().Be("Hello");
    }

    [FixedAvaloniaFact]
    public async Task SelectionCopy_ExtractForbidden_KeepsTheSelection_ButNotTheClipboard()
    {
        var clipboard = new FakeTextClipboard();
        var (vm, toasts) = Create(clipboard: clipboard);
        vm.EnforceDocumentRestrictions = true;
        await vm.LoadDocumentHeadlessAsync(ExtractForbiddenPdf());

        await vm.SetSelectedTextAndCopyAsync("Extract-forbidden text");

        vm.SelectedText.Should().Be("Extract-forbidden text");
        clipboard.SetCount.Should().Be(0);
        vm.CopyHistory.Entries.Should().BeEmpty();
        toasts.Should().ContainSingle(t => t.Message.Contains("Blocked by document permissions"));
    }

    [FixedAvaloniaFact]
    public async Task SelectionAcrossTwoPages_CanBeCopied_ButNotMarked()
    {
        var clipboard = new FakeTextClipboard();
        var (vm, _) = Create(clipboard: clipboard);
        await vm.LoadDocumentHeadlessAsync(TextPdf("two.pdf", "Hello"));
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        // The viewer gives no area for a selection that runs over pages (#832).
        await vm.OnTextSelectedAsync(null, [], "end of one\nstart of two");

        vm.CanCopyText.Should().BeTrue();
        raised.Should().Contain(nameof(vm.CanCopyText), "the menu and shortcut follow it");
        vm.HasTextSelection.Should().BeFalse("markup and redaction need one page's area");
        await vm.TextCopy.CopyTextAsync();
        clipboard.Text.Should().Be("end of one\nstart of two");

        await vm.OnTextSelectedAsync(null, [], null);
        vm.CanCopyText.Should().BeFalse("a click off the text clears the selection");
    }

    // ── Links, Help ─────────────────────────────────────────────────────────

    [FixedAvaloniaFact]
    public void HoveredLink_TakesTheStatusBar_EscapedForDisplay_UntilThePointerLeaves()
    {
        var (vm, _) = Create();
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.Links.SetHoveredLinkTarget("https://example.com/\u202Egpj.exe");

        vm.StatusBarText.Should().StartWith("https://example.com/").And.NotContain("\u202E");
        raised.Should().Contain(nameof(MainWindowViewModel.StatusBarText));

        vm.Links.SetHoveredLinkTarget(null);
        vm.StatusBarText.Should().NotStartWith("https://");
    }

    // ── /Redact notice ──────────────────────────────────────────────────────

    [FixedAvaloniaFact]
    public async Task RedactAnnotations_AreCounted_AndTheNoticeFollowsTheCount()
    {
        var (vm, _) = Create();
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        var path = Path.Combine(_dir, "redact-annot.pdf");
        File.WriteAllBytes(path, OnePagePdfWithRedactAnnotations(1));

        await vm.LoadDocumentAsync(path);

        vm.RedactAnnotationCount.Should().Be(1);
        vm.RedactAnnotationNotice.Should().Be(
            "This document contains 1 redaction mark that have not been applied. excise does not apply them for you.");
        raised.Should().Contain(nameof(MainWindowViewModel.RedactAnnotationCount))
            .And.Contain(nameof(MainWindowViewModel.RedactAnnotationNotice));
    }

    /// <summary>A hand-written one-page PDF carrying <paramref name="count"/> /Redact annotations.</summary>
    private static byte[] OnePagePdfWithRedactAnnotations(int count)
    {
        var annots = string.Join(" ", Enumerable.Range(0, count).Select(i => $"{4 + i} 0 R"));
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Annots [{annots}] >>",
        };
        for (var i = 0; i < count; i++)
            objects.Add($"<< /Type /Annot /Subtype /Redact /Rect [{72 + i * 10} 700 {200 + i * 10} 720] >>");

        var pdf = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = pdf.Length;
        pdf.Append($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            pdf.Append($"{offset:D10} 00000 n \n");
        pdf.Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }

    private sealed class ThrowingClipboard : ITextClipboard
    {
        public Task<bool> SetTextAsync(CopiedText text) => throw new InvalidOperationException("clipboard is busy");
        public Task PublishPrimaryTextAsync(Func<string> text) => Task.CompletedTask;
    }
}
