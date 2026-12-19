using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    public async Task Placing_AddsARecordedNote_OpensItsCardOnThePage_AndDisarmsTheTool()
    {
        var s = CreateWithDocument();
        var raised = new List<string?>();
        s.Notes.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        var mediaBox = s.Document.GetPage(1).MediaBox.Normalize();

        // A click near the right edge: the card would hang off the page unless clamped.
        await s.Notes.PlaceStickyNoteAsync(1, mediaBox.Right - 10, 700);

        var note = TheNote(s.Document);
        note.Contents.Should().Be(StickyNoteActions.DefaultStickyNoteText);
        s.Host.Edits.Should().Be(1);
        s.Host.RecordedAdds.Should().HaveCount(1);
        s.Host.Disarms.Should().Be(1);
        raised.Should().Equal(nameof(StickyNoteActions.StickyNotePopup));

        var popup = s.Notes.StickyNotePopup!;
        popup.Rect.Should().Be(note.Rect);
        popup.DisplayRect.Right.Should().BeLessThanOrEqualTo(mediaBox.Right);
        (popup.DisplayRect.Right - popup.DisplayRect.Left).Should().Be(StickyNoteActions.DefaultStickyNoteCardWidth);
    }

    [FixedAvaloniaFact]
    public async Task ClickingAwayUnchanged_AddsNoUndoEntry_ButAChangedTextIsUndoable()
    {
        var s = CreateWithDocument();
        await s.Notes.PlaceStickyNoteAsync(1, 100, 700);

        s.Notes.CommitOpenStickyNotePopup();
        s.Notes.StickyNotePopup.Should().BeNull();
        s.History.CanUndo.Should().BeFalse("clicking away without typing is not an edit");

        s.Notes.ReopenStickyNote(1, TheNote(s.Document).Rect);
        s.Notes.StickyNotePopup!.Text = "  Call the client  ";
        s.Notes.CommitOpenStickyNotePopup();

        TheNote(s.Document).Contents.Should().Be("Call the client");
        s.History.UndoDescription.Should().Be("Edit sticky note");

        await s.History.UndoAsync();

        TheNote(s.Document).Contents.Should().Be(StickyNoteActions.DefaultStickyNoteText);
        s.Host.Adjustments.Should().Equal(-1);
    }

    [FixedAvaloniaFact]
    public async Task ABlankCard_CommitsTheDefaultText_AndAnOpenCardIsFlushedOpenBeforeASave()
    {
        var s = CreateWithDocument();
        s.Notes.FlushOpenStickyNotePopupBeforeSave().Should().BeFalse("no card is open");

        await s.Notes.PlaceStickyNoteAsync(1, 100, 700);
        s.Notes.StickyNotePopup!.Text = "   ";
        s.Notes.CommitOpenStickyNotePopup();
        TheNote(s.Document).Contents.Should().Be(StickyNoteActions.DefaultStickyNoteText);

        s.Notes.ReopenStickyNote(1, TheNote(s.Document).Rect);
        s.Notes.StickyNotePopup!.Text = "Typed, not clicked away";

        s.Notes.FlushOpenStickyNotePopupBeforeSave().Should().BeTrue();

        var note = TheNote(s.Document);
        note.Contents.Should().Be("Typed, not clicked away");
        note.IsOpen.Should().BeTrue("a note left open persists as open (#1788)");
    }
}
