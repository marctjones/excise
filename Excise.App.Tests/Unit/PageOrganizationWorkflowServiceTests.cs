using AwesomeAssertions;
using Excise.Core.Primitives;
using Microsoft.Extensions.Logging.Abstractions;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.Core.Document;
using Excise.Core.Operations;
using Excise.Core.Text;
using System.Collections.Generic;
using Xunit;

namespace Excise.App.Tests.Unit;

public sealed class PageOrganizationWorkflowServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"excise-page-workflow-service-{Guid.NewGuid():N}");

    public PageOrganizationWorkflowServiceTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public async Task MovePageAsync_ReordersLoadedDocument()
    {
        var sourcePath = Path.Combine(_tempDir, "source.pdf");
        var outputPath = Path.Combine(_tempDir, "moved.pdf");
        TestPdfGenerator.CreateMultiPagePdf(sourcePath, pageCount: 3);
        var documentService = CreateLoadedDocumentService(sourcePath);
        var dialog = new RecordingDialogService();
        var workflow = CreateWorkflow(documentService, dialog);

        var result = await workflow.MovePageAsync(fromIndex: 0, toIndex: 2, ignorePermissions: false);

        result.DidChange.Should().BeTrue();
        result.CurrentPageIndex.Should().Be(2);
        dialog.Messages.Should().BeEmpty();

        documentService.SaveDocument(outputPath);
        using var reopened = PdfDocument.Open(File.ReadAllBytes(outputPath));
        new TextExtractor(reopened.GetPage(3)).ExtractText().Should().Contain("Page 1 Content");
    }

    [Fact]
    public async Task RemovePageAsync_AdjustsCurrentPageToLastRemainingPage()
    {
        var sourcePath = Path.Combine(_tempDir, "source.pdf");
        TestPdfGenerator.CreateMultiPagePdf(sourcePath, pageCount: 2);
        var documentService = CreateLoadedDocumentService(sourcePath);
        var workflow = CreateWorkflow(documentService, new RecordingDialogService());

        var result = await workflow.RemovePageAsync(pageIndex: 1, ignorePermissions: false);

        result.DidChange.Should().BeTrue();
        result.CurrentPageIndex.Should().Be(0);
        documentService.PageCount.Should().Be(1);
    }

    [Fact]
    public async Task RemovePagesAsync_RemovesSelectedPagesAndRemapsCurrentPage()
    {
        var sourcePath = Path.Combine(_tempDir, "source.pdf");
        var outputPath = Path.Combine(_tempDir, "removed-selected.pdf");
        TestPdfGenerator.CreateMultiPagePdf(sourcePath, pageCount: 4);
        var documentService = CreateLoadedDocumentService(sourcePath);
        var workflow = CreateWorkflow(documentService, new RecordingDialogService());

        var result = await workflow.RemovePagesAsync(new[] { 1, 2 }, currentPageIndex: 3, ignorePermissions: false);

        result.DidChange.Should().BeTrue();
        result.CurrentPageIndex.Should().Be(1);
        documentService.PageCount.Should().Be(2);

        documentService.SaveDocument(outputPath);
        using var reopened = PdfDocument.Open(File.ReadAllBytes(outputPath));
        new TextExtractor(reopened.GetPage(1)).ExtractText().Should().Contain("Page 1 Content");
        new TextExtractor(reopened.GetPage(2)).ExtractText().Should().Contain("Page 4 Content");
    }

    [Fact]
    public async Task MovePagesAsync_MovesSelectedPagesEarlierAsAGroup()
    {
        var sourcePath = Path.Combine(_tempDir, "source.pdf");
        var outputPath = Path.Combine(_tempDir, "moved-selected.pdf");
        TestPdfGenerator.CreateMultiPagePdf(sourcePath, pageCount: 4);
        var documentService = CreateLoadedDocumentService(sourcePath);
        var workflow = CreateWorkflow(documentService, new RecordingDialogService());

        var result = await workflow.MovePagesAsync(new[] { 1, 2 }, delta: -1, currentPageIndex: 2, ignorePermissions: false);

        result.DidChange.Should().BeTrue();
        result.CurrentPageIndex.Should().Be(1);
        result.SelectedPageIndices.Should().Equal(0, 1);

        documentService.SaveDocument(outputPath);
        using var reopened = PdfDocument.Open(File.ReadAllBytes(outputPath));
        new TextExtractor(reopened.GetPage(1)).ExtractText().Should().Contain("Page 2 Content");
        new TextExtractor(reopened.GetPage(2)).ExtractText().Should().Contain("Page 3 Content");
        new TextExtractor(reopened.GetPage(3)).ExtractText().Should().Contain("Page 1 Content");
        new TextExtractor(reopened.GetPage(4)).ExtractText().Should().Contain("Page 4 Content");
    }

    [Fact]
    public async Task InsertPagesFromFileAsync_ShowsNoPreservationWarning()
    {
        var targetPath = Path.Combine(_tempDir, "target.pdf");
        var insertPath = Path.Combine(_tempDir, "insert.pdf");
        CreatePdfWithTextField(targetPath);
        TestPdfGenerator.CreateSimpleTextPdf(insertPath, "Inserted");
        var documentService = CreateLoadedDocumentService(targetPath);
        var dialog = new RecordingDialogService();
        var workflow = CreateWorkflow(documentService, dialog);

        var result = await workflow.InsertPagesFromFileAsync(insertPath, insertAtIndex: 1, ignorePermissions: false);

        result.DidChange.Should().BeTrue();
        documentService.PageCount.Should().Be(2);

        // #1652: no dialog. This used to assert a "Page Organization" message
        // saying the result "may require manual review after saving", raised
        // because the document HAS an /AcroForm — not because anything broke.
        // Every real document trips at least one of those structural checks, so
        // the dialog fired on every page operation and carried no information.
        // The confidence comes from #1653 instead (save, reload, verify with a
        // tool that is not excise).
        dialog.Messages.Should().BeEmpty("a successful page operation reports nothing");
    }

    [Theory]
    [InlineData("single", SplitDocumentMode.Single, 1)]
    [InlineData("bookmarks", SplitDocumentMode.Bookmarks, 1)]
    [InlineData("5", SplitDocumentMode.Every, 5)]
    public void ParseSplitSpecification_RecognizesNamedAndChunkModes(
        string input,
        SplitDocumentMode expectedMode,
        int expectedPagesPerChunk)
    {
        var result = PageOrganizationWorkflowService.ParseSplitSpecification(input);

        result.IsValid.Should().BeTrue();
        result.Specification!.Mode.Should().Be(expectedMode);
        result.Specification.PagesPerChunk.Should().Be(expectedPagesPerChunk);
        result.ErrorMessage.Should().BeNull();
    }

    [Fact]
    public void ParseSplitSpecification_NormalizesOneBasedBoundaries()
    {
        var result = PageOrganizationWorkflowService.ParseSplitSpecification("10, 1, 5, 5");

        result.IsValid.Should().BeTrue();
        result.Specification!.Mode.Should().Be(SplitDocumentMode.Boundaries);
        result.Specification.Boundaries.Should().Equal(0, 4, 9);
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("nonsense")]
    [InlineData("x,y")]
    public void ParseSplitSpecification_RejectsInvalidInput(string input)
    {
        var result = PageOrganizationWorkflowService.ParseSplitSpecification(input);

        result.IsValid.Should().BeFalse();
        result.Specification.Should().BeNull();
        result.ErrorMessage.Should().NotBeNullOrWhiteSpace();
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
        }
    }

    private static PdfDocumentService CreateLoadedDocumentService(string path)
    {
        var service = new PdfDocumentService(NullLogger<PdfDocumentService>.Instance);
        service.LoadDocument(path);
        return service;
    }

    private static PageOrganizationWorkflowService CreateWorkflow(
        PdfDocumentService documentService,
        IUserDialogService dialog) =>
        new(
            documentService,
            dialog,
            NullLogger<PageOrganizationWorkflowService>.Instance);

    private static void CreatePdfWithTextField(string path)
    {
        using var document = PdfDocument.CreateNew();
        document.Pages.AddBlank();
        document.AddTextField(1, new PdfRectangle(72, 700, 300, 720), "Name");
        document.Save(path);
    }

    private sealed class RecordingDialogService : IUserDialogService
    {
        public List<(string Title, string Message)> Messages { get; } = new();

        public Task ShowMessageAsync(string title, string message)
        {
            Messages.Add((title, message));
            return Task.CompletedTask;
        }
    }
}
