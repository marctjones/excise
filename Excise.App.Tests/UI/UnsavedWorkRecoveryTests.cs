using System.Diagnostics;
using System.Reactive.Linq;
using System.Text;
using Avalonia.Controls;
using Avalonia.VisualTree;
using AwesomeAssertions;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Services.Recovery;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Workspace;
using Excise.Authoring.Editing;
using Excise.Core.Document;
using Excise.Forms;
using Excise.Objects.Encryption;
using Excise.Objects.Primitives;
using Excise.Redaction.Matching;
using Excise.Redaction;
using Excise.TestSupport;
using Excise.App.Tests.Unit;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>#2664: unsaved work is kept on disk while a document is edited, and put back after a crash.</summary>
[Collection("AvaloniaTests")]
public sealed class UnsavedWorkRecoveryTests : IDisposable
{
    private const string KilledRunVariable = "EXCISE_TEST_RECOVERY_KILLED_RUN";
    private const string Typed = "TYPED2664";
    private static readonly PdfRectangle Box = new(72, 300, 400, 360);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"excise-recovery-{Guid.NewGuid():N}");
    private readonly RecoveryStore _store = new(NullLogger<RecoveryStore>.Instance);
    private readonly UnsavedWorkList _list;
    private readonly PasswordDialog _dialog = new();

    private string Source => Path.Combine(_dir, "source.pdf");

    public UnsavedWorkRecoveryTests()
    {
        Directory.CreateDirectory(_dir);
        ClearCopies();
        _list = new UnsavedWorkList(_store, NullLogger<UnsavedWorkList>.Instance);
    }

    public void Dispose()
    {
        _store.Dispose();
        ClearCopies();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static void ClearCopies()
    {
        if (Directory.Exists(AppPaths.RecoveryDir))
            Directory.Delete(AppPaths.RecoveryDir, recursive: true);
    }

    private sealed class PasswordDialog : IUserDialogService
    {
        public Queue<string?> Passwords { get; } = new();
        public List<string> Prompts { get; } = [];
        public List<string> Messages { get; } = [];

        public Task ShowMessageAsync(string title, string message)
        {
            Messages.Add(message);
            return Task.CompletedTask;
        }

        public Task<string?> PromptPasswordAsync(string title, string message)
        {
            Prompts.Add(message);
            return Task.FromResult(Passwords.Count > 0 ? Passwords.Dequeue() : null);
        }

        public Task<bool> ShowConfirmAsync(string title, string message) => Task.FromResult(true);
    }

    private MainWindowViewModel NewViewModel() => MainWindowViewModelTestFactory.Create(
        thumbnailPrewarmEnabled: false, dialogService: _dialog, unsavedWork: _list);

    private async Task<MainWindowViewModel> OpenAsync()
    {
        if (!File.Exists(Source))
        {
            using var document = PdfDocument.Open(File.ReadAllBytes(
                TestPdfGenerator.CreateMultiPagePdf(Path.Combine(_dir, "pages.pdf"), pageCount: 3)));
            document.AddTextField(1, new PdfRectangle(72, 600, 300, 624), "name", defaultValue: "Original");
            document.Save(Source);
        }
        var vm = NewViewModel();
        await vm.LoadDocumentAsync(Source);
        vm.IsDocumentLoaded.Should().BeTrue();
        return vm;
    }

    /// <summary>Let the time pass after which the copy is written.</summary>
    private static async Task KeepAsync(MainWindowViewModel vm)
    {
        var recovery = vm.RecoveryActions.Recovery!;
        recovery.Now = () => DateTime.UtcNow.AddMinutes(1);
        recovery.Tick();
        await recovery.Writing;
        recovery.Now = () => DateTime.UtcNow;
    }

    /// <summary>What a crash now would leave: the copy, under the name of a process that is gone.</summary>
    private async Task<UnsavedWorkItem> CrashAsync(MainWindowViewModel vm)
    {
        await KeepAsync(vm);
        File.Copy(vm.RecoveryActions.Recovery!.CopyPath!, Path.Combine(AppPaths.RecoveryDir, $"{Guid.NewGuid():N}-1.recovery"));
        await _list.ReadAsync();
        return _list.Items.Should().ContainSingle().Subject;
    }

    private async Task<MainWindowViewModel> RecoverAsync(UnsavedWorkItem item)
    {
        item.Problem.Should().BeNull();
        var vm = NewViewModel();
        await vm.RecoveryActions.RecoverHereAsync(item.Work);
        return vm;
    }

    private static void TypeInBox(MainWindowViewModel vm, string text)
    {
        vm.Typewriter.OnTypewriterTextCreated(Box, 1);
        vm.Typewriter.OnTypewriterTextEdited(vm.Typewriter.TypewriterTextOperations.Single(o => !o.HasText).Id, text, 1);
    }

    private static PdfField NameField(MainWindowViewModel vm) =>
        vm.PdfCoreDocument!.GetPage(1).GetFormFields().Single();

    private static async Task EditAsync(MainWindowViewModel vm, string edit)
    {
        switch (edit)
        {
            case "rotate": await vm.PageOrganization.RotatePageRightCommand.Execute(); break;
            case "note": await vm.AnnotationGestures.AddStickyNoteAnnotationAsync(Typed); break;
            case "text box": TypeInBox(vm, Typed); break;
            case "move page": await vm.PageOrganization.MovePageAsync(0, 2); break;
            case "remove page":
                vm.ContextMenuPageNumber = 2;
                await vm.PageOrganization.RemovePagesCommand.Execute();
                break;
            case "field":
                var field = NameField(vm);
                var before = field.Value;
                field.Fill(Typed);
                vm.FormFields.OnFormFieldEdited(field, field.Value, before);
                break;
            case "insert pages":
                var other = TestPdfGenerator.CreateSimpleTextPdf(Path.Combine(Path.GetDirectoryName(vm.CurrentFilePath)!, "other.pdf"), "INSERTED");
                await vm.PageOrganization.InsertPagesFromFilesAsync([other], 1);
                break;
            case "blank page": await vm.PageOrganization.InsertBlankPageAfterCommand.Execute(); break;
            case "new field": vm.FormFields.OnFormFieldRectDrawn(new PdfRectangle(72, 500, 300, 524), 1); break;
            case "highlight":
                vm.TextSelection.PageArea = PdfPageRect.ViewerDips(1, 120, 120, 180, 30, MainWindowViewModel.DefaultViewerRenderDpi);
                vm.TextSelection.Text = "Selected";
                await vm.Annotations.AddHighlightAnnotationFromSelectionAsync();
                break;
            case "bates": vm.Bates.ApplyBatesNumbering(new BatesOptions { Prefix = "BATES-", NumberOfDigits = 6 }); break;
            case "several":
                foreach (var one in new[] { "field", "note", "rotate", "remove page", "text box" })
                    await EditAsync(vm, one);
                break;
            default: throw new ArgumentOutOfRangeException(nameof(edit), edit, null);
        }
    }

    private static string[] Objects(string path)
    {
        using var document = PdfDocument.Open(File.ReadAllBytes(path));
        return document.GetAllObjects()
            .Where(o => o.Object is not PdfStream stream || stream.GetDirectNameOrNull("Type") is not ("ObjStm" or "XRef"))
            .OrderBy(o => o.ObjectNumber)
            .Select(o => ChangedObject.From(o.ObjectNumber, o.Generation, o.Object))
            .Select(o => $"{o.Number} {o.Generation} {o.Text} {(o.StreamData == null ? "" : Convert.ToHexString(o.StreamData))}")
            .ToArray();
    }

    [FixedAvaloniaTheory(Timeout = 60000)]
    [InlineData("rotate")]
    [InlineData("note")]
    [InlineData("text box")]
    [InlineData("move page")]
    [InlineData("remove page")]
    [InlineData("field")]
    [InlineData("insert pages")]
    [InlineData("blank page")]
    [InlineData("new field")]
    [InlineData("highlight")]
    [InlineData("bates")]
    [InlineData("several")]
    public async Task RecoveredAndSaved_IsTheFileTheSaveWouldHaveWritten(string edit)
    {
        var vm = await OpenAsync();
        await EditAsync(vm, edit);
        var item = await CrashAsync(vm);
        var normal = Path.Combine(_dir, "normal.pdf");
        await vm.SaveFileAsAsync(normal);

        var recovered = await RecoverAsync(item);

        recovered.HasUnsavedDocumentChanges.Should().BeTrue();
        recovered.History.CanUndo.Should().BeFalse("undo does not survive");
        _list.Items.Should().BeEmpty();
        var output = Path.Combine(_dir, "recovered.pdf");
        await recovered.SaveFileAsAsync(output);
        recovered.HasUnsavedDocumentChanges.Should().BeFalse();
        Objects(output).Should().Equal(Objects(normal));
        Objects(output).Should().NotEqual(Objects(Source), "the control: the edit is in the file");
        Directory.GetFiles(AppPaths.RecoveryDir, "*.recovery").Should().BeEmpty("nothing is unsaved any more");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task MarksAndTextStillBeingTyped_ComeBack()
    {
        var vm = await OpenAsync();
        var area = PdfPageRect.FromContentPoints(2, new PdfRectangle(40, 675, 500, 750));
        vm.RedactionWorkflow.MarkArea(area, "PREVIEW2664");
        vm.StickyNotes.RestoreUnwrittenNote(1, new PdfRectangle(20, 700, 40, 720), new PdfRectangle(50, 600, 250, 720), "NOTE2664", isNew: true);
        vm.Annotations.OpenFreeTextEditor(1, Box, "FREE2664");
        vm.ReadUncommittedFormFieldText = () => [(NameField(vm), "FIELD2664")];

        var recovered = await RecoverAsync(await CrashAsync(vm));

        var mark = recovered.RedactionWorkflow.PendingRedactions.Should().ContainSingle().Subject;
        mark.PageArea.Should().Be(area);
        mark.PreviewText.Should().Be("PREVIEW2664");
        mark.PageIdentity.Should().NotBeNull();
        recovered.FileState.PendingRedactionsCount.Should().Be(1);
        recovered.StickyNotes.StickyNotePopup!.Text.Should().Be("NOTE2664");
        recovered.StickyNotes.StickyNotePopup.IsNew.Should().BeTrue();
        recovered.Annotations.FreeTextEditor!.Text.Should().Be("FREE2664");
        NameField(recovered).Value.Should().Be("FIELD2664");
        recovered.HasUnsavedDocumentChanges.Should().BeTrue();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task AnOpenNoteThatWasOnlyResized_KeepsItsNewSize()
    {
        var vm = await OpenAsync();
        await vm.AnnotationGestures.AddStickyNoteAnnotationAsync(Typed);
        var note = vm.PdfCoreDocument!.GetPage(1).GetAnnotations().Single(a => a.Contents == Typed);
        var size = new PdfRectangle(100, 200, 400, 500);
        vm.StickyNotes.RestoreUnwrittenNote(1, note.Rect, size, Typed, isNew: false, isResized: true);

        var recovered = await RecoverAsync(await CrashAsync(vm));

        await recovered.StickyNotes.CommitOpenStickyNotePopupAsync();
        recovered.PdfCoreDocument!.GetPage(1).GetAnnotations().Single(a => a.Contents == Typed).PopupRect.Should().Be(size);
    }

    /// <summary>A mark that came back must remove what the mark it came from would have: compared as marks, then applied.</summary>
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task SearchMarksAndAreasDrawnOnThePage_ComeBackTheSame_AndRemoveTheText()
    {
        TestPdfGenerator.CreateTextOnlyPdf(Source, ["ALPHA2664 stays", "SECRET2664 goes", "OMEGA2664 stays"]);
        using (var document = PdfDocument.Open(File.ReadAllBytes(Source)))
        {
            document.Pages[0].Rotation = 90; // drawn areas are in the turned page's own space
            document.Pages.AddBlank();
            document.Save(Source);
        }
        var vm = await OpenAsync();
        var term = new SearchTerm("SECRET2664", CaseSensitive: true, WholeWord: true, WordForms: true);
        vm.RedactionWorkflow.MarkMatches(term, vm.PdfCoreDocument!.FindTextMatches(term.Text, term.Options(RedactionOptions.Default)).Matches)
            .Should().Be(1);
        var word = vm.PdfCoreDocument!.FindTextMatches("OMEGA2664", RedactionOptions.Default).Matches.Single().Boxes[0];
        vm.RedactionWorkflow.MarkArea(PdfCoordinateMapper.ToViewerDips(
            vm.PdfCoreDocument!.GetPage(1), PdfPageRect.FromContentPoints(1, word), MainWindowViewModel.DefaultViewerRenderDpi), "OMEGA2664");
        await vm.PageOrganization.MovePageAsync(0, 1);

        var recovered = await RecoverAsync(await CrashAsync(vm));

        var before = vm.RedactionWorkflow.PendingRedactions;
        var after = recovered.RedactionWorkflow.PendingRedactions;
        after.Should().HaveCount(2);
        after.Select(m => (m.PageNumber, m.PageArea, m.PreviewText, m.FromTextSelection, m.MarkedTime))
            .Should().Equal(before.Select(m => (m.PageNumber, m.PageArea, m.PreviewText, m.FromTextSelection, m.MarkedTime)));
        after[0].PageNumber.Should().Be(2, "the page moved");
        after[0].Match!.Term.Should().Be(term);
        after[0].Match!.Boxes.Should().Equal(before[0].Match!.Boxes);
        (after[0].Match!.Place, after[0].Match!.Context).Should().Be((before[0].Match!.Place, before[0].Match!.Context));

        var service = new RedactionWorkflowService(
            new RedactionService(NullLogger<RedactionService>.Instance, NullLoggerFactory.Instance),
            NullLogger<RedactionWorkflowService>.Instance);
        var document2 = recovered.PdfCoreDocument!;
        service.ApplyToDocument(RedactionApplicationRequest.Capture(document2, after, [], RedactionOptions.Default));
        var output = Path.Combine(_dir, "redacted.pdf");
        document2.Save(output);
        var saved = File.ReadAllBytes(output);
        SavedPdfLeakScanner.FindTerm(File.ReadAllBytes(Source), "SECRET2664").Should().NotBeEmpty("the control");
        SavedPdfLeakScanner.FindTerm(saved, "SECRET2664").Should().BeEmpty();
        SavedPdfLeakScanner.FindTerm(saved, "OMEGA2664").Should().BeEmpty();
        SavedPdfLeakScanner.FindTerm(saved, "ALPHA2664").Should().NotBeEmpty();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task AnImageWithANote_ComesBackAsADocumentOfItsOwn()
    {
        var image = Path.Combine(_dir, "scan.tif");
        File.Copy(TiffSamples.Fixture("three-pages.tif"), image);
        var vm = NewViewModel();
        await vm.LoadDocumentAsync(image);
        await vm.AnnotationGestures.AddStickyNoteAnnotationAsync(Typed);
        var item = await CrashAsync(vm);
        item.Name.Should().Be("scan.tif");
        vm.Dispose(); // deletes the converted copy, as a restart of the computer may

        var recovered = await RecoverAsync(item);

        recovered.DocumentName.Should().Be("scan.pdf");
        recovered.FileState.IsTemporaryCopy.Should().BeTrue("Save must ask where");
        recovered.TotalPages.Should().Be(3);
        recovered.PdfCoreDocument!.GetPage(1).GetAnnotations().Should().Contain(a => a.Contents == Typed);
        recovered.HasUnsavedDocumentChanges.Should().BeTrue();

        // Its copy must survive a second crash: it is a temporary file itself now.
        var again = await RecoverAsync(await CrashAsync(recovered));
        again.TotalPages.Should().Be(3);
        again.PdfCoreDocument!.GetPage(1).GetAnnotations().Should().Contain(a => a.Contents == Typed);
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task AFillOfADynamicXfaForm_ComesBack()
    {
        var form = TestRepoLayout.FindFile("test-pdfs", "xfa-real", "ohio-expense-report.pdf");
        Assert.SkipWhen(form == null || !File.Exists(form), "xfa-real corpus (scripts/download-xfa-real-corpus.sh)");
        File.Copy(form!, Source);
        var vm = await OpenAsync();
        vm.XfaNotice.IsXfaFormLaidOut.Should().BeTrue();
        static PdfField Fees(MainWindowViewModel shown) => Enumerable.Range(1, shown.TotalPages)
            .SelectMany(p => FormFieldActions.OverlayFields(shown.PdfCoreDocument!.GetPage(p)))
            .First(f => f.FullName.EndsWith("Filing_Fees_Primary[0]", StringComparison.Ordinal));
        var field = Fees(vm);
        var empty = field.Value;
        field.SetValue("12.5");
        vm.FormFields.OnFormFieldEdited(field, "12.5", empty);
        await vm.FormFields.XfaRefresh;
        var item = await CrashAsync(vm);

        var recovered = await RecoverAsync(item);

        recovered.HasUnsavedDocumentChanges.Should().BeTrue();
        var output = Path.Combine(_dir, "filled.pdf");
        await recovered.SaveFileAsAsync(output);
        var reopened = NewViewModel();
        await reopened.LoadDocumentAsync(output);
        Fees(reopened).Value.Should().Be("12.5");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task TextInAFieldOnly_IsUnsavedWork()
    {
        var vm = await OpenAsync();
        vm.HasUnsavedDocumentChanges.Should().BeFalse();
        vm.ReadUncommittedFormFieldText = () => [(NameField(vm), Typed)];
        vm.RecoveryActions.NoteTyping();
        await KeepAsync(vm);
        File.Exists(vm.RecoveryActions.Recovery!.CopyPath).Should().BeTrue();

        vm.ReadUncommittedFormFieldText = () => [];
        vm.RecoveryActions.NoteTyping();
        await KeepAsync(vm);
        vm.RecoveryActions.Recovery.CopyPath.Should().BeNull("the text was taken out again");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ACopyOfADocumentWithAPassword_ShowsNothingOfIt_AndOpensWithThePassword()
    {
        async Task<UnsavedWorkItem> CrashWithWorkAsync()
        {
            var vm = await OpenAsync();
            TypeInBox(vm, Typed);
            await vm.AnnotationGestures.AddStickyNoteAnnotationAsync("NOTE2664");
            vm.RedactionWorkflow.MarkArea(
                PdfPageRect.FromContentPoints(1, new PdfRectangle(40, 675, 500, 750)), "PREVIEW2664");
            var left = await CrashAsync(vm);
            vm.RecoveryActions.Recovery!.Discard();
            return left;
        }

        string[] secrets = [Typed, "NOTE2664", "PREVIEW2664", "letmein"];
        var open = await CrashWithWorkAsync();
        var readable = Encoding.Latin1.GetString(File.ReadAllBytes(open.Work.CopyPath));
        secrets[..3].Should().OnlyContain(s => readable.Contains(s), "the control: without a password they can be read");
        _list.Delete(open.Work).Should().BeTrue();

        using (var document = PdfDocument.Open(File.ReadAllBytes(Source)))
            document.Save(Source, new PdfEncryptionOptions { UserPassword = "letmein", OwnerPassword = "owner" });
        _dialog.Passwords.Enqueue("letmein");
        var item = await CrashWithWorkAsync();

        item.Work.Header.IsEncrypted.Should().BeTrue();
        var bytes = File.ReadAllBytes(item.Work.CopyPath);
        foreach (var encoding in new[] { Encoding.Latin1, Encoding.Unicode, Encoding.BigEndianUnicode })
            secrets.Should().NotContain(s => encoding.GetString(bytes).Contains(s) || encoding.GetString(bytes, 1, bytes.Length - 1).Contains(s));

        _dialog.Prompts.Clear();
        _dialog.Passwords.Enqueue("wrong");
        _dialog.Passwords.Enqueue(null);
        var refused = NewViewModel();
        await refused.RecoveryActions.RecoverHereAsync(item.Work);
        refused.IsDocumentLoaded.Should().BeFalse();
        _dialog.Prompts.Should().HaveCount(2);
        item = _list.Items.Should().ContainSingle("a cancelled recovery keeps the work").Subject;

        _dialog.Passwords.Enqueue("letmein");
        var recovered = await RecoverAsync(item);
        _dialog.Prompts.Should().HaveCount(3, "the password is asked for once");
        recovered.Typewriter.TypewriterTextOperations.Single().Text.Should().Be(Typed);
        recovered.RedactionWorkflow.PendingCount.Should().Be(1);
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task AfterUndoingPastASave_TheWholeOlderDocumentIsKept()
    {
        var vm = await OpenAsync();
        await vm.PageOrganization.RotatePageRightCommand.Execute();
        await vm.SaveFileAsAsync(Path.Combine(_dir, "saved.pdf"));
        await vm.History.UndoCommand.Execute();
        var item = await CrashAsync(vm);
        item.Work.Header.IsWholeDocument.Should().BeTrue();

        var recovered = await RecoverAsync(item);

        recovered.PdfCoreDocument!.GetPage(1).Rotation.Should().Be(0);
        recovered.HasUnsavedDocumentChanges.Should().BeTrue();
        recovered.FileState.IsTemporaryCopy.Should().BeTrue("Save must ask where");
        recovered.DocumentName.Should().Be("saved.pdf");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task TheCopyGoes_AsSoonAsNothingIsUnsaved()
    {
        async Task<(MainWindowViewModel Vm, string Copy)> EditedAsync()
        {
            var vm = await OpenAsync();
            await vm.PageOrganization.RotatePageRightCommand.Execute();
            await KeepAsync(vm);
            var copy = vm.RecoveryActions.Recovery!.CopyPath!;
            File.Exists(copy).Should().BeTrue();
            return (vm, copy);
        }

        var saved = await EditedAsync();
        await saved.Vm.SaveFileAsAsync(Path.Combine(_dir, "out.pdf"));
        File.Exists(saved.Copy).Should().BeFalse("saved");

        var undone = await EditedAsync();
        await undone.Vm.History.UndoCommand.Execute();
        File.Exists(undone.Copy).Should().BeFalse("undone");

        var replaced = await EditedAsync();
        await replaced.Vm.LoadDocumentAsync(Path.Combine(_dir, "out.pdf"));
        File.Exists(replaced.Copy).Should().BeFalse("another document took its place");

        var off = await EditedAsync();
        off.Vm.RecoveryActions.KeepUnsavedWork = false;
        File.Exists(off.Copy).Should().BeFalse("turned off");
        await off.Vm.PageOrganization.RotatePageRightCommand.Execute();
        await KeepAsync(off.Vm);
        Directory.GetFiles(AppPaths.RecoveryDir, "*.recovery").Should().BeEmpty("still off");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ACopyIsWritten_ThreeSecondsAfterTheLastEdit_OrEveryThirty()
    {
        var vm = await OpenAsync();
        var recovery = vm.RecoveryActions.Recovery!;
        var now = DateTime.UtcNow;
        recovery.Now = () => now;
        await vm.PageOrganization.RotatePageRightCommand.Execute();
        now += TimeSpan.FromSeconds(2);
        recovery.Tick();
        recovery.CopyPath.Should().BeNull("the edit may go on");

        for (var i = 0; i < 13; i++)
        {
            now += TimeSpan.FromSeconds(2);
            vm.RecoveryActions.NoteTyping();
            recovery.Tick();
            recovery.CopyPath.Should().BeNull();
        }
        now += TimeSpan.FromSeconds(2);
        vm.RecoveryActions.NoteTyping();
        recovery.Tick();
        await recovery.Writing;
        File.Exists(recovery.CopyPath).Should().BeTrue("30 seconds of typing without a pause");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task WhenTheOriginalChanged_TheWorkStaysAndSaysWhy()
    {
        var vm = await OpenAsync();
        await vm.PageOrganization.RotatePageRightCommand.Execute();
        var item = await CrashAsync(vm);
        var written = File.GetLastWriteTimeUtc(Source);
        File.SetLastWriteTimeUtc(Source, written.AddTicks(-1));
        await _list.ReadAsync();
        _list.Items.Single().Problem.Should().BeNull("a backup tool can round a file's time");
        File.SetLastWriteTimeUtc(Source, written.AddSeconds(1));
        await _list.ReadAsync();
        _list.Items.Single().Problem.Should().Contain("changed", "its length alone does not show it is the same file");
        File.SetLastWriteTimeUtc(Source, written);

        File.AppendAllText(Source, "\n");
        await _list.ReadAsync();
        _list.Items.Single().Problem.Should().Contain("changed");
        _list.Items.Single().CanRecover.Should().BeFalse();

        var other = NewViewModel();
        await other.RecoveryActions.RecoverHereAsync(item.Work);
        other.IsDocumentLoaded.Should().BeFalse();
        File.Exists(item.Work.CopyPath).Should().BeTrue();

        File.Delete(Source);
        await _list.ReadAsync();
        _list.Items.Single().Problem.Should().Contain("gone");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ADamagedCopy_IsRefusedAndKept()
    {
        var vm = await OpenAsync();
        await vm.PageOrganization.RotatePageRightCommand.Execute();
        var item = await CrashAsync(vm);
        var bytes = File.ReadAllBytes(item.Work.CopyPath);
        File.WriteAllBytes(item.Work.CopyPath, bytes[..^10]);

        var other = NewViewModel();
        await other.RecoveryActions.RecoverHereAsync(item.Work);

        other.IsDocumentLoaded.Should().BeFalse();
        _list.Items.Should().ContainSingle();
        File.Exists(item.Work.CopyPath).Should().BeTrue();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task OnlyWorkOfAnExciseThatIsGone_IsOffered_AndOldWorkIsDeleted()
    {
        var vm = await OpenAsync();
        await vm.PageOrganization.RotatePageRightCommand.Execute();
        await KeepAsync(vm);
        var copy = vm.RecoveryActions.Recovery!.CopyPath!;
        using var other = new RecoveryStore(NullLogger<RecoveryStore>.Instance);
        other.FindLeftBehind(DateTime.UtcNow).Should().BeEmpty("the Excise it belongs to is running");

        var unfinished = Path.Combine(AppPaths.RecoveryDir, $".{Guid.NewGuid():N}-1.recovery.{Guid.NewGuid():N}.tmp");
        File.WriteAllText(unfinished, "half");
        _store.Dispose(); // the system lets go of the lock when the process ends
        other.FindLeftBehind(DateTime.UtcNow).Should().ContainSingle().Which.CopyPath.Should().Be(copy);
        File.Exists(unfinished).Should().BeFalse();

        other.FindLeftBehind(DateTime.UtcNow.AddDays(13)).Should().ContainSingle();
        other.FindLeftBehind(DateTime.UtcNow.AddDays(15)).Should().BeEmpty();
        File.Exists(copy).Should().BeFalse();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task OtherAccountsCannotOpenTheFolderOrTheCopies()
    {
        if (OperatingSystem.IsWindows())
            return;
        var vm = await OpenAsync();
        await vm.PageOrganization.RotatePageRightCommand.Execute();
        await KeepAsync(vm);
        File.GetUnixFileMode(AppPaths.RecoveryDir).Should().Be(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.GetUnixFileMode(vm.RecoveryActions.Recovery!.CopyPath!).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task TheStartScreenListsTheWork_AndTheNoticeRecoversIt()
    {
        var vm = await OpenAsync();
        await vm.PageOrganization.RotatePageRightCommand.Execute();
        await CrashAsync(vm);
        vm.RecoveryActions.Recovery!.Discard();

        using var harness = new MultiDocumentSessionTests.Harness();
        var session = harness.OpenWindow();
        await Eventually(() => session.ViewModel.RecoveryActions.HasUnsavedWorkToRecover);
        session.ViewModel.RecoveryActions.IsUnsavedWorkNoticeOpen.Should().BeFalse("the start screen has the list");
        await Eventually(() => session.Window!.GetVisualDescendants().OfType<Button>()
            .Any(b => b.Content as string == "Recover" && b.IsEffectivelyVisible && b.IsEffectivelyEnabled));

        await session.ViewModel.LoadDocumentAsync(TestPdfGenerator.CreateSimpleTextPdf(Path.Combine(_dir, "other.pdf"), "OTHER"));
        session.ViewModel.RecoveryActions.IsUnsavedWorkNoticeOpen.Should().BeTrue();
        session.ViewModel.RecoveryActions.UnsavedWorkNoticeAction.Should().Be("Recover");
        await session.ViewModel.RecoveryActions.ActOnUnsavedWorkNoticeAsync();

        session.ViewModel.DocumentName.Should().Be("other.pdf");
        session.ViewModel.RecoveryActions.IsUnsavedWorkNoticeOpen.Should().BeFalse();
        var recovered = harness.Workspace.Sessions.Single(s => s != session).ViewModel;
        recovered.DocumentName.Should().Be("source.pdf");
        recovered.PdfCoreDocument!.GetPage(1).Rotation.Should().Be(90);
        recovered.HasUnsavedDocumentChanges.Should().BeTrue();
    }

    /// <summary>The window, its viewer and the timer as they are in the app; the other tests stand in for them.</summary>
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task TextBeingTypedInAFieldOnThePage_IsKeptAFewSecondsLater()
    {
        await OpenAsync(); // makes the file
        using var harness = new MultiDocumentSessionTests.Harness();
        var session = harness.OpenWindow();
        await session.ViewModel.LoadDocumentAsync(Source);
        TextBox? Input() => session.Window!.GetVisualDescendants().OfType<TextBox>()
            .FirstOrDefault(b => b.Tag is PdfField { FullName: "name" } && b.IsEffectivelyVisible);
        await Eventually(() => Input() != null);
        Input()!.Focus();
        Input()!.Text = Typed;

        var recovery = session.ViewModel.RecoveryActions.Recovery!;
        await Eventually(() => recovery.CopyPath != null && recovery.Writing.IsCompleted);

        Input()!.Text.Should().Be(Typed, "keeping a copy leaves the typing alone");
        session.ViewModel.HasUnsavedDocumentChanges.Should().BeFalse("nothing was stored in the field");
        await using var stream = File.OpenRead(recovery.CopyPath!);
        RecoveryFile.Read(stream, password: null).State.FieldTexts.Should().ContainSingle().Which.Text.Should().Be(Typed);
    }

    private static async Task Eventually(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
            await Task.Delay(50);
        condition().Should().BeTrue();
    }

    /// <summary>The run <see cref="WorkOfAKilledProcess_IsRecovered"/> kills: it edits until then.</summary>
    [FixedAvaloniaFact(Timeout = 120000)]
    public async Task EditsUntilItIsKilled()
    {
        if (Environment.GetEnvironmentVariable(KilledRunVariable) is not { Length: > 0 } folder)
            return; // only the test below runs it for real
        AppPaths.OverrideForTests(Path.Combine(folder, "app"));
        var vm = NewViewModel();
        await vm.LoadDocumentAsync(Path.Combine(folder, "source.pdf"));
        TypeInBox(vm, Typed);
        await KeepAsync(vm);
        File.WriteAllText(Path.Combine(folder, "kept"), "");
        if (Environment.GetEnvironmentVariable(KilledRunVariable + "_THROWS") != null)
            new Thread(() => throw new InvalidOperationException("the crash")).Start(); // no catch: the process ends itself
        for (var i = 0; ; i++)
        {
            vm.Typewriter.OnTypewriterTextEdited(vm.Typewriter.TypewriterTextOperations.Single().Id, $"{Typed} {i}", 1);
            await KeepAsync(vm);
        }
    }

    /// <param name="throws">The process ends by an error nothing catches, so its exit handlers run, instead of being killed.</param>
    [FixedAvaloniaTheory(Timeout = 120000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WorkOfAKilledProcess_IsRecovered(bool throws)
    {
        await OpenAsync(); // makes the file
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        if (Path.GetFileNameWithoutExtension(Environment.ProcessPath) == "dotnet")
            start.ArgumentList.Add(typeof(UnsavedWorkRecoveryTests).Assembly.Location);
        start.ArgumentList.Add("--filter-method");
        start.ArgumentList.Add($"*{nameof(EditsUntilItIsKilled)}");
        start.Environment[KilledRunVariable] = _dir;
        if (throws)
            start.Environment[KilledRunVariable + "_THROWS"] = "1";
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        _ = process.StandardError.ReadToEndAsync();
        try
        {
            for (var i = 0; i < 1200 && !process.HasExited && !File.Exists(Path.Combine(_dir, "kept")); i++)
                await Task.Delay(50);
            if (process.HasExited && !File.Exists(Path.Combine(_dir, "kept")))
                Assert.Fail(await output);
            File.Exists(Path.Combine(_dir, "kept")).Should().BeTrue();
            if (throws)
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
            else
                await Task.Delay(300); // into the edits that go on
        }
        finally
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
        }

        // This run's folder is another one, so bring the copies over as they were left.
        var left = Path.Combine(_dir, "app", "Cache", "Excise.App", "Recovery");
        Directory.CreateDirectory(AppPaths.RecoveryDir);
        foreach (var file in Directory.GetFiles(left))
            File.Copy(file, Path.Combine(AppPaths.RecoveryDir, Path.GetFileName(file)));
        await _list.ReadAsync();
        var recovered = await RecoverAsync(_list.Items.Should().ContainSingle().Subject);
        recovered.Typewriter.TypewriterTextOperations.Single().Text.Should().StartWith(Typed);
    }
}
