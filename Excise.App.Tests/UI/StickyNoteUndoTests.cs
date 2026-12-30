using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using AwesomeAssertions;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.ReferenceTools;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// Sticky-note text edits and card moves are undoable (#1810). A note's text is not page text, so
/// the independent reader is qpdf's JSON dump of the SAVED file, not excise's own parser.
/// </summary>
[Collection("AvaloniaTests")]
public class StickyNoteUndoTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"excise-noteundo-{Guid.NewGuid():N}");
    public StickyNoteUndoTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static string QpdfJson(string pdf)
    {
        var psi = new ProcessStartInfo("qpdf", $"--json=2 \"{pdf}\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        using var process = Process.Start(psi)!;
        // #1068/#1516: drain both pipes concurrently and bound the wait.
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(30000))
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException("qpdf did not exit within 30s (#1516).");
        }
        _ = stderr.GetAwaiter().GetResult();
        return stdout.GetAwaiter().GetResult();
    }

    /// <summary>The /Rect of every /Popup annotation in the qpdf JSON.</summary>
    private static double[][] PopupRects(string json)
    {
        var found = new System.Collections.Generic.List<double[]>();
        void Walk(JsonElement e)
        {
            if (e.ValueKind == JsonValueKind.Object)
            {
                if (e.TryGetProperty("/Subtype", out var st) && st.GetString() == "/Popup" &&
                    e.TryGetProperty("/Rect", out var rect) && rect.ValueKind == JsonValueKind.Array)
                    found.Add(rect.EnumerateArray().Select(x => x.GetDouble()).ToArray());
                foreach (var p in e.EnumerateObject()) Walk(p.Value);
            }
            else if (e.ValueKind == JsonValueKind.Array)
                foreach (var x in e.EnumerateArray()) Walk(x);
        }
        using var doc = JsonDocument.Parse(json);
        Walk(doc.RootElement);
        return found.ToArray();
    }

    private async Task<(MainWindowViewModel Vm, MainWindow Window)> OpenWithNoteAsync(string firstText)
    {
        var path = Path.Combine(_dir, "doc.pdf");
        TestPdfGenerator.CreateMultiPagePdf(path, pageCount: 1);
        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1000, Height = 700 };
        window.Show();
        await vm.LoadDocumentAsync(path);

        await vm.StickyNotes.PlaceStickyNoteAsync(1, 100, 700);
        vm.StickyNotes.StickyNotePopup.Should().NotBeNull("placing a note opens its card for typing");
        vm.StickyNotes.StickyNotePopup!.Text = firstText;
        vm.StickyNotes.CommitOpenStickyNotePopup();
        for (var i = 0; i < 40 && vm.StickyNotes.StickyNotePopup != null; i++) await Task.Delay(50);
        return (vm, window);
    }

    private static void RequireQpdf() => Excise.TestSupport.OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task EditingANotesText_CanBeUndone_AndTheSavedFileFollows()
    {
        RequireQpdf();
        var (vm, window) = await OpenWithNoteAsync("FIRSTTEXT");
        // #2455: a new card writes its note once, with the typed text: one add, no separate edit.
        vm.History.UndoMenuHeader.Should().Be("_Undo Add sticky note");

        await vm.History.UndoCommand.Execute();

        var saved = Path.Combine(_dir, "undone.pdf");
        await vm.SaveFileAsAsync(saved);
        QpdfJson(saved).Should().NotContain("FIRSTTEXT", "the undone text must not reach the saved file");
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task EditingANotesText_UndoThenRedo_RestoresTheEdit()
    {
        RequireQpdf();
        var (vm, window) = await OpenWithNoteAsync("SECONDTEXT");

        await vm.History.UndoCommand.Execute();
        await vm.History.RedoCommand.Execute();

        var saved = Path.Combine(_dir, "redone.pdf");
        await vm.SaveFileAsAsync(saved);
        QpdfJson(saved).Should().Contain("SECONDTEXT");
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task MovingANote_CanBeUndone_AndTheSavedIconAndPopupRectsAreBack()
    {
        RequireQpdf();
        var (vm, window) = await OpenWithNoteAsync("MOVEME");
        var note = vm.PdfCoreDocument!.GetPage(1).GetAnnotations().Single(a => a.Subtype == PdfAnnotationSubtype.Text);
        var original = note.PopupRect!.Value;
        var iconRect = note.Rect;

        // #2455: a drag on the icon moves the note and its card together.
        var movedIcon = new PdfRectangle(iconRect.Left + 150, iconRect.Bottom - 100, iconRect.Right + 150, iconRect.Top - 100);
        var moved = new PdfRectangle(original.Left + 150, original.Bottom - 100, original.Right + 150, original.Top - 100);
        await vm.StickyNotes.MoveStickyNoteAsync(1, iconRect, movedIcon, moved);
        vm.History.UndoMenuHeader.Should().Be("_Undo Move sticky note");
        var after = vm.PdfCoreDocument!.GetPage(1).GetAnnotations().Single(a => a.Subtype == PdfAnnotationSubtype.Text);
        after.Rect.Left.Should().BeApproximately(movedIcon.Left, 0.01, "the note itself moved");
        after.PopupRect!.Value.Left.Should().BeApproximately(moved.Left, 0.01, "its card moved with it");

        await vm.History.UndoCommand.Execute();

        var saved = Path.Combine(_dir, "moved-undone.pdf");
        await vm.SaveFileAsAsync(saved);
        var rects = PopupRects(QpdfJson(saved));
        rects.Should().ContainSingle("one note, one linked popup");
        rects[0][0].Should().BeApproximately(original.Left, 0.01);
        rects[0][1].Should().BeApproximately(original.Bottom, 0.01);
        rects[0][2].Should().BeApproximately(original.Right, 0.01);
        rects[0][3].Should().BeApproximately(original.Top, 0.01);
        using var reopened = PdfDocument.Open(saved);
        var back = reopened.GetPage(1).GetAnnotations().Single(a => a.Subtype == PdfAnnotationSubtype.Text);
        back.Rect.Left.Should().BeApproximately(iconRect.Left, 0.01, "undo puts the note back too");
        back.Rect.Top.Should().BeApproximately(iconRect.Top, 0.01);
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task ALockedNote_DoesNotMove()
    {
        var (vm, window) = await OpenWithNoteAsync("LOCKED");
        var note = vm.PdfCoreDocument!.GetPage(1).GetAnnotations().Single(a => a.Subtype == PdfAnnotationSubtype.Text);
        note.RawDictionary.SetInt("F", (int)(PdfAnnotationFlags.Print | PdfAnnotationFlags.Locked));
        var iconRect = note.Rect;
        var popupRect = note.PopupRect!.Value;

        var movedIcon = new PdfRectangle(iconRect.Left + 50, iconRect.Bottom, iconRect.Right + 50, iconRect.Top);
        var movedPopup = new PdfRectangle(popupRect.Left + 50, popupRect.Bottom, popupRect.Right + 50, popupRect.Top);
        await vm.StickyNotes.MoveStickyNoteAsync(1, iconRect, movedIcon, movedPopup);

        var after = vm.PdfCoreDocument!.GetPage(1).GetAnnotations().Single(a => a.Subtype == PdfAnnotationSubtype.Text);
        after.Rect.Should().Be(iconRect, "§12.5.3: a Locked annotation's position cannot change (#2508)");
        after.PopupRect.Should().Be(popupRect, "nor its card's");
        vm.History.UndoMenuHeader.Should().NotBe("_Undo Move sticky note");
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task ANoteWithLockedContents_OpensReadOnly_AndKeepsItsText()
    {
        var (vm, window) = await OpenWithNoteAsync("KEEPME");
        var note = vm.PdfCoreDocument!.GetPage(1).GetAnnotations().Single(a => a.Subtype == PdfAnnotationSubtype.Text);
        note.RawDictionary.SetInt("F", (int)(PdfAnnotationFlags.Print | PdfAnnotationFlags.LockedContents));

        vm.StickyNotes.ReopenStickyNote(1, note.Rect);
        vm.StickyNotes.StickyNotePopup!.IsReadOnly.Should().BeTrue("§12.5.3: LockedContents keeps the text from changing (#2508)");
        vm.StickyNotes.StickyNotePopup.Text = "CHANGED";
        vm.StickyNotes.CommitOpenStickyNotePopup();
        for (var i = 0; i < 40 && vm.StickyNotes.StickyNotePopup != null; i++) await Task.Delay(50);

        vm.PdfCoreDocument!.GetPage(1).GetAnnotations().Single(a => a.Subtype == PdfAnnotationSubtype.Text)
            .Contents.Should().Be("KEEPME");
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task ClickingAwayWithoutChangingTheText_AddsNoUndoEntry()
    {
        var (vm, window) = await OpenWithNoteAsync("UNCHANGED");   // history: add note (#2455: with its text)
        var note = vm.PdfCoreDocument!.GetPage(1).GetAnnotations().Single(a => a.Subtype == PdfAnnotationSubtype.Text);

        vm.StickyNotes.ReopenStickyNote(1, note.Rect);
        vm.StickyNotes.StickyNotePopup.Should().NotBeNull();
        vm.StickyNotes.CommitOpenStickyNotePopup();                           // collapse with the SAME text
        for (var i = 0; i < 40 && vm.StickyNotes.StickyNotePopup != null; i++) await Task.Delay(50);

        // Count entries by popping them: an extra "Edit sticky note" has the same label as the real
        // one, so comparing the menu header could never see it.
        var entries = 0;
        while (vm.History.CanUndo && entries < 10)
        {
            await vm.History.UndoCommand.Execute();
            entries++;
        }
        entries.Should().Be(1, "the note's add; a collapse with unchanged text is not an edit");
        window.Close();
    }

    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task OpeningAndClosingASavedNote_LeavesTheDocumentClean()
    {
        // #2524: opening a note to read it marked the document Edited, with nothing to undo, and
        // Quit asked to save "1 annotation edit".
        var (vm, window) = await OpenWithNoteAsync("READ ME");
        var saved = Path.Combine(_dir, "with-note.pdf");
        await vm.SaveFileAsAsync(saved);
        window.Close();

        var reader = MainWindowViewModelTestFactory.Create();
        var readerWindow = new MainWindow { DataContext = reader, Width = 1000, Height = 700 };
        readerWindow.Show();
        try
        {
            await reader.LoadDocumentAsync(saved);
            reader.FileState.HasUnsavedChanges.Should().BeFalse();
            var note = reader.PdfCoreDocument!.GetPage(1).GetAnnotations().Single(a => a.Subtype == PdfAnnotationSubtype.Text);

            reader.StickyNotes.ReopenStickyNote(1, note.Rect);
            reader.StickyNotes.StickyNotePopup.Should().NotBeNull();
            reader.StickyNotes.CommitOpenStickyNotePopup();
            for (var i = 0; i < 40 && reader.StickyNotes.StickyNotePopup != null; i++) await Task.Delay(50);

            reader.FileState.AnnotationEditsCount.Should().Be(0, "reading a note is not an edit");
            reader.FileState.HasUnsavedChanges.Should().BeFalse("Quit must not ask to save a note that was only read");
            reader.History.CanUndo.Should().BeFalse();
        }
        finally
        {
            readerWindow.Close();
        }
    }
}
