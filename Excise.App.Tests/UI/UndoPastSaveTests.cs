using System.Reactive.Linq;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.App.Tests.Utilities.Fakes;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Core.Document;
using Excise.Forms;
using Excise.Objects.Primitives;
using Excise.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// #2617: Undo goes back past a save. Each test checks the file the next save writes, because the
/// edits before a save belong to another document instance than the one it reopened.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class UndoPastSaveTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"excise-undo-save-{Guid.NewGuid():N}");
    private string Source => Path.Combine(_dir, "source.pdf");
    private string Output => Path.Combine(_dir, "output.pdf");

    public UndoPastSaveTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private async Task<MainWindowViewModel> OpenAsync(int pages = 3)
    {
        TestPdfGenerator.CreateMultiPagePdf(Source, pageCount: pages);
        return await OpenSourceAsync();
    }

    private async Task<MainWindowViewModel> OpenSourceAsync()
    {
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        await vm.LoadDocumentAsync(Source);
        return vm;
    }

    private T Saved<T>(Func<PdfDocument, T> read)
    {
        using var document = PdfDocument.Open(File.ReadAllBytes(Output));
        return read(document);
    }

    private int SavedRotation() => Saved(d => d.GetPage(1).Rotation);

    private static void Type(MainWindowViewModel vm, string text)
    {
        vm.Typewriter.OnTypewriterTextCreated(new PdfRectangle(72, 300, 400, 360), 1);
        vm.Typewriter.OnTypewriterTextEdited(vm.Typewriter.TypewriterTextOperations.Single(o => !o.HasText).Id, text, 1);
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ASavedRotation_IsUndone_AndTheNextSaveWritesThat()
    {
        var vm = await OpenAsync();
        await vm.PageOrganization.RotatePageRightCommand.Execute();
        await vm.SaveFileAsAsync(Output);
        SavedRotation().Should().Be(90);
        vm.History.CanUndo.Should().BeTrue();
        vm.HasUnsavedDocumentChanges.Should().BeFalse();

        await vm.History.UndoCommand.Execute();

        vm.PdfCoreDocument!.GetPage(1).Rotation.Should().Be(0);
        vm.PdfCoreDocument.Should().BeSameAs(vm.SaveDocumentForTests);
        vm.HasUnsavedDocumentChanges.Should().BeTrue("the file still has the rotation");

        await vm.History.RedoCommand.Execute();
        vm.PdfCoreDocument!.GetPage(1).Rotation.Should().Be(90);
        vm.HasUnsavedDocumentChanges.Should().BeFalse("the document is what the file holds again");

        await vm.History.UndoCommand.Execute();
        await vm.SaveFileCommand.Execute();
        SavedRotation().Should().Be(0);
        vm.HasUnsavedDocumentChanges.Should().BeFalse();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ANewEdit_AfterUndoingASavedOne_LeavesBothUnsaved()
    {
        var vm = await OpenAsync();
        await vm.PageOrganization.RotatePageRightCommand.Execute();
        await vm.SaveFileAsAsync(Output);
        await vm.History.UndoCommand.Execute();
        await vm.AnnotationGestures.AddStickyNoteAnnotationAsync("NEWNOTE");
        await vm.History.UndoCommand.Execute();
        vm.HasUnsavedDocumentChanges.Should().BeTrue("the rotation is still undone");
        await vm.AnnotationGestures.AddStickyNoteAnnotationAsync("SECONDNOTE");

        await vm.SaveFileCommand.Execute();

        SavedRotation().Should().Be(0);
        Saved(d => d.GetPage(1).GetAnnotations().Select(a => a.Contents).ToList())
            .Should().Contain("SECONDNOTE").And.NotContain("NEWNOTE");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task SavedTypedText_IsUndone_AndLeavesTheFile()
    {
        var vm = await OpenAsync();
        Type(vm, "TYPED2617");
        await vm.SaveFileAsAsync(Output);
        vm.Typewriter.TypewriterTextOperations.Should().BeEmpty();
        Saved(d => d.GetPage(1).Text).Should().Contain("TYPED2617");

        await vm.History.UndoCommand.Execute(); // the text
        await vm.History.UndoCommand.Execute(); // the box
        vm.PdfCoreDocument!.GetPage(1).Text.Should().NotContain("TYPED2617").And.Contain("Page 1 Content");
        await vm.SaveFileCommand.Execute();
        SavedPdfLeakScanner.FindTerm(File.ReadAllBytes(Output), "TYPED2617").Should().BeEmpty();
        Saved(d => d.GetPage(1).Text).Should().Contain("Page 1 Content");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task SavedTypedText_UndoneAndRedone_IsInTheFileOnce()
    {
        var vm = await OpenAsync();
        Type(vm, "TYPED2617");
        await vm.SaveFileAsAsync(Output);
        await vm.History.UndoCommand.Execute();
        await vm.History.UndoCommand.Execute();
        await vm.History.RedoCommand.Execute();
        await vm.History.RedoCommand.Execute();
        vm.HasUnsavedDocumentChanges.Should().BeFalse();
        vm.Typewriter.TypewriterTextOperations.Should().BeEmpty("the text is part of the page again");

        await vm.PageOrganization.RotatePageRightCommand.Execute();
        await vm.SaveFileCommand.Execute();
        Saved(d => d.GetPage(1).Text).Split("TYPED2617").Should().HaveCount(2);
    }

    [FixedAvaloniaTheory(Timeout = 60000)]
    [InlineData(RemovedPageBackReference.Outline)]
    [InlineData(RemovedPageBackReference.StructureElement)]
    [InlineData(RemovedPageBackReference.AcroFormFieldKids)]
    public async Task ASavedPageRemoval_IsUndone_WithItsBookmarkTagsAndFields(RemovedPageBackReference back)
    {
        File.WriteAllBytes(Source, RemovedPageFixtures.Build(back, "1.7"));
        var vm = await OpenSourceAsync();
        vm.ContextMenuPageNumber = 2;
        await vm.PageOrganization.RemovePagesCommand.Execute();
        await vm.SaveFileAsAsync(Output);
        var tokens = RemovedPageFixtures.RemovedTokens(back);
        foreach (var token in tokens)
            SavedPdfLeakScanner.FindTerm(File.ReadAllBytes(Output), token).Should().BeEmpty($"{token} left with the page");

        await vm.History.UndoCommand.Execute();
        vm.TotalPages.Should().Be(3);
        await vm.SaveFileCommand.Execute();

        foreach (var token in tokens)
            SavedPdfLeakScanner.FindTerm(File.ReadAllBytes(Output), token).Should().NotBeEmpty($"{token} came back with the page");
        Saved(d => d.PageCount).Should().Be(3);
        if (back == RemovedPageBackReference.Outline)
            Saved(d => PdfOutlineParser.Parse(d).Single().PageNumber).Should().Be(2);
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Undo_GoesBackPastTwoSaves_AndRedoComesForwardAgain()
    {
        var vm = await OpenAsync();
        await vm.PageOrganization.RotatePageRightCommand.Execute();
        await vm.SaveFileAsAsync(Output);
        await vm.PageOrganization.MovePageAsync(0, 2);
        await vm.SaveFileCommand.Execute();

        await vm.History.UndoCommand.Execute();
        await vm.History.UndoCommand.Execute();
        vm.PdfCoreDocument!.GetPage(1).Rotation.Should().Be(0);
        vm.PdfCoreDocument!.GetPage(1).Text.Should().Contain("Page 1 Content");
        vm.History.CanUndo.Should().BeFalse();

        await vm.History.RedoCommand.Execute();
        await vm.History.RedoCommand.Execute();
        vm.PdfCoreDocument!.GetPage(3).Rotation.Should().Be(90);
        vm.PdfCoreDocument!.GetPage(3).Text.Should().Contain("Page 1 Content");
        vm.HasUnsavedDocumentChanges.Should().BeFalse();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ASavedFormAnswer_IsUndone_AndTheOldOneIsSaved()
    {
        using (var form = PdfDocument.CreateNew())
        {
            form.Pages.AddBlank();
            form.AddTextField(1, new PdfRectangle(72, 600, 300, 624), "name", defaultValue: "Original");
            form.Save(Source);
        }
        var vm = await OpenSourceAsync();
        var field = vm.PdfCoreDocument!.GetAcroForm()!.FindField("name")!;
        var old = field.Value;
        field.SetValue("Alpha");
        vm.FormFields.OnFormFieldEdited(field, "Alpha", old);
        await vm.SaveFileAsAsync(Output);

        await vm.History.UndoCommand.Execute();
        vm.FileState.UndoneSavedAnswersCount.Should().Be(1);
        await vm.SaveFileCommand.Execute();

        Saved(d => d.GetAcroForm()!.FindField("name")!.Value).Should().Be("Original");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ANoteLeftOpenAtSave_IsItsOwnUndoStep()
    {
        var vm = await OpenAsync();
        await vm.PageOrganization.RotatePageRightCommand.Execute();
        await vm.StickyNotes.PlaceStickyNoteAsync(1, 100, 500);
        vm.StickyNotes.StickyNotePopup!.Text = "OPENNOTE";
        await vm.SaveFileAsAsync(Output);
        Saved(d => d.GetPage(1).GetAnnotations().Count(a => a.Contents == "OPENNOTE")).Should().Be(1);

        await vm.History.UndoCommand.Execute();
        vm.PdfCoreDocument!.GetPage(1).GetAnnotations().Should().NotContain(a => a.Contents == "OPENNOTE");
        vm.PdfCoreDocument!.GetPage(1).Rotation.Should().Be(90, "the note was the last edit");
        await vm.History.UndoCommand.Execute();
        vm.PdfCoreDocument!.GetPage(1).Rotation.Should().Be(0);
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task AppliedRedactions_StillEndUndo()
    {
        var vm = await OpenAsync();
        await vm.PageOrganization.RotatePageRightCommand.Execute();
        vm.FileState.AppliedRedactionsCount = 1;
        await vm.SaveFileAsAsync(Output);
        vm.History.CanUndo.Should().BeFalse("what a redaction removed must not come back");
    }

    /// <summary>The question before the first save over an original: Enter must not replace it.</summary>
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Enter_InTheReplaceQuestion_SavesACopy()
    {
        var owner = new Window { Width = 800, Height = 600 };
        owner.Show();
        var service = new AvaloniaUserDialogService(
            NullLogger<AvaloniaUserDialogService>.Instance, new FakeWindowHost { MainWindowResolver = () => owner });

        var answer = service.AskToReplaceOriginalAsync("Save", "Replace the file you opened?");
        for (var i = 0; i < 100 && owner.OwnedWindows.Count == 0; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
        owner.OwnedWindows.Single().KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);

        (await answer).Should().Be(SaveOverOriginalDecision.SaveCopy);
        owner.Close();
    }
}
