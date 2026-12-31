using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.TestSupport;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Xunit;
using Path = System.IO.Path;

namespace Excise.App.Tests.UI;

/// <summary>
/// #1989: what the user sees about the editing state matches what is in memory and on
/// disk. Each test drives the real commands on the real window and reads the status
/// bar's indicators, and every claim about a file is checked against the file.
/// </summary>
[Collection("AvaloniaTests")]
public class EditingStateClarityTests : IDisposable
{
    private const string Secret = "CLARITYSECRET1989";
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "excise-1989", Guid.NewGuid().ToString("N"));

    public EditingStateClarityTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private sealed class Harness : IDisposable
    {
        public required MainWindowViewModel Vm { get; init; }
        public required MainWindow Window { get; init; }
        public List<ToastService.ToastEventArgs> Toasts { get; } = new();
        public void Dispose() => Window.Close();
    }

    private async Task<Harness> OpenAsync(string sourcePath)
    {
        var toasts = new ToastService();
        var vm = MainWindowViewModelTestFactory.Create(toastService: toasts);
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        var harness = new Harness { Vm = vm, Window = window };
        toasts.ToastRequested += (_, e) => harness.Toasts.Add(e);
        await vm.LoadDocumentAsync(sourcePath);
        return harness;
    }

    private string NewSecretPdf(string name)
    {
        var path = Path.Combine(_tempDir, name);
        TestPdfGenerator.CreateSimpleTextPdf(path, Secret);
        return path;
    }

    private static void MarkWholePage(MainWindowViewModel vm) =>
        vm.RedactionWorkflow.MarkArea(PdfPageRect.FromContentPoints(1, new PdfRectangle(0, 0, 612, 792)), Secret);

    private static async Task FlushAsync()
    {
        for (var i = 0; i < 6; i++)
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            await Task.Delay(10);
        }
    }

    private static T Named<T>(MainWindow window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    // ── mark → apply → saved ───────────────────────────────────────────────

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task MarkThenApply_IndicatorMovesFromMarkedToRedactedCopy_AndTheOriginalIsUntouched()
    {
        var source = NewSecretPdf("mark-apply.pdf");
        var output = Path.Combine(_tempDir, "mark-apply_REDACTED.pdf");
        var sourceBytes = File.ReadAllBytes(source);
        using var h = await OpenAsync(source);
        var vm = h.Vm;
        vm.Redaction.SetRedactedSavePathProviderForTests(_ => Task.FromResult<string?>(output));

        vm.IsRedactionMode = true;
        MarkWholePage(vm);
        await FlushAsync();

        // Marked: words, a dashed glyph, the Apply button, and the document is dirty.
        vm.EditingState.RedactionIndicator.Should().Be(RedactionIndicatorState.Marked);
        vm.EditingState.RedactionIndicatorText.Should().Be("1 area marked for redaction, not yet removed");
        vm.FileState.PendingRedactionsCount.Should().Be(1, "a mark made by any path moves the dirty counter");
        vm.HasUnsavedDocumentChanges.Should().BeTrue();
        Named<Border>(h.Window, "RedactionStateIndicator").IsVisible.Should().BeTrue();
        Named<Rectangle>(h.Window, "RedactionStateGlyphPending").IsVisible.Should().BeTrue(
            "the marked state is a dashed outline, the same shape as the mark on the page");
        Named<Rectangle>(h.Window, "RedactionStateGlyphApplied").IsVisible.Should().BeFalse();
        Named<Button>(h.Window, "StatusApplyRedactionsButton").IsVisible.Should().BeTrue();
        var indicator = Named<Border>(h.Window, "RedactionStateIndicator");
        AutomationProperties.GetItemStatus(indicator).Should().Be(vm.EditingState.RedactionIndicatorText);
        AutomationProperties.GetLiveSetting(indicator).Should().Be(AutomationLiveSetting.Assertive,
            "a change of redaction state is announced, not only drawn");

        await vm.ApplyAllRedactionsCommand!.Execute();
        await FlushAsync();

        vm.EditingState.RedactionIndicator.Should().Be(RedactionIndicatorState.RedactedCopySaved);
        vm.EditingState.RedactionIndicatorText.Should().Be(
            "Redacted copy: mark-apply_REDACTED.pdf; original mark-apply.pdf not changed");
        Named<Rectangle>(h.Window, "RedactionStateGlyphApplied").IsVisible.Should().BeTrue();
        Named<Rectangle>(h.Window, "RedactionStateGlyphPending").IsVisible.Should().BeFalse();
        Named<Button>(h.Window, "StatusApplyRedactionsButton").IsVisible.Should().BeFalse();
        vm.HasUnsavedDocumentChanges.Should().BeFalse();

        // The claims are true of the files: the original is byte-identical, the output holds
        // no secret by an independent scan.
        File.ReadAllBytes(source).Should().Equal(sourceBytes, "the original must not be written");
        SavedPdfLeakScanner.FindTerm(File.ReadAllBytes(output), Secret).Should().BeEmpty();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task SaveAsWithMarksPending_KeepsTheMarksPendingAndSaysTheyWereNotRemoved()
    {
        var source = NewSecretPdf("saveas-marks.pdf");
        var copy = Path.Combine(_tempDir, "saveas-marks-copy.pdf");
        using var h = await OpenAsync(source);
        var vm = h.Vm;

        MarkWholePage(vm);
        await vm.SaveFileAsAsync(copy);
        await FlushAsync();

        // The file is NOT redacted, so the app must not look as though it were.
        SavedPdfLeakScanner.FindTerm(File.ReadAllBytes(copy), Secret).Should().NotBeEmpty(
            "precondition: a plain Save As writes the document as it is, marks unapplied");
        vm.RedactionWorkflow.PendingCount.Should().Be(1);
        vm.FileState.PendingRedactionsCount.Should().Be(1,
            "a plain save must not zero the marks: they are still waiting to be applied");
        vm.HasUnsavedDocumentChanges.Should().BeTrue("closing must still ask about the marks");
        vm.WindowTitle.Should().NotBe(vm.DocumentName, "the title keeps its edited mark");
        vm.EditingState.RedactionIndicatorText.Should().Be("1 area marked for redaction, not yet removed");
        h.Toasts.Should().Contain(t => t.Message.Contains("NOT removed"),
            "the save must say the marked areas were not removed from the file");
    }

    // ── save failure ───────────────────────────────────────────────────────

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task FailedSave_KeepsTheEdits_SaysWhatToDo_AndARetryWritesTypedTextOnce()
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        var source = Path.Combine(_tempDir, "fail.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(source, "Body");
        var bad = Path.Combine(_tempDir, "no-such-folder", "out.pdf");
        var good = Path.Combine(_tempDir, "fail-retry.pdf");
        using var h = await OpenAsync(source);
        var vm = h.Vm;

        await vm.ToggleTypewriterModeCommand.Execute();
        vm.Typewriter.OnTypewriterTextCreated(new PdfRectangle(72, 600, 400, 660), 1);
        Dispatcher.UIThread.RunJobs(); // the new box reports its empty text first
        vm.Typewriter.OnTypewriterTextEdited(vm.Typewriter.TypewriterTextOperations.Single().Id, "TYPEDONCE", 1);

        await vm.SaveFileAsAsync(bad);
        await FlushAsync();

        vm.EditingState.IsSaveFailed.Should().BeTrue();
        vm.EditingState.ChangesIndicatorText.Should().Be(
            "Could not save out.pdf: that folder no longer exists. Edits are kept; choose Save As to pick another place.");
        vm.EditingState.SaveFailureDetails.Should().NotBeNullOrEmpty("the exception is behind Details");
        Named<Button>(h.Window, "SaveFailureDetailsButton").IsVisible.Should().BeTrue();
        Named<Button>(h.Window, "SaveFailureSaveAsButton").IsVisible.Should().BeTrue();
        vm.HasUnsavedDocumentChanges.Should().BeTrue("a failed save keeps the edits");
        vm.FileState.CurrentFilePath.Should().Be(source, "the failed target is not the open file");

        await vm.SaveFileAsAsync(good);
        await FlushAsync();

        vm.EditingState.IsSaveFailed.Should().BeFalse("a successful save clears the failure");
        vm.HasUnsavedDocumentChanges.Should().BeFalse();
        var text = MutoolTextExtractor.ExtractPage(good, 1);
        text.Should().NotBeNull();
        Regex.Matches(text!, "TYPEDONCE").Count.Should().Be(1,
            "the failed save drew the text into the page; the retry must not draw it a second time");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task SaveRefusedBecauseTypedTextOverflows_SaysWhyAndKeepsTheEditPending()
    {
        var source = Path.Combine(_tempDir, "overflow.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(source, "Body");
        using var h = await OpenAsync(source);
        var vm = h.Vm;

        await vm.ToggleTypewriterModeCommand.Execute();
        vm.Typewriter.OnTypewriterTextCreated(new PdfRectangle(72, 600, 110, 615), 1);
        vm.Typewriter.OnTypewriterTextEdited(vm.Typewriter.TypewriterTextOperations.Single().Id,
            string.Join(' ', Enumerable.Repeat("overflowing", 40)), 1);

        await vm.SaveFileAsAsync(Path.Combine(_tempDir, "overflow-out.pdf"));
        await FlushAsync();

        vm.EditingState.IsSaveFailed.Should().BeTrue();
        vm.EditingState.ChangesIndicatorText.Should().Contain("does not fit its box")
            .And.EndWith("Nothing was written and edits are kept.");
        vm.Typewriter.TypewriterTextOperations.Single().IsPending.Should().BeTrue("the #1978 preflight changes nothing");
        File.Exists(Path.Combine(_tempDir, "overflow-out.pdf")).Should().BeFalse();
    }

    // ── Save As output ─────────────────────────────────────────────────────

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task SaveAs_NamesTheOutputAndSaysTheOriginalWasNotChanged()
    {
        var source = Path.Combine(_tempDir, "orig.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(source, "Body");
        var sourceBytes = File.ReadAllBytes(source);
        using var h = await OpenAsync(source);
        var vm = h.Vm;

        await vm.AnnotationGestures.AddStickyNoteAnnotationAsync("Unsaved note");
        vm.EditingState.ChangesIndicatorText.Should().Be("1 unsaved change");
        vm.EditingState.IsChangesUnsaved.Should().BeTrue();

        var copy = Path.Combine(_tempDir, "orig-annotated.pdf");
        await vm.SaveFileAsAsync(copy);
        await FlushAsync();

        vm.EditingState.ChangesIndicator.Should().Be(ChangesIndicatorState.SavedCopy);
        vm.EditingState.ChangesIndicatorText.Should().Be("Saved copy: orig-annotated.pdf; original orig.pdf not changed");
        File.ReadAllBytes(source).Should().Equal(sourceBytes);
        vm.EditingState.RedactionIndicator.Should().Be(RedactionIndicatorState.None,
            "a Save As is never presented as a redaction, whatever the file is called");
    }

    // ── Undo / Redo labels ─────────────────────────────────────────────────

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task UndoRedoLabels_NameTheOperation_ThroughAnUndoRedoCycle()
    {
        var source = Path.Combine(_tempDir, "undo.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(source, "Body");
        using var h = await OpenAsync(source);
        var vm = h.Vm;

        vm.History.UndoLabel.Should().Be("Undo");
        vm.History.RedoLabel.Should().Be("Redo");

        await vm.PageOrganization.RotatePageLeftCommand.Execute();
        vm.History.UndoLabel.Should().Be("Undo Rotate page left");
        vm.History.UndoMenuHeader.Should().Be("_Undo Rotate page left");

        await vm.History.UndoCommand.Execute();
        vm.History.UndoLabel.Should().Be("Undo");
        vm.History.RedoLabel.Should().Be("Redo Rotate page left");

        await vm.History.RedoCommand.Execute();
        vm.History.UndoLabel.Should().Be("Undo Rotate page left");
        vm.History.RedoLabel.Should().Be("Redo");

        // #1979: a typewriter undo rebuilds its editor; after the UI settles Redo still
        // names the edit and still works.
        await vm.ToggleTypewriterModeCommand.Execute();
        vm.Typewriter.OnTypewriterTextCreated(new PdfRectangle(72, 600, 400, 660), 1);
        vm.Typewriter.OnTypewriterTextEdited(vm.Typewriter.TypewriterTextOperations.Single().Id, "Label me", 1);
        vm.History.UndoLabel.Should().Be("Undo Edit text");
        await vm.History.UndoCommand.Execute();
        await FlushAsync();
        vm.History.RedoLabel.Should().Be("Redo Edit text");
        await vm.History.RedoCommand.Execute();
        vm.Typewriter.TypewriterTextOperations.Single().Text.Should().Be("Label me");
    }

    // ── switching tools ────────────────────────────────────────────────────

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task SwitchingTools_NeverAppliesOrDiscardsPendingEdits()
    {
        var source = NewSecretPdf("switch.pdf");
        using var h = await OpenAsync(source);
        var vm = h.Vm;

        vm.IsRedactionMode = true;
        MarkWholePage(vm);
        await vm.ToggleTypewriterModeCommand.Execute();
        vm.Typewriter.OnTypewriterTextCreated(new PdfRectangle(72, 600, 400, 660), 1);
        vm.Typewriter.OnTypewriterTextEdited(vm.Typewriter.TypewriterTextOperations.Single().Id, "Pending text", 1);
        await vm.AnnotationGestures.AddStickyNoteAnnotationAsync("Unsaved note");
        var annotationsBefore = vm.FileState.AnnotationEditsCount;

        foreach (var step in new Action[]
                 {
                     () => vm.IsRedactionMode = true,
                     () => vm.IsTextSelectionMode = true,
                     () => vm.IsFormAuthoringMode = true,
                     () => vm.IsTypewriterMode = true,
                     () => vm.IsTypewriterMode = false,
                 })
        {
            step();
            await FlushAsync();
            vm.RedactionWorkflow.PendingCount.Should().Be(1, $"after switching to {vm.ActiveTool} the mark is still pending");
            vm.EditingState.RedactionIndicatorText.Should().Be("1 area marked for redaction, not yet removed",
                $"the indicator still says so in {vm.ActiveTool}");
            vm.Typewriter.TypewriterTextOperations.Should().ContainSingle(o => o.IsPending && o.Text == "Pending text");
            vm.FileState.AnnotationEditsCount.Should().Be(annotationsBefore);
            vm.PdfCoreDocument!.GetPage(1).Text.Should().Contain(Secret,
                "switching tools must never apply a redaction");
        }

        vm.EditingState.ChangesIndicatorText.Should().Be("2 unsaved changes");
        vm.CurrentModeText.Should().NotContain("Redact");
    }

    [FixedAvaloniaFact(Timeout = 30000)]
    public async Task ModeWord_NamesTheActiveTool_AndIsAnnounced()
    {
        var source = Path.Combine(_tempDir, "mode.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(source, "Body");
        using var h = await OpenAsync(source);
        var vm = h.Vm;
        var mode = Named<TextBlock>(h.Window, "CurrentModeStatusText");
        AutomationProperties.GetLiveSetting(mode).Should().Be(AutomationLiveSetting.Polite);

        vm.IsRedactionMode = true;
        vm.CurrentModeText.Should().Be("Redaction Mode");
        vm.IsTypewriterMode = true;
        vm.CurrentModeText.Should().Be("✎ Add Text Mode");
        vm.IsFormAuthoringMode = true;
        vm.CurrentModeText.Should().StartWith("Form Mode");
        await FlushAsync();
        AutomationProperties.GetItemStatus(mode).Should().Be(vm.CurrentModeText);
    }

    // ── closing with unsaved work ──────────────────────────────────────────

    [FixedAvaloniaFact(Timeout = 30000)]
    public async Task ClosingWithOnlyMarksPending_AsksFirst_AndCancelKeepsThem()
    {
        var source = NewSecretPdf("close.pdf");
        using var h = await OpenAsync(source);
        var vm = h.Vm;
        MarkWholePage(vm);
        var asked = 0;
        vm.UnsavedChangesAnswer = () => { asked++; return UnsavedChangesDecision.Cancel; };

        (await vm.ConfirmDiscardUnsavedChangesAsync("close this document")).Should().BeFalse();

        asked.Should().Be(1, "marks alone are unsaved work");
        vm.RedactionWorkflow.PendingCount.Should().Be(1);
        vm.EditingState.RedactionIndicator.Should().Be(RedactionIndicatorState.Marked);
    }
}
