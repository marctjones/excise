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
using Excise.Forms;
using Excise.Objects.Encryption;
using Excise.Objects.Primitives;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>
/// <see cref="FormFieldActions"/> against a fake host (#2150): the /P gate comes first, every
/// edit is counted and undoable, and undo rebuilds the view through the host. Filling and
/// authoring through the real viewer are pinned by <c>FormWorkflowTests</c>,
/// <c>FormAuthoringTests</c> and <c>FormAuthoringUndoTests</c>.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class FormFieldActionsTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"excise-formvm-{Guid.NewGuid():N}");

    public FormFieldActionsTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); }
        catch { }
    }

    private sealed class FakeHost : IFormFieldHost
    {
        public PdfDocument? PdfCoreDocument { get; set; }
        public int CurrentPageIndex { get; set; }
        public string OperationStatus { get; set; } = string.Empty;
        public Task DocumentReadyAsync() => Task.CompletedTask;
        public void JumpToPage(int pageIndex) => CurrentPageIndex = pageIndex;
        public string CurrentFilePath { get; set; } = string.Empty;
        public bool Permit { get; set; } = true;
        public List<DocumentAction> PermissionAsks { get; } = new();
        public int DirtyRaises { get; private set; }
        public int Refreshes { get; private set; }

        public bool EnsureDocumentPermission(DocumentAction action, string actionDescription)
        {
            PermissionAsks.Add(action);
            return Permit;
        }

        public string? RefusalToFill(PdfField field) => null;

        public void RaiseDirtyStateChanged() => DirtyRaises++;

        public Task RefreshKeepingReadingPositionAsync()
        {
            Refreshes++;
            return Task.CompletedTask;
        }

        public Task RefreshAfterContentChangeAsync()
        {
            Refreshes++;
            return Task.CompletedTask;
        }

        public Task RedrawPagesAsync()
        {
            Refreshes++;
            return Task.CompletedTask;
        }

        public void ReportFieldsChanged(IReadOnlyCollection<int>? pages) => ReportedPages.Add(pages);

        public List<IReadOnlyCollection<int>?> ReportedPages { get; } = new();

        public void RefreshXfaWarnings() { }

        public bool CanSaveFlattenedCopy { get; set; }
        public Task OpenSavedFileAsync(string path) => Task.CompletedTask;

        public void ReportCertificationRemovals(IReadOnlyList<string>? removals) { }
    }

    private sealed class RecordingPicker : IFilePicker
    {
        public int SaveRequests { get; private set; }

        public Task<IReadOnlyList<string>> OpenFilesAsync(OpenFilesRequest request) =>
            Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

        public Task<string?> SaveFileAsync(SaveFileRequest request)
        {
            SaveRequests++;
            return Task.FromResult<string?>(null);
        }

        public Task<string?> PickFolderAsync(string title) => Task.FromResult<string?>(null);
    }

    private sealed record Setup(
        FormFieldActions Forms, FakeHost Host, RecordingPicker Picker,
        DocumentStateManager FileState, EditHistoryService History);

    private Setup CreateWithDocument()
    {
        var path = Path.Combine(_tempDir, "plain.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(path, "No form here");
        var service = new PdfDocumentService(NullLogger<PdfDocumentService>.Instance);
        service.LoadDocument(path);

        var host = new FakeHost { PdfCoreDocument = service.GetCurrentDocument(), CurrentFilePath = path };
        var picker = new RecordingPicker();
        var fileState = new DocumentStateManager();
        var history = new EditHistoryService();
        var forms = new FormFieldActions(
            NullLogger.Instance, service, picker, new ToastService(), fileState, history,
            OutgoingCopyTestFactory.Create(service, new NullUserDialogService()), host);
        return new Setup(forms, host, picker, fileState, history);
    }

    private static readonly PdfRectangle FieldRect = new(100, 600, 300, 630);

    [FixedAvaloniaFact]
    public void DrawingAField_IsRefusedByTheGate_AndThenChangesNothing()
    {
        var s = CreateWithDocument();
        s.Host.Permit = false;

        s.Forms.OnFormFieldRectDrawn(FieldRect, pageNumber: 1);

        s.Host.PermissionAsks.Should().Equal(DocumentAction.CreateFormField);
        s.Forms.CurrentPageFormFields.Should().BeEmpty();
        s.FileState.FormFieldEditsCount.Should().Be(0);
        s.Host.DirtyRaises.Should().Be(0);
        s.History.CanUndo.Should().BeFalse();
    }

    [FixedAvaloniaFact]
    public async Task DrawingAField_AddsAnUndoableField_AndUndoRebuildsTheViewThroughTheHost()
    {
        var s = CreateWithDocument();
        var raised = new List<string?>();
        s.Forms.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        s.Forms.OnFormFieldRectDrawn(FieldRect, pageNumber: 1);

        s.Forms.CurrentPageFormFields.Select(f => f.FullName).Should().Equal("Text1");
        raised.Should().Contain(nameof(FormFieldActions.CurrentPageFormFields));
        s.FileState.FormFieldEditsCount.Should().Be(1);
        s.Host.DirtyRaises.Should().Be(1);

        await s.History.UndoAsync();

        s.Forms.CurrentPageFormFields.Should().BeEmpty();
        s.FileState.FormFieldEditsCount.Should().Be(0);
        s.Host.Refreshes.Should().Be(1);
    }

    [FixedAvaloniaFact]
    public void TheViewerDelegates_AreStable_AndTheEditGateAsksForFillForms()
    {
        var s = CreateWithDocument();

        s.Forms.FormFieldsForPage.Should().BeSameAs(s.Forms.FormFieldsForPage,
            "rebinding the provider would rebuild every page slot");
        s.Forms.FormFieldEditGate.Should().BeSameAs(s.Forms.FormFieldEditGate);

        s.Host.Permit = false;
        s.Forms.FormFieldEditGate().Should().BeFalse();
        s.Host.PermissionAsks.Should().Equal(DocumentAction.FillForms);
    }

    [FixedAvaloniaFact]
    public async Task EditingAField_IsCountedAndUndoable()
    {
        var s = CreateWithDocument();
        s.Forms.OnFormFieldRectDrawn(FieldRect, pageNumber: 1);
        var field = s.Forms.CurrentPageFormFields.Single();

        field.SetValue("typed");
        s.Forms.OnFormFieldEdited(field, "typed", oldValue: null);

        s.FileState.FormFieldEditsCount.Should().Be(2);
        s.History.UndoDescription.Should().Be("Edit field 'Text1'");

        await s.History.UndoAsync();

        field.Value.Should().BeNullOrEmpty();
        s.FileState.FormFieldEditsCount.Should().Be(1);
    }

    /// <summary>A value the field refuses leaves the step to redo, and the count, as they were.</summary>
    [FixedAvaloniaFact]
    public async Task ARedoTheFieldRefuses_IsNotCountedAsDone()
    {
        var s = CreateWithDocument();
        s.Forms.OnFormFieldRectDrawn(FieldRect, pageNumber: 1);
        var field = s.Forms.CurrentPageFormFields.Single();
        s.Forms.OnFormFieldEdited(field, "\u4e2d\u6587", oldValue: null); // its font has no Chinese
        await s.History.UndoAsync();
        s.FileState.FormFieldEditsCount.Should().Be(1);

        await s.History.Invoking(h => h.RedoAsync()).Should().ThrowAsync<ArgumentException>();

        s.History.RedoDescription.Should().Be("Edit field 'Text1'");
        s.FileState.FormFieldEditsCount.Should().Be(1);
    }

    [FixedAvaloniaFact]
    public async Task FlattenedCopy_OfAPdfWithoutFields_AsksForNothing()
    {
        var s = CreateWithDocument();

        await s.Forms.SaveFlattenedFormCopyAsync();

        s.Picker.SaveRequests.Should().Be(0);
    }
}
