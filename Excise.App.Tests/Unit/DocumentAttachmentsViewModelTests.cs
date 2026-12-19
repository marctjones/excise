using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.Core.Document;
using Excise.Core.Encryption;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>
/// <see cref="DocumentAttachmentsViewModel"/> against a fake host (#2150): what it asks of the
/// window, and in which order. That a strip really removes the bytes is pinned end to end, with
/// qpdf, by <c>AttachmentsPanelTests</c>.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class DocumentAttachmentsViewModelTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"excise-attvm-{Guid.NewGuid():N}");

    public DocumentAttachmentsViewModelTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); }
        catch { }
    }

    private sealed class FakeHost : IDocumentAttachmentsHost
    {
        public int CurrentPageIndex { get; set; }
        public bool Permit { get; set; } = true;
        public List<DocumentAction> PermissionAsks { get; } = new();
        public int FolderPicks { get; private set; }
        public int DirtyRaises { get; private set; }

        public bool EnsureDocumentPermission(DocumentAction action, string actionDescription)
        {
            PermissionAsks.Add(action);
            return Permit;
        }

        public Task<string?> PickFolderAsync(string title)
        {
            FolderPicks++;
            return Task.FromResult<string?>(null); // the user cancels
        }

        public void RaiseDirtyStateChanged() => DirtyRaises++;
    }

    private sealed class NoDialogs : IUserDialogService
    {
        public List<string> Messages { get; } = new();

        public Task ShowMessageAsync(string title, string message)
        {
            Messages.Add(message);
            return Task.CompletedTask;
        }

        public Task<bool> ShowConfirmAsync(string title, string message) => Task.FromResult(false);
    }

    private sealed class NoPicker : IFilePicker
    {
        public Task<IReadOnlyList<string>> OpenFilesAsync(OpenFilesRequest request) =>
            Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

        public Task<string?> SaveFileAsync(SaveFileRequest request) => Task.FromResult<string?>(null);

        public Task<string?> PickFolderAsync(string title) => Task.FromResult<string?>(null);
    }

    private sealed record Setup(
        DocumentAttachmentsViewModel Pane, FakeHost Host, NoDialogs Dialogs,
        DocumentStateManager FileState, EditHistoryService History);

    private static Setup Create(PdfDocumentService documentService)
    {
        var host = new FakeHost();
        var dialogs = new NoDialogs();
        var fileState = new DocumentStateManager();
        var history = new EditHistoryService();
        var pane = new DocumentAttachmentsViewModel(
            NullLogger.Instance, documentService, new NoPicker(), dialogs, new ToastService(),
            fileState, history, host);
        return new Setup(pane, host, dialogs, fileState, history);
    }

    /// <summary>A three-page PDF with one document-level attachment.</summary>
    private PdfDocumentService LoadedWithAttachment()
    {
        var basePath = Path.Combine(_tempDir, "base.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(basePath, pageCount: 3);
        var path = Path.Combine(_tempDir, "with-attachment.pdf");
        using (var document = PdfDocument.Open(basePath))
        {
            document.AddEmbeddedFile("invoice.xml", Encoding.UTF8.GetBytes("<invoice/>"), mimeType: "application/xml");
            document.Save(path);
        }

        var service = new PdfDocumentService(NullLogger<PdfDocumentService>.Instance);
        service.LoadDocument(path);
        return service;
    }

    [FixedAvaloniaFact]
    public async Task WithoutADocument_TheCommandExplains_AndTheListIsEmpty()
    {
        var s = Create(new PdfDocumentService(NullLogger<PdfDocumentService>.Instance));

        s.Pane.RefreshAttachments();
        await s.Pane.ShowAttachmentsPaneAsync();

        s.Pane.HasAttachments.Should().BeFalse();
        s.Pane.AttachmentsEmptyText.Should().Be("No document open");
        s.Dialogs.Messages.Should().ContainSingle().Which.Should().Contain("Open a PDF");
    }

    [FixedAvaloniaFact]
    public async Task SaveAll_IsRefusedBeforeTheFolderPicker_WhenExtractionIsNotPermitted()
    {
        var s = Create(LoadedWithAttachment());
        s.Pane.RefreshAttachments();
        s.Host.Permit = false;

        var saved = await s.Pane.SaveAllAttachmentsAsync();

        saved.Should().Be(0);
        s.Host.PermissionAsks.Should().Equal(DocumentAction.Extract);
        s.Host.FolderPicks.Should().Be(0, "a refused save must not first ask where to put the files");
    }

    [FixedAvaloniaFact]
    public async Task SaveAll_AsksForAFolder_WhenPermitted()
    {
        var s = Create(LoadedWithAttachment());
        s.Pane.RefreshAttachments();

        await s.Pane.SaveAllAttachmentsAsync();

        s.Host.FolderPicks.Should().Be(1);
    }

    [FixedAvaloniaFact]
    public void SelectingAPageAttachment_NavigatesTheHost_AndAnOutOfRangePageDoesNot()
    {
        var s = Create(LoadedWithAttachment());
        s.Host.CurrentPageIndex = 0;

        s.Pane.SelectedAttachment = new Models.AttachmentEntry("a", "a.bin", null, null, 1, null, PageNumber: 3);
        s.Host.CurrentPageIndex.Should().Be(2);

        s.Pane.SelectedAttachment = new Models.AttachmentEntry("b", "b.bin", null, null, 1, null, PageNumber: 9);
        s.Host.CurrentPageIndex.Should().Be(2, "page 9 does not exist in a three-page document");
    }

    [FixedAvaloniaFact]
    public void HidingThePane_RaisesTheBannerMessage_WhichNowSaysHowToShowIt()
    {
        var s = Create(LoadedWithAttachment());
        s.Pane.RefreshAttachments();
        var raised = new List<string?>();
        s.Pane.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        s.Pane.ToggleAttachmentsSidebar();

        raised.Should().Equal(
            nameof(DocumentAttachmentsViewModel.IsAttachmentsSidebarVisible),
            nameof(DocumentAttachmentsViewModel.AttachmentsNoticeMessage));
        s.Pane.AttachmentsNoticeMessage.Should().Contain("View ▸ Show Attachments");
    }

    [FixedAvaloniaFact]
    public async Task Strip_CountsAPageEdit_TellsTheHost_AndUndoPutsItBack()
    {
        var s = Create(LoadedWithAttachment());
        s.Pane.RefreshAttachments();
        s.Pane.Attachments.Should().HaveCount(1);

        s.Pane.StripAllAttachments();

        s.Pane.Attachments.Should().BeEmpty();
        s.FileState.PageEditsCount.Should().Be(1);
        s.Host.DirtyRaises.Should().Be(1);
        s.History.CanUndo.Should().BeTrue();

        await s.History.UndoAsync();

        s.Pane.Attachments.Should().HaveCount(1);
        s.FileState.PageEditsCount.Should().Be(0);
        s.Host.DirtyRaises.Should().Be(2);
    }
}
