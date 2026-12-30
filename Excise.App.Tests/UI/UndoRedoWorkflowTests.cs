using System;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.TestSupport;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Xunit;

namespace Excise.App.Tests.UI;

// #782: app-wide in-session undo/redo. Each test round-trips the authoritative
// model to its exact prior state, verifies redo re-applies, and confirms the
// stack clears when a document opens. UndoPastSaveTests covers saves (#2617).
[Collection("AvaloniaTests")]
public class UndoRedoWorkflowTests
{
    // ── Type-over: create + edit each undo/redo to the exact prior state ─────
    [FixedAvaloniaFact]
    public async Task Typewriter_CreateThenEdit_UndoAndRedoRoundTripTheModel()
    {
        var (sourcePath, _, tempDir) = MakePaths();
        TestPdfGenerator.CreateSimpleTextPdf(sourcePath, "Original text");

        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();

        await vm.LoadDocumentAsync(sourcePath);
        vm.Typewriter.OnTypewriterTextCreated(new PdfRectangle(72, 620, 300, 660), 1);
        var opId = vm.Typewriter.TypewriterTextOperations.Single().Id;
        vm.Typewriter.OnTypewriterTextEdited(opId, "HELLO782", 1);

        vm.Typewriter.TypewriterTextOperations.Single().Text.Should().Be("HELLO782");
        vm.History.CanUndo.Should().BeTrue();

        // Undo the edit → box remains, text reverts to the pre-edit (empty) state.
        await vm.History.UndoCommand.Execute();
        vm.Typewriter.TypewriterTextOperations.Should().HaveCount(1);
        vm.Typewriter.TypewriterTextOperations.Single().HasText.Should().BeFalse();

        // Undo the create → collection is empty again (exact prior state).
        await vm.History.UndoCommand.Execute();
        vm.Typewriter.TypewriterTextOperations.Should().BeEmpty();
        vm.History.CanUndo.Should().BeFalse();
        vm.History.CanRedo.Should().BeTrue();

        // Redo re-applies both, in order.
        await vm.History.RedoCommand.Execute();
        vm.Typewriter.TypewriterTextOperations.Should().HaveCount(1);
        await vm.History.RedoCommand.Execute();
        vm.Typewriter.TypewriterTextOperations.Single().Text.Should().Be("HELLO782");
        vm.History.CanRedo.Should().BeFalse();

        window.Close();
        Cleanup(tempDir);
    }

    // ── Annotation authoring: add undoes to zero, redo restores; final on-disk
    //    reopen is the authoritative check that redo produced a real annotation.
    [FixedAvaloniaFact]
    public async Task Annotation_Add_UndoRemovesIt_RedoRestoresIt()
    {
        var (sourcePath, outputPath, tempDir) = MakePaths();
        TestPdfGenerator.CreateSimpleTextPdf(sourcePath, "Original text");

        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();

        await vm.LoadDocumentAsync(sourcePath);
        await vm.AnnotationGestures.AddStickyNoteAnnotationAsync("NOTE782");

        vm.FileState.AnnotationEditsCount.Should().Be(1);
        AnnotationContents(vm).Should().Contain("NOTE782");
        vm.History.CanUndo.Should().BeTrue();

        await vm.History.UndoCommand.Execute();
        AnnotationContents(vm).Should().NotContain("NOTE782");
        vm.FileState.AnnotationEditsCount.Should().Be(0);
        vm.History.CanRedo.Should().BeTrue();

        await vm.History.RedoCommand.Execute();
        AnnotationContents(vm).Should().Contain("NOTE782");
        vm.FileState.AnnotationEditsCount.Should().Be(1);

        // Authoritative: the redone annotation must be real on disk.
        await vm.SaveFileAsAsync(outputPath);
        using (var reopened = PdfDocument.Open(outputPath))
        {
            reopened.GetPage(1).GetAnnotations()
                .Should().Contain(a => a.Contents == "NOTE782");
        }
        vm.History.CanUndo.Should().BeTrue("undo goes back past a save (#2617)");
        vm.History.CanRedo.Should().BeFalse();

        window.Close();
        Cleanup(tempDir);
    }

    // ── Page reorder: move page 1 → position 3, undo restores order, redo re-applies.
    [FixedAvaloniaFact]
    public async Task PageReorder_UndoAndRedoRestorePageOrder()
    {
        var (sourcePath, _, tempDir) = MakePaths();
        TestPdfGenerator.CreateMultiPagePdf(sourcePath, pageCount: 4);

        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();

        await vm.LoadDocumentAsync(sourcePath);
        FirstPageText(vm).Should().Contain("Page 1 Content");

        await vm.PageOrganization.MovePageAsync(0, 2); // P1 → index 2 ⇒ order becomes [P2,P3,P1,P4]
        FirstPageText(vm).Should().Contain("Page 2 Content");
        vm.History.CanUndo.Should().BeTrue();

        await vm.History.UndoCommand.Execute();
        FirstPageText(vm).Should().Contain("Page 1 Content", "undo must restore the original page order");

        await vm.History.RedoCommand.Execute();
        FirstPageText(vm).Should().Contain("Page 2 Content", "redo must re-apply the reorder");

        window.Close();
        Cleanup(tempDir);
    }

    // ── Page rotate is a clean, exact inverse. ──────────────────────────────
    [FixedAvaloniaFact]
    public async Task PageRotate_UndoRestoresRotation()
    {
        var (sourcePath, _, tempDir) = MakePaths();
        TestPdfGenerator.CreateSimpleTextPdf(sourcePath, "Rotate me");

        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();

        await vm.LoadDocumentAsync(sourcePath);
        var before = vm.PdfCoreDocument!.GetPage(1).Rotation;

        await vm.PageOrganization.RotatePageRightCommand.Execute();
        vm.PdfCoreDocument!.GetPage(1).Rotation.Should().Be((before + 90) % 360);

        await vm.History.UndoCommand.Execute();
        vm.PdfCoreDocument!.GetPage(1).Rotation.Should().Be(before, "undo must restore the exact prior rotation");

        await vm.History.RedoCommand.Execute();
        vm.PdfCoreDocument!.GetPage(1).Rotation.Should().Be((before + 90) % 360);

        window.Close();
        Cleanup(tempDir);
    }

    // ── Page delete: undo re-inserts the captured page (RemoveAt keeps the
    //    object graph; Insert relinks that page, #2058), redo removes it again. This
    //    exercises CapturePages / ReinsertPagesAsync / RemovePagesInternalAsync,
    //    the same helpers the selected-delete path reuses.
    [FixedAvaloniaFact]
    public async Task PageDelete_UndoReinsertsPage_RedoRemovesItAgain()
    {
        var (sourcePath, _, tempDir) = MakePaths();
        TestPdfGenerator.CreateMultiPagePdf(sourcePath, pageCount: 4);

        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();

        await vm.LoadDocumentAsync(sourcePath);
        vm.CurrentPageIndex = 0; // remove page 1
        vm.TotalPages.Should().Be(4);
        FirstPageText(vm).Should().Contain("Page 1 Content");

        await vm.PageOrganization.RemovePagesCommand.Execute();
        vm.TotalPages.Should().Be(3);
        FirstPageText(vm).Should().Contain("Page 2 Content", "page 1 is gone; page 2 is now first");
        vm.History.CanUndo.Should().BeTrue();

        await vm.History.UndoCommand.Execute();
        vm.TotalPages.Should().Be(4, "undo must re-insert the removed page");
        FirstPageText(vm).Should().Contain("Page 1 Content", "the re-inserted page must carry its original content, at its original index");

        await vm.History.RedoCommand.Execute();
        vm.TotalPages.Should().Be(3, "redo must remove the page again");
        FirstPageText(vm).Should().Contain("Page 2 Content");

        window.Close();
        Cleanup(tempDir);
    }

    // ── #2058: Remove Page, Undo, Save keeps everything that pointed at the
    //    page: undo puts the page itself back, so the #2012 pre-save cut has
    //    nothing to cut. Removing it again, then Save, still cuts it. ──────────────────────────
    [FixedAvaloniaTheory]
    [InlineData(RemovedPageBackReference.Outline)]
    [InlineData(RemovedPageBackReference.StructureElement)]
    [InlineData(RemovedPageBackReference.AcroFormFieldKids)]
    public async Task PageDelete_Undo_Save_KeepsThePagesBookmarkTagsAndFields(RemovedPageBackReference back)
    {
        var (sourcePath, outputPath, tempDir) = MakePaths();
        File.WriteAllBytes(sourcePath, RemovedPageFixtures.Build(back, "1.7"));
        var redoPath = Path.Combine(tempDir, "redo.pdf");

        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();

        await vm.LoadDocumentAsync(sourcePath);
        vm.ContextMenuPageNumber = 2; // remove page 2, as the right-click menu does (#1817)
        await vm.PageOrganization.RemovePagesCommand.Execute();
        vm.TotalPages.Should().Be(2);
        vm.PdfCoreDocument!.GetPage(2).Text.Should().Contain(RemovedPageFixtures.KeptThree, "page 2 was the one removed");

        // Undo, redo, undo: the page goes back, out and back again before the save.
        await vm.History.UndoCommand.Execute();
        vm.TotalPages.Should().Be(3);
        await vm.History.RedoCommand.Execute();
        vm.TotalPages.Should().Be(2);
        await vm.History.UndoCommand.Execute();
        vm.TotalPages.Should().Be(3);
        await vm.SaveFileAsAsync(outputPath);

        var saved = File.ReadAllBytes(outputPath);
        foreach (var token in RemovedPageFixtures.RemovedTokens(back))
            SavedPdfLeakScanner.FindTerm(saved, token).Should().NotBeEmpty($"{back}: the restored page's {token} is in the file");
        using (var reopened = PdfDocument.Open(outputPath))
        {
            reopened.PageCount.Should().Be(3);
            var pageTwo = reopened.Pages[1].Reference!.ObjectNum;
            switch (back)
            {
                case RemovedPageBackReference.Outline:
                    PdfOutlineParser.Parse(reopened).Single().PageNumber.Should().Be(2, "the bookmark goes to page 2");
                    break;
                case RemovedPageBackReference.StructureElement:
                    var root = (PdfDictionary)reopened.Resolve(reopened.Catalog["StructTreeRoot"]);
                    var kids = ((PdfArray)reopened.Resolve(root["K"])).Select(k => (PdfDictionary)reopened.Resolve(k)).ToList();
                    kids.Should().HaveCount(3, "every page's element is in the tree");
                    kids.Select(e => (e.GetOptional("Pg") as PdfReference)?.ObjectNum).Should().Contain(pageTwo,
                        "page 2's element names page 2");
                    break;
                case RemovedPageBackReference.AcroFormFieldKids:
                    reopened.GetPage(2).GetFormFields().Should().ContainSingle(f => f.Value == RemovedPageFixtures.FieldValue,
                        "the field is in the form with its value");
                    break;
            }
        }

        // Removed again (a new edit after the save): the saved copy must not carry it.
        vm.ContextMenuPageNumber = 2;
        await vm.PageOrganization.RemovePagesCommand.Execute();
        vm.TotalPages.Should().Be(2);
        vm.PdfCoreDocument!.GetPage(1).Text.Should().Contain(RemovedPageFixtures.KeptOne, "page 2 was the one removed again");
        vm.PdfCoreDocument!.GetPage(2).Text.Should().Contain(RemovedPageFixtures.KeptThree, "page 2 was the one removed again");
        await vm.SaveFileAsAsync(redoPath);
        var removed = File.ReadAllBytes(redoPath);
        foreach (var token in RemovedPageFixtures.RemovedTokens(back))
            SavedPdfLeakScanner.FindTerm(removed, token).Should().BeEmpty($"{back}: the removed page's {token} must not be in the file");

        window.Close();
        Cleanup(tempDir);
    }

    // ── Opening a document clears any history from the previous document. ────
    [FixedAvaloniaFact]
    public async Task OpeningAnotherDocument_ClearsHistory()
    {
        var (sourcePath, _, tempDir) = MakePaths();
        var secondPath = Path.Combine(tempDir, "second.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(sourcePath, "First doc");
        TestPdfGenerator.CreateSimpleTextPdf(secondPath, "Second doc");

        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();

        await vm.LoadDocumentAsync(sourcePath);
        vm.Typewriter.OnTypewriterTextCreated(new PdfRectangle(72, 620, 300, 660), 1);
        vm.History.CanUndo.Should().BeTrue();

        await vm.LoadDocumentAsync(secondPath);
        vm.History.CanUndo.Should().BeFalse("opening a document must clear the previous document's history");
        vm.History.CanRedo.Should().BeFalse();

        window.Close();
        Cleanup(tempDir);
    }

    // ── The Cmd+Z / Cmd+Shift+Z gestures are wired on the macOS native menu. ─
    [FixedAvaloniaFact]
    public void MacNativeMenu_WiresCmdZAndCmdShiftZ_ToUndoRedo()
    {
        var vm = MainWindowViewModelTestFactory.Create();
        var menu = MacNativeMenuTestHost.Create(vm);

        var undo = FindItemByCommand(menu, vm.History.UndoCommand);
        undo.Should().NotBeNull("Undo must be on the native Edit menu");
        undo!.Gesture.Should().Be(new KeyGesture(Key.Z, KeyModifiers.Meta));

        var redo = FindItemByCommand(menu, vm.History.RedoCommand);
        redo.Should().NotBeNull("Redo must be on the native Edit menu");
        redo!.Gesture.Should().Be(new KeyGesture(Key.Z, KeyModifiers.Meta | KeyModifiers.Shift));
    }

    private static NativeMenuItem? FindItemByCommand(NativeMenu menu, System.Windows.Input.ICommand command)
    {
        foreach (var element in menu.Items)
        {
            if (element is NativeMenuItem item)
            {
                if (ReferenceEquals(item.Command, command))
                    return item;
                if (item.Menu != null)
                {
                    var found = FindItemByCommand(item.Menu, command);
                    if (found != null)
                        return found;
                }
            }
        }
        return null;
    }

    private static string FirstPageText(MainWindowViewModel vm) =>
        vm.PdfCoreDocument!.GetPage(1).Text;

    private static string AnnotationContents(MainWindowViewModel vm) =>
        string.Join("|", vm.PdfCoreDocument!.GetPage(1).GetAnnotations().Select(a => a.Contents ?? string.Empty));

    private static (string source, string output, string dir) MakePaths()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ExciseUndoRedoTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        return (Path.Combine(tempDir, "source.pdf"), Path.Combine(tempDir, "output.pdf"), tempDir);
    }

    private static void Cleanup(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        catch { }
    }
}
