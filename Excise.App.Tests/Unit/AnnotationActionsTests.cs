using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.Core.Document;
using Excise.Objects.Encryption;
using Excise.Objects.Primitives;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>
/// <see cref="AnnotationActions"/> against a fake host (#2150): the /P gate comes first, the
/// kind the window passes in is the kind added, every add is counted and recorded for undo, and
/// a delete is undoable. Authoring through the real window, including the viewer mirror, is
/// pinned by <c>TextMarkupAnnotationCommandTests</c>, <c>ShapeAnnotationModeWorkflowTests</c>
/// and <c>AnnotationContextMenuTests</c>.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class AnnotationActionsTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"excise-annotvm-{Guid.NewGuid():N}");

    public AnnotationActionsTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); }
        catch { }
    }

    private sealed class FakeHost : IAnnotationHost
    {
        public PdfDocument? PdfCoreDocument { get; set; }
        public int CurrentPageIndex { get; set; }
        public string SelectedText { get; set; } = string.Empty;
        public PdfPageRect? CurrentTextSelectionPageArea { get; set; }
        public IReadOnlyList<PdfRectangle> CurrentTextSelectionLineRectangles { get; set; } = Array.Empty<PdfRectangle>();
        public bool Permit { get; set; } = true;
        public List<DocumentAction> PermissionAsks { get; } = new();
        public int Edits { get; private set; }
        public List<string> RecordedAdds { get; } = new();
        public List<int> Adjustments { get; } = new();
        public int Refreshes { get; private set; }
        public List<int?> ChangedPages { get; } = new();

        public bool EnsureDocumentPermission(DocumentAction action, string actionDescription)
        {
            PermissionAsks.Add(action);
            return Permit;
        }

        public void MarkAnnotationEdited(int pageNumber) => Edits++;

        public void RecordAnnotationAdd(string description, int pageNumber, PdfAnnotation added, Func<PdfAnnotation> reAdd) =>
            RecordedAdds.Add(description);

        public void AdjustAnnotationBookkeeping(int delta, int? pageNumber)
        {
            Adjustments.Add(delta);
            ChangedPages.Add(pageNumber);
        }

        public Task RefreshViewerAsync()
        {
            Refreshes++;
            return Task.CompletedTask;
        }

        public void DisarmStickyNoteTool() { }
    }

    private sealed class RecordingDialogs : IUserDialogService
    {
        public List<string> Messages { get; } = new();

        public Task ShowMessageAsync(string title, string message)
        {
            Messages.Add(title);
            return Task.CompletedTask;
        }
    }

    private sealed class NoPicker : IFilePicker
    {
        public Task<IReadOnlyList<string>> OpenFilesAsync(OpenFilesRequest request) =>
            Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

        public Task<string?> SaveFileAsync(SaveFileRequest request) => Task.FromResult<string?>(null);

        public Task<string?> PickFolderAsync(string title) => Task.FromResult<string?>(null);
    }

    private sealed record Setup(
        AnnotationActions Annotations, FakeHost Host, RecordingDialogs Dialogs, PdfDocument Document,
        EditHistoryService History, List<string> Toasts);

    private Setup CreateWithDocument()
    {
        var path = Path.Combine(_tempDir, "plain.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(path, "A page to annotate");
        var service = new PdfDocumentService(NullLogger<PdfDocumentService>.Instance);
        service.LoadDocument(path);
        var document = service.GetCurrentDocument()!;

        var host = new FakeHost { PdfCoreDocument = document };
        var dialogs = new RecordingDialogs();
        var history = new EditHistoryService();
        var workflow = new AnnotationWorkflowService(service, NullLogger<AnnotationWorkflowService>.Instance);
        var toasts = new List<string>();
        var toastService = new ToastService();
        toastService.ToastRequested += (_, e) => toasts.Add(e.Message);
        var annotations = new AnnotationActions(
            NullLogger.Instance, service, workflow, new NoPicker(), dialogs, toastService, history, host);
        return new Setup(annotations, host, dialogs, document, history, toasts);
    }

    private static readonly PdfRectangle Box = new(100, 500, 250, 600);

    private static IReadOnlyList<PdfAnnotation> Annots(PdfDocument document) => document.GetPage(1).GetAnnotations();

    [FixedAvaloniaFact]
    public async Task ADrawnShape_IsRefusedByTheGate_AndThenAddsNothing()
    {
        var s = CreateWithDocument();
        s.Host.Permit = false;

        await s.Annotations.OnShapeAnnotationRectDrawnAsync(Box, 1, ShapeAnnotationKind.Square, stagedStampName: null);

        s.Host.PermissionAsks.Should().Equal(DocumentAction.Annotate);
        Annots(s.Document).Should().BeEmpty();
        s.Host.Edits.Should().Be(0);
        s.Host.RecordedAdds.Should().BeEmpty();
    }

    [FixedAvaloniaFact]
    public async Task ADrawnShape_BecomesTheKindPassedIn_CountedAndRecordedOnce()
    {
        var s = CreateWithDocument();

        await s.Annotations.OnShapeAnnotationRectDrawnAsync(Box, 1, ShapeAnnotationKind.Circle, stagedStampName: null);

        Annots(s.Document).Should().ContainSingle().Which.Subtype.Should().Be(PdfAnnotationSubtype.Circle);
        s.Host.Edits.Should().Be(1);
        s.Host.RecordedAdds.Should().HaveCount(1);
    }

    [FixedAvaloniaFact]
    public async Task AStampWithNoStagedName_AddsNothing_AndAStagedNameIsTheStampsName()
    {
        var s = CreateWithDocument();

        await s.Annotations.OnShapeAnnotationRectDrawnAsync(Box, 1, ShapeAnnotationKind.Stamp, stagedStampName: null);
        Annots(s.Document).Should().BeEmpty();

        await s.Annotations.OnShapeAnnotationRectDrawnAsync(Box, 1, ShapeAnnotationKind.Stamp, "Approved");

        Annots(s.Document).Should().ContainSingle().Which.Subtype.Should().Be(PdfAnnotationSubtype.Stamp);
    }

    [FixedAvaloniaFact]
    public async Task AStroke_BecomesThePathKindPassedIn()
    {
        var s = CreateWithDocument();
        var stroke = new List<IReadOnlyList<(double X, double Y)>> { new[] { (100.0, 500.0), (200.0, 560.0) } };

        await s.Annotations.OnAnnotationPathDrawnAsync(stroke, 1, PathAnnotationKind.Line);

        Annots(s.Document).Should().ContainSingle().Which.Subtype.Should().Be(PdfAnnotationSubtype.Line);
        s.Host.RecordedAdds.Should().HaveCount(1);
    }

    [FixedAvaloniaFact]
    public async Task HighlightWithNoSelection_SaysSo_AndAddsNothing()
    {
        var s = CreateWithDocument();

        await s.Annotations.AddHighlightAnnotationFromSelectionAsync();

        s.Toasts.Should().Equal("Select text before adding a highlight.");
        s.Dialogs.Messages.Should().BeEmpty("a toast says so, not a dialog (#2459)");
        Annots(s.Document).Should().BeEmpty();
        s.Host.Edits.Should().Be(0);
    }

    [FixedAvaloniaFact]
    public async Task ADelete_IsCountedAndUndoable_AndSaysWhichPageChanged()
    {
        var s = CreateWithDocument();
        await s.Annotations.OnShapeAnnotationRectDrawnAsync(Box, 1, ShapeAnnotationKind.Square, stagedStampName: null);
        var square = Annots(s.Document).Single();

        await s.Annotations.DeleteAnnotationAsync(1, square);

        Annots(s.Document).Should().BeEmpty();
        s.Host.Adjustments.Should().Equal(1);
        s.Host.ChangedPages.Should().Equal(1);
        s.History.UndoDescription.Should().Be("Delete annotation");

        await s.History.UndoAsync();

        Annots(s.Document).Should().ContainSingle().Which.Subtype.Should().Be(PdfAnnotationSubtype.Square);
        s.Host.Adjustments.Should().Equal(1, -1);
    }

    /// <summary>
    /// ISO 32000-2 §12.5.3 Table 167, Locked: a conforming reader shall not let the annotation be
    /// deleted or its properties, position and size included, be changed.
    /// </summary>
    [FixedAvaloniaFact]
    public async Task ALockedAnnotation_IsNotDeleted()
    {
        var s = CreateWithDocument();
        await s.Annotations.OnShapeAnnotationRectDrawnAsync(Box, 1, ShapeAnnotationKind.Square, stagedStampName: null);
        var square = Annots(s.Document).Single();
        square.RawDictionary.SetInt("F", (int)(PdfAnnotationFlags.Print | PdfAnnotationFlags.Locked));

        await s.Annotations.DeleteAnnotationAsync(1, square);

        Annots(s.Document).Should().ContainSingle("a Locked annotation cannot be deleted");
        s.History.UndoDescription.Should().NotBe("Delete annotation");
    }

    [FixedAvaloniaFact]
    public async Task ToggleLock_LocksThenUnlocks_AndEachIsOneUndoStep()
    {
        var s = CreateWithDocument();
        await s.Annotations.OnShapeAnnotationRectDrawnAsync(Box, 1, ShapeAnnotationKind.Square, stagedStampName: null);
        var square = Annots(s.Document).Single();

        await s.Annotations.ToggleAnnotationLockAsync(1, square);
        square.IsLocked.Should().BeTrue();
        square.IsContentsLocked.Should().BeTrue();
        s.History.UndoDescription.Should().Be("Lock annotation");

        await s.Annotations.DeleteAnnotationAsync(1, square);
        Annots(s.Document).Should().ContainSingle("a locked annotation is not deleted");

        await s.Annotations.ToggleAnnotationLockAsync(1, square);
        square.IsLocked.Should().BeFalse();
        s.History.UndoDescription.Should().Be("Unlock annotation");

        await s.History.UndoAsync();
        square.IsLocked.Should().BeTrue("undo puts the lock back");
        s.Host.Adjustments.Should().Equal(1, 1, -1);
    }
}
