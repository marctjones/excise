using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Encryption;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>
/// <see cref="StickyNoteActions"/> against a fake host (#2150): the /P gate comes first, a
/// placed note is recorded for undo and disarms the tool, the card stays on the page, and only
/// a real text change adds an undo entry. Placing, editing and moving through the real window
/// are pinned by <c>StickyNotePopupWorkflowTests</c> and <c>StickyNoteUndoTests</c>.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class StickyNoteActionsTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"excise-stickyvm-{Guid.NewGuid():N}");

    public StickyNoteActionsTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); }
        catch { }
    }

    private sealed class FakeHost : IAnnotationHost
    {
        public PdfDocument? PdfCoreDocument { get; set; }
        public int CurrentPageIndex => 0;
        public string SelectedText => string.Empty;
        public PdfPageRect? CurrentTextSelectionPageArea => null;
        public IReadOnlyList<PdfRectangle> CurrentTextSelectionLineRectangles => Array.Empty<PdfRectangle>();
        public bool Permit { get; set; } = true;
        public List<DocumentAction> PermissionAsks { get; } = new();
        public int Edits { get; private set; }
        public List<string> RecordedAdds { get; } = new();
        public List<int> Adjustments { get; } = new();
        public int Refreshes { get; private set; }
        public int Disarms { get; private set; }

        public bool EnsureDocumentPermission(DocumentAction action, string actionDescription)
        {
            PermissionAsks.Add(action);
            return Permit;
        }

        public void MarkAnnotationEdited() => Edits++;

        public void RecordAnnotationAdd(string description, int pageNumber, PdfAnnotation added, Func<PdfAnnotation> reAdd) =>
            RecordedAdds.Add(description);

        public void AdjustAnnotationBookkeeping(int delta) => Adjustments.Add(delta);

        public Task RefreshAfterDocumentMutationAsync()
        {
            Refreshes++;
            return Task.CompletedTask;
        }

        public void RefreshRedactAnnotationCount() { }

        public void DisarmStickyNoteTool() => Disarms++;
    }

    private sealed record Setup(StickyNoteActions Notes, FakeHost Host, PdfDocument Document, EditHistoryService History);

    private Setup CreateWithDocument()
    {
        var path = Path.Combine(_tempDir, "plain.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(path, "A page to annotate");
        var service = new PdfDocumentService(NullLogger<PdfDocumentService>.Instance);
        service.LoadDocument(path);
        var document = service.GetCurrentDocument()!;

        var host = new FakeHost { PdfCoreDocument = document };
        var history = new EditHistoryService();
        var workflow = new AnnotationWorkflowService(service, NullLogger<AnnotationWorkflowService>.Instance);
        var notes = new StickyNoteActions(NullLogger.Instance, service, workflow, new ToastService(), history, host);
        return new Setup(notes, host, document, history);
    }

    private static PdfAnnotation TheNote(PdfDocument document) =>
        document.GetPage(1).GetAnnotations().Single(a => a.Subtype == PdfAnnotationSubtype.Text);

    [FixedAvaloniaFact]
    public async Task Placing_IsRefusedByTheGate_AndThenAddsNothingAndKeepsTheTool()
    {
        var s = CreateWithDocument();
        s.Host.Permit = false;

        await s.Notes.PlaceStickyNoteAsync(1, 100, 700);

        s.Host.PermissionAsks.Should().Equal(DocumentAction.Annotate);
        s.Document.GetPage(1).GetAnnotations().Should().BeEmpty();
        s.Notes.StickyNotePopup.Should().BeNull();
        s.Host.Edits.Should().Be(0);
        s.Host.Disarms.Should().Be(0);
    }

    [FixedAvaloniaFact]
    public async Task Placing_OpensAnEmptyCardOnThePage_AndDisarmsTheTool_ButWritesNothingYet()
    {
        var s = CreateWithDocument();
        var raised = new List<string?>();
        s.Notes.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        var mediaBox = s.Document.GetPage(1).MediaBox.Normalize();

        // A click near the right edge: the card would hang off the page unless clamped.
        await s.Notes.PlaceStickyNoteAsync(1, mediaBox.Right - 10, 700);

        s.Document.GetPage(1).GetAnnotations().Should().BeEmpty("#2455: the note is written when typing ends");
        s.Host.Edits.Should().Be(0);
        s.Host.Disarms.Should().Be(1);
        raised.Should().Equal(nameof(StickyNoteActions.StickyNotePopup));

        var popup = s.Notes.StickyNotePopup!;
        popup.Text.Should().BeEmpty("#2455: a new note starts empty, not with placeholder text");
        popup.IsNew.Should().BeTrue();
        popup.DisplayRect.Right.Should().BeLessThanOrEqualTo(mediaBox.Right);
        (popup.DisplayRect.Right - popup.DisplayRect.Left).Should().Be(StickyNoteActions.DefaultStickyNoteCardWidth);
    }

    [FixedAvaloniaFact]
    public async Task ANewCardClosedEmpty_LeavesNoNote()
    {
        var s = CreateWithDocument();
        await s.Notes.PlaceStickyNoteAsync(1, 100, 700);
        s.Notes.StickyNotePopup!.Text = "   ";

        await s.Notes.CommitOpenStickyNotePopupAsync();

        s.Notes.StickyNotePopup.Should().BeNull();
        s.Document.GetPage(1).GetAnnotations().Should().BeEmpty();
        s.Host.Edits.Should().Be(0);
        s.History.CanUndo.Should().BeFalse();
    }

    [FixedAvaloniaFact]
    public async Task ANewCardClosedWithText_AddsOneRecordedNote_AtTheClickWithItsCard()
    {
        var s = CreateWithDocument();
        await s.Notes.PlaceStickyNoteAsync(1, 100, 700);
        var popup = s.Notes.StickyNotePopup!;
        popup.Text = "  Call the client  ";

        await s.Notes.CommitOpenStickyNotePopupAsync();
        // The click-away that follows an Escape must not write a second note.
        await popup.CommitCommand.Execute();

        var note = TheNote(s.Document);
        note.Contents.Should().Be("Call the client");
        note.Rect.Should().Be(popup.Rect);
        note.PopupRect.Should().Be(popup.DisplayRect);
        note.IsOpen.Should().BeFalse();
        s.Host.Edits.Should().Be(1);
        s.Host.RecordedAdds.Should().Equal("Add sticky note");
    }

    [FixedAvaloniaFact]
    public async Task ClickingAwayUnchanged_AddsNoUndoEntry_ButAChangedTextIsUndoable()
    {
        var s = CreateWithDocument();
        await s.Notes.PlaceStickyNoteAsync(1, 100, 700);
        s.Notes.StickyNotePopup!.Text = "First";
        await s.Notes.CommitOpenStickyNotePopupAsync();

        s.Notes.ReopenStickyNote(1, TheNote(s.Document).Rect);
        s.Notes.StickyNotePopup!.IsNew.Should().BeFalse();
        await s.Notes.CommitOpenStickyNotePopupAsync();
        s.History.CanUndo.Should().BeFalse("clicking away without typing is not an edit");

        s.Notes.ReopenStickyNote(1, TheNote(s.Document).Rect);
        s.Notes.StickyNotePopup!.Text = "  Call the client  ";
        await s.Notes.CommitOpenStickyNotePopupAsync();

        TheNote(s.Document).Contents.Should().Be("Call the client");
        s.History.UndoDescription.Should().Be("Edit sticky note");

        await s.History.UndoAsync();

        TheNote(s.Document).Contents.Should().Be("First");
        s.Host.Adjustments.Should().Equal(-1);
    }

    [FixedAvaloniaFact]
    public async Task AnExistingNoteCleared_KeepsItsText_AndAnOpenCardIsFlushedOpenBeforeASave()
    {
        var s = CreateWithDocument();
        s.Notes.FlushOpenStickyNotePopupBeforeSave().Should().BeFalse("no card is open");

        await s.Notes.PlaceStickyNoteAsync(1, 100, 700);
        s.Notes.StickyNotePopup!.Text = "Keep me";
        await s.Notes.CommitOpenStickyNotePopupAsync();

        s.Notes.ReopenStickyNote(1, TheNote(s.Document).Rect);
        s.Notes.StickyNotePopup!.Text = "   ";
        await s.Notes.CommitOpenStickyNotePopupAsync();
        TheNote(s.Document).Contents.Should().Be("Keep me", "clearing a note is not deleting it");

        s.Notes.ReopenStickyNote(1, TheNote(s.Document).Rect);
        s.Notes.StickyNotePopup!.Text = "Typed, not clicked away";

        s.Notes.FlushOpenStickyNotePopupBeforeSave().Should().BeTrue();

        var note = TheNote(s.Document);
        note.Contents.Should().Be("Typed, not clicked away");
        note.IsOpen.Should().BeTrue("a note left open persists as open (#1788)");
    }

    [FixedAvaloniaFact]
    public async Task ANewCardFlushedBeforeASave_BecomesTheNote_AndClosingItLaterAddsNoSecond()
    {
        var s = CreateWithDocument();
        await s.Notes.PlaceStickyNoteAsync(1, 100, 700);
        s.Notes.StickyNotePopup!.Text = "Saved while typing";

        s.Notes.FlushOpenStickyNotePopupBeforeSave().Should().BeTrue();

        TheNote(s.Document).Contents.Should().Be("Saved while typing");
        TheNote(s.Document).IsOpen.Should().BeTrue();
        s.Notes.StickyNotePopup!.IsNew.Should().BeFalse();

        s.Notes.StickyNotePopup!.Text = "Saved while typing, then more";
        await s.Notes.CommitOpenStickyNotePopupAsync();

        TheNote(s.Document).Contents.Should().Be("Saved while typing, then more");
        TheNote(s.Document).IsOpen.Should().BeFalse();
    }

    [Theory]
    [InlineData("note", "note", true)]
    [InlineData("note\r\nline 2", "note\nline 2", true)]
    [InlineData("note\rline 2 ", "note\nline 2", true)]
    [InlineData("note", "note!", false)]
    public void SameNoteText_IgnoresTrimAndLineEnds(string stored, string typed, bool same) =>
        // #2524: a card closed without a change must not count as an edit.
        Assert.Equal(same, StickyNoteActions.SameNoteText(stored, typed));
}
