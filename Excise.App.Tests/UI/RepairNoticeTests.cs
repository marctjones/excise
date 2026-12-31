using System.Reactive.Linq;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.App.Tests.Utilities.Fakes;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Redaction;
using Excise.Safety;
using Excise.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// #2276: a document the parser had to repair to open carries
/// <c>PdfDocument.LoadWarnings</c>; the viewer says so in a persistent banner,
/// and an intact document shows none.
/// </summary>
public sealed class RepairNoticeTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(), $"excise-repair-notice-{Guid.NewGuid():N}");

    public RepairNoticeTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); }
        catch { }
    }

    private string IntactPdf()
    {
        var path = Path.Combine(_tempDir, "intact.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(path, "Nothing damaged here");
        return path;
    }

    /// <summary>
    /// An object after the last <c>startxref</c> is a newer revision whose xref was lost
    /// (#2265), so the parser rebuilds the table by scanning and records a warning.
    /// </summary>
    private string RepairedPdf()
    {
        var path = Path.Combine(_tempDir, "repaired.pdf");
        File.WriteAllBytes(path, [
            .. File.ReadAllBytes(IntactPdf()),
            .. Encoding.ASCII.GetBytes("\n90 0 obj\n<< /Unused true >>\nendobj\n"),
        ]);
        return path;
    }

    [FixedAvaloniaFact(Timeout = 30000)]
    public async Task OpeningARepairedDocument_ShowsTheRepair_AndAnIntactOneClearsIt()
    {
        var vm = MainWindowViewModelTestFactory.Create();

        await vm.LoadDocumentAsync(RepairedPdf());

        vm.PdfCoreDocument!.LoadWarnings.Should().NotBeEmpty("precondition: the fixture is repaired on open");
        vm.RepairNotice.IsOpen.Should().BeTrue();
        vm.RepairNotice.Title.Should().Be("Document was repaired to open");
        vm.RepairNotice.Message.Should().Contain(vm.PdfCoreDocument.LoadWarnings[0])
            .And.Contain("a redaction covers only what the repair recovered");

        await vm.LoadDocumentAsync(IntactPdf());

        vm.PdfCoreDocument!.LoadWarnings.Should().BeEmpty("precondition");
        vm.RepairNotice.IsOpen.Should().BeFalse("the banner described the previous document");
        vm.RepairNotice.Message.Should().BeEmpty();
    }

    private sealed class QuietDialogService : IUserDialogService
    {
        public Task ShowMessageAsync(string title, string message) => Task.CompletedTask;
        public Task<bool> ShowConfirmAsync(string title, string message) => Task.FromResult(true);
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ApplyAll_OnARepairedDocument_TheReportNamesTheRepair()
    {
        // Apply All redacts a snapshot re-read from SaveToBytes, which parses as undamaged:
        // the live document's warnings must reach the report through the request.
        var vm = MainWindowViewModelTestFactory.Create(dialogService: new QuietDialogService());
        await vm.LoadDocumentAsync(RepairedPdf());
        vm.RedactionWorkflow.MarkArea(PdfPageRect.FromContentPoints(1, new PdfRectangle(72, 600, 300, 640)), "mark");
        vm.FileState.PendingRedactionsCount = vm.RedactionWorkflow.PendingCount;
        var output = Path.Combine(_tempDir, "redacted.pdf");
        vm.Redaction.SetRedactedSavePathProviderForTests(_ => Task.FromResult<string?>(output));
        var real = new RedactionWorkflowService(
            new RedactionService(NullLogger<RedactionService>.Instance, NullLoggerFactory.Instance),
            NullLogger<RedactionWorkflowService>.Instance);
        RedactedCopyResult? result = null;
        vm.Redaction.SetRedactedCopyRunnerForTests(request => result = real.CreateRedactedCopy(request));

        await vm.ApplyAllRedactionsCommand!.Execute();

        result.Should().NotBeNull("Apply All ran the engine");
        result!.Application.SafetyReport.Warnings.Should().Contain(w =>
            w.StartsWith(RedactedCopySafetyPolicy.SourceRepairedNotePrefix, StringComparison.Ordinal));
    }

    [FixedAvaloniaFact(Timeout = 30000)]
    public async Task ClosingTheDocument_ClearsTheRepairNotice()
    {
        var vm = MainWindowViewModelTestFactory.Create();
        await vm.LoadDocumentAsync(RepairedPdf());
        vm.RepairNotice.IsOpen.Should().BeTrue("precondition");

        await vm.CloseDocumentCommand.Execute();

        vm.RepairNotice.IsOpen.Should().BeFalse();
    }

    private string SuspiciousPdf(bool isDamaged = false)
    {
        var path = Path.Combine(_tempDir, "suspicious.pdf");
        var launch = UnsafeFeatureFixtures.Actions.Single(a => a.Name == "launch-windows-program");
        File.WriteAllBytes(path, [
            .. UnsafeFeatureFixtures.ByItself(launch),
            .. isDamaged ? Encoding.ASCII.GetBytes("\n90 0 obj\n<< /Unused true >>\nendobj\n") : [],
        ]);
        return path;
    }

    [FixedAvaloniaFact(Timeout = 30000)]
    public async Task ASuspiciousDocument_IsNamedInTheBanner_AndAnOrdinaryOneClearsIt()
    {
        var vm = MainWindowViewModelTestFactory.Create();

        await vm.LoadDocumentAsync(SuspiciousPdf());
        await vm.RepairNotice.Scan;

        vm.RepairNotice.IsOpen.Should().BeTrue();
        vm.RepairNotice.Title.Should().Be("Excise blocked harmful content in this file");
        vm.RepairNotice.DetailsLabel.Should().NotBeNull();
        vm.RepairNotice.Message.Should().Contain(UnsafeFeatureFixtures.MissingProgram)
            .And.Contain("another program may not block this").And.NotContain("Not blocked")
            .And.NotContain("A link in it", "the program is named once, though entering a field starts it too");

        await vm.LoadDocumentAsync(IntactPdf());
        await vm.RepairNotice.Scan;

        vm.RepairNotice.IsOpen.Should().BeFalse("nothing was found in this one");
        vm.RepairNotice.DetailsLabel.Should().BeNull();
    }

    [FixedAvaloniaFact(Timeout = 30000)]
    public async Task ASuspiciousDamagedDocument_ShowsBoth()
    {
        var vm = MainWindowViewModelTestFactory.Create();

        await vm.LoadDocumentAsync(SuspiciousPdf(isDamaged: true));
        await vm.RepairNotice.Scan;

        vm.RepairNotice.Title.Should().Be("Excise blocked harmful content in this file");
        vm.RepairNotice.Message.Should().Contain(UnsafeFeatureFixtures.MissingProgram)
            .And.Contain(vm.PdfCoreDocument!.LoadWarnings[0]);
    }

    [FixedAvaloniaFact(Timeout = 30000)]
    public async Task ClosingTheDocument_StopsTheScan()
    {
        var vm = MainWindowViewModelTestFactory.Create();
        await vm.LoadDocumentAsync(SuspiciousPdf());
        var scan = vm.RepairNotice.Scan;

        await vm.CloseDocumentCommand.Execute();
        await scan;

        vm.RepairNotice.IsOpen.Should().BeFalse();
    }

    /// <summary>All words of a dialog, as the user reads them.</summary>
    private static string TextOf(FindingsDialogViewModel dialog) => string.Join("\n",
        [dialog.Heading, dialog.Introduction, .. dialog.Sections.SelectMany(s => s.Lines.Prepend(s.Heading)), dialog.Note]);

    /// <summary>Agrees or not to every question, and keeps the dialogs that were shown.</summary>
    private static List<FindingsDialogViewModel> AnswerDialogs(MainWindowViewModel vm, bool agrees)
    {
        var shown = new List<FindingsDialogViewModel>();
        vm.AnswerDialog<FindingsDialogViewModel>(async dialog =>
        {
            shown.Add(dialog);
            await (agrees ? dialog.ConfirmCommand : dialog.CancelCommand).Execute();
        });
        return shown;
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task SaveCleanedCopy_SaysWhatIsLost_AndWritesACopyWithoutTheHarmfulPart()
    {
        var picker = new RecordingFilePicker();
        var output = Path.Combine(_tempDir, "out.pdf");
        picker.WillSave(output);
        var vm = MainWindowViewModelTestFactory.Create(filePicker: picker);
        var dialogs = AnswerDialogs(vm, agrees: true);
        var path = SuspiciousPdf(isDamaged: true);
        var original = await File.ReadAllBytesAsync(path);
        await vm.LoadDocumentAsync(path);
        await vm.RepairNotice.Scan;

        await vm.RepairNotice.SaveCleanedCopyAsync();

        dialogs.Should().HaveCount(2);
        dialogs[0].ActionText.Should().Be("Save Copy…");
        TextOf(dialogs[0]).Should().Contain("Left out of the copy")
            .And.Contain(UnsafeFeatureFixtures.MissingProgram).And.Contain("may still be harmful").And.NotContain("scripts", "it has none").And.NotContain("signatures").And.NotContain("attachments");
        dialogs[1].IsQuestion.Should().BeFalse();
        TextOf(dialogs[1]).Should().Contain(output).And.Contain("Removed").And.Contain(UnsafeFeatureFixtures.MissingProgram)
            .And.Contain("could read of the damaged file").And.Contain("may still be harmful").And.NotContain("Still in the copy");
        picker.LastSaveRequest!.SuggestedFileName.Should().Be("suspicious_cleaned.pdf");
        Encoding.Latin1.GetString(await File.ReadAllBytesAsync(output)).Should().NotContain(UnsafeFeatureFixtures.MissingProgram);
        (await File.ReadAllBytesAsync(path)).Should().Equal(original);
        vm.FilePath.Should().Be(path);
    }

    [FixedAvaloniaFact(Timeout = 30000)]
    public async Task SaveCleanedCopy_WritesNothing_WhenTheUserDeclines()
    {
        var picker = new RecordingFilePicker();
        var vm = MainWindowViewModelTestFactory.Create(filePicker: picker);
        AnswerDialogs(vm, agrees: false);
        await vm.LoadDocumentAsync(SuspiciousPdf());
        await vm.RepairNotice.Scan;

        await vm.RepairNotice.SaveCleanedCopyAsync();

        picker.LastSaveRequest.Should().BeNull();
    }

    private static readonly SafetyFinding Program = new(SafetyFindingKind.ProgramStartsByItself, "setup.exe");
    private static readonly SafetyFinding Attached = new(SafetyFindingKind.AttachedProgram, "tool.exe");
    private static readonly SafetyFinding Script = new(SafetyFindingKind.AttackScript, "getIcon");

    [Fact]
    public void OnlyWhatExciseNeverDoes_IsCalledBlocked()
    {
        SafetyWords.IsBlocked(Program, hasXfa: false).Should().BeTrue();
        SafetyWords.IsBlocked(Attached, hasXfa: false).Should().BeFalse("the user can save it");
        SafetyWords.IsBlocked(Script, hasXfa: false).Should().BeTrue();
        SafetyWords.IsBlocked(Script, hasXfa: true).Should().BeFalse("scripts of an XFA form run");

        var details = SafetyWords.Details([Program, Attached, new(SafetyFindingKind.Scripts, Count: 2)], hasXfa: false);
        details.Sections.Select(s => s.Heading).Should().Equal("Blocked", "Not blocked", "Also in the file");
        details.Sections[0].Lines.Should().ContainSingle().Which.Should().Contain("setup.exe");
        details.Sections[1].Lines.Should().ContainSingle().Which.Should().Contain("tool.exe");
        details.Note.Should().Contain("Be careful");
    }

    [Fact]
    public void TheQuestion_NamesOnlyTheLossesOfThisFile()
    {
        TextOf(SafetyCopyActions.Question([Program], wasRepaired: false, hasXfa: false, hasSignatures: false))
            .Should().NotContain("The copy also loses").And.NotContain("could read");
        TextOf(SafetyCopyActions.Question([Script, Attached, new(SafetyFindingKind.Attachments)], wasRepaired: false, hasXfa: false, hasSignatures: true))
            .Should().Contain("All scripts").And.Contain("All attachments").And.Contain("certificate signatures");
        TextOf(SafetyCopyActions.Question([Program], wasRepaired: false, hasXfa: true, hasSignatures: false)).Should().Contain("All scripts");
        TextOf(SafetyCopyActions.Question([], wasRepaired: true, hasXfa: true, hasSignatures: false))
            .Should().Contain("could read").And.NotContain("Left out").And.NotContain("All scripts", "they stay in a file that is only damaged");
    }

    [FixedAvaloniaFact(Timeout = 30000)]
    public async Task AnAttachedProgram_IsNotCalledBlocked()
    {
        var pdf = new RawPdf();
        pdf.Set(1, "<< /Type /Catalog /Pages 2 0 R /Names << /EmbeddedFiles << /Names [(a) 10 0 R] >> >> >>");
        pdf.Set(10, "<< /Type /Filespec /F (setup.exe) /EF << /F 12 0 R >> >>");
        pdf.Set(12, RawPdf.Stream("the program", "/Type /EmbeddedFile"));
        var path = Path.Combine(_tempDir, "attached.pdf");
        await File.WriteAllBytesAsync(path, pdf.Build());
        var vm = MainWindowViewModelTestFactory.Create();
        var dialogs = AnswerDialogs(vm, agrees: false);

        await vm.LoadDocumentAsync(path);
        await vm.RepairNotice.Scan;

        vm.RepairNotice.Title.Should().Be("This file may be harmful");
        vm.RepairNotice.Message.Should().Contain("setup.exe").And.Contain("Be careful").And.NotContain("block");

        await vm.RepairNotice.ShowDetailsAsync();

        dialogs.Should().ContainSingle().Which.Sections.Should().Contain(s => s.Heading == "Not blocked" && s.Lines[0].Contains("setup.exe"));
    }

    [FixedAvaloniaFact(Timeout = 30000)]
    public void TheDialog_ListsEachFindingBesideItsBullet_AndKeepsItsButtonsWithALongList()
    {
        var question = SafetyCopyActions.Question(
            [.. Enumerable.Range(1, 60).Select(i => new SafetyFinding(SafetyFindingKind.ProgramStartsByItself, $"a rather long name of a program {i}.exe"))],
            wasRepaired: false, hasXfa: false, hasSignatures: false);
        var window = new FindingsDialog { DataContext = question };
        window.Show();
        try
        {
            window.UpdateLayout();
            window.Bounds.Height.Should().BeLessThanOrEqualTo(600);
            var button = window.FindControl<Button>("FindingsActionButton")!;
            button.TranslatePoint(new Point(0, button.Bounds.Height), window)!.Value.Y.Should().BeLessThanOrEqualTo(window.Bounds.Height);
            var line = window.GetVisualDescendants().OfType<SelectableTextBlock>().First(t => t.Text!.Contains("program 1.exe"));
            line.Bounds.X.Should().BeGreaterThan(4, "a second line starts under the first word, not under the bullet");

            question.ConfirmCommand.Execute().Subscribe();

            window.IsVisible.Should().BeFalse();
            question.Confirmed.Should().BeTrue();
        }
        finally
        {
            window.Close();
        }
    }
}
