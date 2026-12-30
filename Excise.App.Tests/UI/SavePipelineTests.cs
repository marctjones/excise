using System.Reactive.Linq;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.App.Views;
using Excise.App.ViewModels;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.TestSupport;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// The save pipeline through the Save command itself (#2381): what one save folds into the
/// file, and where it refuses to write. Save As is pinned by TypewriterWorkflowTests,
/// StickyNotePopupWorkflowTests and EditingStateClarityTests.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class SavePipelineTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"excise-save-pipeline-{Guid.NewGuid():N}");

    public SavePipelineTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    /// <summary>
    /// #2890: the file is written beside the window, so nothing the user does there may reach the document until it
    /// is done, and closing waits for it.
    /// </summary>
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task WhileASaveWrites_KeysAndClicksDoNothing_AndClosingWaits()
    {
        var source = Path.Combine(_dir, "source.pdf");
        TestPdfGenerator.CreateMultiPagePdf(source, pageCount: 3);
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        var window = new MainWindow { DataContext = vm, Width = 1000, Height = 700 };
        window.Show();
        await vm.LoadDocumentAsync(source);
        var closed = false;
        window.Closed += (_, _) => closed = true;
        var pressed = 0;
        window.AddHandler(InputElement.PointerPressedEvent, (_, _) => pressed++, RoutingStrategies.Bubble);
        void PressKeyAndClick()
        {
            window.KeyPress(Key.F, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control, PhysicalKey.F, "f");
            window.MouseDown(new Point(500, 400), MouseButton.Left);
            window.MouseUp(new Point(500, 400), MouseButton.Left);
        }

        var writing = new TaskCompletionSource<bool>();
        var save = vm.Document.WhileBusyAsync(() => writing.Task);
        PressKeyAndClick();
        vm.Search.IsSearchVisible.Should().BeFalse();
        pressed.Should().Be(0);
        window.Close();
        Dispatcher.UIThread.RunJobs();
        closed.Should().BeFalse("the file is still being written");
        vm.IsDocumentLoaded.Should().BeTrue();

        writing.SetResult(true);
        await save;
        for (var i = 0; i < 100 && !closed; i++)
            await Task.Delay(20);
        closed.Should().BeTrue("the document had no unsaved changes, so nothing is asked");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ASave_WritesOffTheWindowsThread_AndTheWindowGoesOnMeanwhile()
    {
        var source = Path.Combine(_dir, "source.pdf");
        TestPdfGenerator.CreateMultiPagePdf(source, pageCount: 3);
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        await vm.LoadDocumentAsync(source);
        var writer = 0;
        vm.PdfCoreDocument!.RegisterPreSaveAction(() => writer = Environment.CurrentManagedThreadId);

        await vm.SaveFileAsAsync(Path.Combine(_dir, "copy.pdf"));

        writer.Should().NotBe(0).And.NotBe(Environment.CurrentManagedThreadId);
        vm.Document.IsBusy.Should().BeFalse();
        vm.HasUnsavedDocumentChanges.Should().BeFalse();
        vm.OperationStatus.Should().BeEmpty();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Save_OnACopy_WritesTypedTextAndAnOpenNote_InOneSave_AndShowsTheReopenedFile()
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        var source = Path.Combine(_dir, "source.pdf");
        var copy = Path.Combine(_dir, "copy.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(source, "Body");
        var originalBytes = File.ReadAllBytes(source);
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        var window = new MainWindow { DataContext = vm, Width = 1000, Height = 700 };
        window.Show();
        try
        {
            await vm.LoadDocumentAsync(source);
            await vm.SaveFileAsAsync(copy);
            vm.FileState.CurrentFilePath.Should().Be(copy, "fixture: Save now writes in place");

            vm.Typewriter.OnTypewriterTextCreated(new PdfRectangle(72, 600, 400, 660), 1);
            Dispatcher.UIThread.RunJobs(); // the new box reports its empty text first
            vm.Typewriter.OnTypewriterTextEdited(vm.Typewriter.TypewriterTextOperations.Single().Id, "TYPEDINPLACE", 1);
            await vm.StickyNotes.PlaceStickyNoteAsync(1, 100, 700);
            vm.StickyNotes.StickyNotePopup!.Text = "Left open at save";
            var shownBefore = vm.PdfCoreDocument;

            await vm.SaveFileCommand.Execute();

            Regex.Matches(MutoolTextExtractor.ExtractPage(copy, 1)!, "TYPEDINPLACE").Count.Should().Be(1);
            using (var saved = PdfDocument.Open(File.ReadAllBytes(copy)))
            {
                var note = saved.GetPage(1).GetAnnotations().Single(a => a.Subtype == PdfAnnotationSubtype.Text);
                note.Contents.Should().Be("Left open at save");
                note.IsOpen.Should().BeTrue("a note left open persists as open (#1788)");
            }
            vm.Typewriter.TypewriterTextOperations.Should().BeEmpty("the typed text is in the file now");
            vm.HasUnsavedDocumentChanges.Should().BeFalse();
            vm.EditingState.IsSaveFailed.Should().BeFalse();
            vm.PdfCoreDocument.Should().NotBeSameAs(shownBefore, "the save reopened the file and the window shows that instance (#1877)");
            File.ReadAllBytes(source).Should().Equal(originalBytes, "the original is never written");
        }
        finally
        {
            window.Close();
        }
    }

    private sealed class ReplaceDialog(SaveOverOriginalDecision answer) : IUserDialogService
    {
        public List<string> Asked { get; } = [];

        public Task ShowMessageAsync(string title, string message) => Task.CompletedTask;

        public Task<SaveOverOriginalDecision> AskToReplaceOriginalAsync(string title, string message)
        {
            Asked.Add(message);
            return Task.FromResult(answer);
        }
    }

    /// <summary>#2599: Save writes to the opened file, and only the first save of it asks.</summary>
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Save_OnAnOriginal_ReplacesItAfterAskingOnce()
    {
        var source = Path.Combine(_dir, "original.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(source, "Body");
        var dialog = new ReplaceDialog(SaveOverOriginalDecision.Replace);
        var vm = MainWindowViewModelTestFactory.Create(dialogService: dialog, thumbnailPrewarmEnabled: false);
        var picked = 0;
        vm.PickSavePdfPathOverride = () =>
        {
            picked++;
            return Task.FromResult<string?>(null);
        };
        await vm.LoadDocumentAsync(source);
        var rotation = vm.PdfCoreDocument!.GetPage(1).Rotation;

        for (var save = 1; save <= 2; save++)
        {
            await vm.PageOrganization.RotatePageRightCommand.Execute();
            await vm.SaveFileCommand.Execute();

            vm.HasUnsavedDocumentChanges.Should().BeFalse($"save {save} wrote the edit");
            using var saved = PdfDocument.Open(File.ReadAllBytes(source));
            saved.GetPage(1).Rotation.Should().Be((rotation + (90 * save)) % 360);
        }

        dialog.Asked.Should().ContainSingle("only the first save asks").Which.Should().Contain("original.pdf");
        picked.Should().Be(0, "no file picker opens");
        vm.FileState.CurrentFilePath.Should().Be(source);

        await vm.LoadDocumentAsync(source);
        await vm.PageOrganization.RotatePageRightCommand.Execute();
        await vm.SaveFileCommand.Execute();
        dialog.Asked.Should().HaveCount(2, "opening the document again asks again");
    }

    /// <summary>#2617: undo after saving over the original, which the older instance still reads from.</summary>
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task UndoAfterSavingOverTheOriginal_AndSavingAgain_WritesItBack()
    {
        var source = Path.Combine(_dir, "original.pdf");
        TestPdfGenerator.CreateMultiPagePdf(source, pageCount: 3);
        var dialog = new ReplaceDialog(SaveOverOriginalDecision.Replace);
        var vm = MainWindowViewModelTestFactory.Create(dialogService: dialog, thumbnailPrewarmEnabled: false);
        await vm.LoadDocumentAsync(source);
        await vm.PageOrganization.RotatePageRightCommand.Execute();
        await vm.SaveFileCommand.Execute();
        vm.HasUnsavedDocumentChanges.Should().BeFalse();

        await vm.History.UndoCommand.Execute();
        await vm.SaveFileCommand.Execute();

        vm.EditingState.IsSaveFailed.Should().BeFalse();
        using var saved = PdfDocument.Open(File.ReadAllBytes(source));
        saved.GetPage(1).Rotation.Should().Be(0);
        Enumerable.Range(1, 3).Select(n => saved.GetPage(n).Text).Should().OnlyContain(text => text.Contains("Content"));
    }

    [FixedAvaloniaTheory(Timeout = 60000)]
    [InlineData(false, 0)]
    [InlineData(true, 1)] // Save a Copy opens the picker, which is cancelled here
    public async Task Save_OnAnOriginal_WritesNothing_WhenTheQuestionOrThePickerIsCancelled(bool saveCopy, int pickers)
    {
        var source = Path.Combine(_dir, "original.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(source, "Body");
        var originalBytes = File.ReadAllBytes(source);
        var dialog = new ReplaceDialog(saveCopy ? SaveOverOriginalDecision.SaveCopy : SaveOverOriginalDecision.Cancel);
        var vm = MainWindowViewModelTestFactory.Create(dialogService: dialog, thumbnailPrewarmEnabled: false);
        var picked = 0;
        vm.PickSavePdfPathOverride = () =>
        {
            picked++;
            return Task.FromResult<string?>(null);
        };
        await vm.LoadDocumentAsync(source);
        vm.Typewriter.OnTypewriterTextCreated(new PdfRectangle(72, 600, 400, 660), 1);
        vm.Typewriter.OnTypewriterTextEdited(vm.Typewriter.TypewriterTextOperations.Single().Id, "NOTWRITTEN", 1);

        await vm.SaveFileCommand.Execute();

        picked.Should().Be(pickers);
        File.ReadAllBytes(source).Should().Equal(originalBytes);
        vm.Typewriter.TypewriterTextOperations.Should().ContainSingle("a cancelled save keeps the edit pending");
        vm.HasUnsavedDocumentChanges.Should().BeTrue();
        vm.FileState.MayReplaceOriginal.Should().BeFalse("the next save asks again");
    }

    private sealed class ConfirmDialog(bool answer) : IUserDialogService
    {
        public List<string> Asked { get; } = [];

        public Task ShowMessageAsync(string title, string message) => Task.CompletedTask;

        public Task<bool> ShowConfirmAsync(string title, string message)
        {
            Asked.Add(message);
            return Task.FromResult(answer);
        }
    }

    /// <summary>#2726: a save leaves out an object Excise cannot read, so it asks first.</summary>
    [FixedAvaloniaTheory(Timeout = 60000)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SavingAFileWithAnUnreadablePart_AsksFirst(bool saveAnyway)
    {
        var source = Path.Combine(_dir, "damaged.pdf");
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R /Extra 4 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 200] >>",
            "[ /Lab 4< /WhitePoint [1 1 1] >> ]",
        ];
        File.WriteAllBytes(source, RawPdf.FromObjects(objects));
        var dialog = new ConfirmDialog(saveAnyway);
        var vm = MainWindowViewModelTestFactory.Create(dialogService: dialog, thumbnailPrewarmEnabled: false);
        await vm.LoadDocumentAsync(source);
        await vm.PageOrganization.RotatePageRightCommand.Execute();
        var output = Path.Combine(_dir, "copy.pdf");

        await vm.SaveFileAsAsync(output);

        dialog.Asked.Should().ContainSingle().Which.Should().Contain("Excise cannot read it");
        File.Exists(output).Should().Be(saveAnyway);
        vm.HasUnsavedDocumentChanges.Should().Be(!saveAnyway, "a cancelled save keeps the edit");
    }
}
