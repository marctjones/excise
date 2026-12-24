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
using Excise.Core.Document;
using Excise.Core.Encryption;
using Excise.Core.Primitives;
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
        var recovery = vm.Recovery!;
        recovery.Now = () => DateTime.UtcNow.AddMinutes(1);
        recovery.Tick();
        await recovery.Writing;
        recovery.Now = () => DateTime.UtcNow;
    }

    /// <summary>What a crash now would leave: the copy, under the name of a process that is gone.</summary>
    private async Task<UnsavedWorkItem> CrashAsync(MainWindowViewModel vm)
    {
        await KeepAsync(vm);
        File.Copy(vm.Recovery!.CopyPath!, Path.Combine(AppPaths.RecoveryDir, $"{Guid.NewGuid():N}-1.recovery"));
        await _list.ReadAsync();
        return _list.Items.Should().ContainSingle().Subject;
    }

    private async Task<MainWindowViewModel> RecoverAsync(UnsavedWorkItem item)
    {
        item.Problem.Should().BeNull();
        var vm = NewViewModel();
        await vm.RecoverHereAsync(item.Work);
        return vm;
    }

    private static void TypeInBox(MainWindowViewModel vm, string text)
    {
        vm.OnTypewriterTextCreated(Box, 1);
        vm.OnTypewriterTextEdited(vm.TypewriterTextOperations.Single(o => !o.HasText).Id, text, 1);
    }

    private static PdfField NameField(MainWindowViewModel vm) =>
        vm.PdfCoreDocument!.GetPage(1).GetFormFields().Single();

    private static async Task EditAsync(MainWindowViewModel vm, string edit)
    {
        switch (edit)
        {
            case "rotate": await vm.RotatePageRightCommand.Execute(); break;
            case "note": await vm.AddStickyNoteAnnotationAsync(Typed); break;
            case "text box": TypeInBox(vm, Typed); break;
            case "move page": await vm.MovePageAsync(0, 2); break;
            case "remove page":
                vm.ContextMenuPageNumber = 2;
                await vm.RemovePagesCommand.Execute();
                break;
            case "field":
                var field = NameField(vm);
                var before = field.Value;
                field.Fill(Typed);
                vm.OnFormFieldEdited(field, field.Value, before);
                break;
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
            .Where(o => o.Object is not PdfStream stream || stream.GetNameOrNull("Type") is not ("ObjStm" or "XRef"))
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
        recovered.CanUndo.Should().BeFalse("undo does not survive");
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
        vm.StickyNotes.RestoreTypedNote(1, new PdfRectangle(20, 700, 40, 720), new PdfRectangle(50, 600, 250, 720), "NOTE2664", isNew: true);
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
    public async Task TextInAFieldOnly_IsUnsavedWork()
    {
        var vm = await OpenAsync();
        vm.HasUnsavedDocumentChanges.Should().BeFalse();
        vm.ReadUncommittedFormFieldText = () => [(NameField(vm), Typed)];
        vm.NoteTyping();
        await KeepAsync(vm);
        File.Exists(vm.Recovery!.CopyPath).Should().BeTrue();

        vm.ReadUncommittedFormFieldText = () => [];
        vm.NoteTyping();
        await KeepAsync(vm);
        vm.Recovery.CopyPath.Should().BeNull("the text was taken out again");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ACopyOfADocumentWithAPassword_ShowsNothingOfIt_AndOpensWithThePassword()
    {
        async Task<UnsavedWorkItem> CrashWithWorkAsync()
        {
            var vm = await OpenAsync();
            TypeInBox(vm, Typed);
            await vm.AddStickyNoteAnnotationAsync("NOTE2664");
            vm.RedactionWorkflow.MarkArea(
                PdfPageRect.FromContentPoints(1, new PdfRectangle(40, 675, 500, 750)), "PREVIEW2664");
            var left = await CrashAsync(vm);
            vm.Recovery!.Discard();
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
        await refused.RecoverHereAsync(item.Work);
        refused.IsDocumentLoaded.Should().BeFalse();
        _dialog.Prompts.Should().HaveCount(2);
        item = _list.Items.Should().ContainSingle("a cancelled recovery keeps the work").Subject;

        _dialog.Passwords.Enqueue("letmein");
        var recovered = await RecoverAsync(item);
        _dialog.Prompts.Should().HaveCount(3, "the password is asked for once");
        recovered.TypewriterTextOperations.Single().Text.Should().Be(Typed);
        recovered.RedactionWorkflow.PendingCount.Should().Be(1);
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task AfterUndoingPastASave_TheWholeOlderDocumentIsKept()
    {
        var vm = await OpenAsync();
        await vm.RotatePageRightCommand.Execute();
        await vm.SaveFileAsAsync(Path.Combine(_dir, "saved.pdf"));
        await vm.UndoCommand.Execute();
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
            await vm.RotatePageRightCommand.Execute();
            await KeepAsync(vm);
            var copy = vm.Recovery!.CopyPath!;
            File.Exists(copy).Should().BeTrue();
            return (vm, copy);
        }

        var saved = await EditedAsync();
        await saved.Vm.SaveFileAsAsync(Path.Combine(_dir, "out.pdf"));
        File.Exists(saved.Copy).Should().BeFalse("saved");

        var undone = await EditedAsync();
        await undone.Vm.UndoCommand.Execute();
        File.Exists(undone.Copy).Should().BeFalse("undone");

        var replaced = await EditedAsync();
        await replaced.Vm.LoadDocumentAsync(Path.Combine(_dir, "out.pdf"));
        File.Exists(replaced.Copy).Should().BeFalse("another document took its place");

        var off = await EditedAsync();
        off.Vm.KeepUnsavedWork = false;
        File.Exists(off.Copy).Should().BeFalse("turned off");
        await off.Vm.RotatePageRightCommand.Execute();
        await KeepAsync(off.Vm);
        Directory.GetFiles(AppPaths.RecoveryDir, "*.recovery").Should().BeEmpty("still off");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ACopyIsWritten_ThreeSecondsAfterTheLastEdit_OrEveryThirty()
    {
        var vm = await OpenAsync();
        var recovery = vm.Recovery!;
        var now = DateTime.UtcNow;
        recovery.Now = () => now;
        await vm.RotatePageRightCommand.Execute();
        now += TimeSpan.FromSeconds(2);
        recovery.Tick();
        recovery.CopyPath.Should().BeNull("the edit may go on");

        for (var i = 0; i < 13; i++)
        {
            now += TimeSpan.FromSeconds(2);
            vm.NoteTyping();
            recovery.Tick();
            recovery.CopyPath.Should().BeNull();
        }
        now += TimeSpan.FromSeconds(2);
        vm.NoteTyping();
        recovery.Tick();
        await recovery.Writing;
        File.Exists(recovery.CopyPath).Should().BeTrue("30 seconds of typing without a pause");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task WhenTheOriginalChanged_TheWorkStaysAndSaysWhy()
    {
        var vm = await OpenAsync();
        await vm.RotatePageRightCommand.Execute();
        var item = await CrashAsync(vm);
        File.AppendAllText(Source, "\n");
        await _list.ReadAsync();
        _list.Items.Single().Problem.Should().Contain("changed");
        _list.Items.Single().CanRecover.Should().BeFalse();

        var other = NewViewModel();
        await other.RecoverHereAsync(item.Work);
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
        await vm.RotatePageRightCommand.Execute();
        var item = await CrashAsync(vm);
        var bytes = File.ReadAllBytes(item.Work.CopyPath);
        File.WriteAllBytes(item.Work.CopyPath, bytes[..^10]);

        var other = NewViewModel();
        await other.RecoverHereAsync(item.Work);

        other.IsDocumentLoaded.Should().BeFalse();
        _list.Items.Should().ContainSingle();
        File.Exists(item.Work.CopyPath).Should().BeTrue();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task OnlyWorkOfAnExciseThatIsGone_IsOffered_AndOldWorkIsDeleted()
    {
        var vm = await OpenAsync();
        await vm.RotatePageRightCommand.Execute();
        await KeepAsync(vm);
        var copy = vm.Recovery!.CopyPath!;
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
        await vm.RotatePageRightCommand.Execute();
        await KeepAsync(vm);
        File.GetUnixFileMode(AppPaths.RecoveryDir).Should().Be(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.GetUnixFileMode(vm.Recovery!.CopyPath!).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task TheStartScreenListsTheWork_AndTheNoticeRecoversIt()
    {
        var vm = await OpenAsync();
        await vm.RotatePageRightCommand.Execute();
        await CrashAsync(vm);
        vm.Recovery!.Discard();

        using var harness = new MultiDocumentSessionTests.Harness();
        var session = harness.OpenWindow();
        await Eventually(() => session.ViewModel.HasUnsavedWorkToRecover);
        session.ViewModel.IsUnsavedWorkNoticeOpen.Should().BeFalse("the start screen has the list");
        await Eventually(() => session.Window!.GetVisualDescendants().OfType<Button>()
            .Any(b => b.Content as string == "Recover" && b.IsEffectivelyVisible && b.IsEffectivelyEnabled));

        await session.ViewModel.LoadDocumentAsync(TestPdfGenerator.CreateSimpleTextPdf(Path.Combine(_dir, "other.pdf"), "OTHER"));
        session.ViewModel.IsUnsavedWorkNoticeOpen.Should().BeTrue();
        session.ViewModel.UnsavedWorkNoticeAction.Should().Be("Recover");
        await session.ViewModel.ActOnUnsavedWorkNoticeAsync();

        session.ViewModel.DocumentName.Should().Be("other.pdf");
        session.ViewModel.IsUnsavedWorkNoticeOpen.Should().BeFalse();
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

        var recovery = session.ViewModel.Recovery!;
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
        for (var i = 0; ; i++)
        {
            vm.OnTypewriterTextEdited(vm.TypewriterTextOperations.Single().Id, $"{Typed} {i}", 1);
            await KeepAsync(vm);
        }
    }

    [FixedAvaloniaFact(Timeout = 120000)]
    public async Task WorkOfAKilledProcess_IsRecovered()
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
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        _ = process.StandardError.ReadToEndAsync();
        try
        {
            for (var i = 0; i < 1200 && !process.HasExited && !File.Exists(Path.Combine(_dir, "kept")); i++)
                await Task.Delay(50);
            if (process.HasExited)
                Assert.Fail(await output);
            File.Exists(Path.Combine(_dir, "kept")).Should().BeTrue();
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
        recovered.TypewriterTextOperations.Single().Text.Should().StartWith(Typed);
    }
}
