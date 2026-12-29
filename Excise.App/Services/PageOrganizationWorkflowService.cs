using Excise.Core.Operations;
using Excise.Core.Document;
using Excise.Core.Parsing;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Excise.App.Services;

internal sealed class PageOrganizationWorkflowService
{
    private readonly PdfDocumentService _documentService;
    private readonly IUserDialogService _dialogService;
    private readonly ILogger<PageOrganizationWorkflowService> _logger;

    public PageOrganizationWorkflowService(
        PdfDocumentService documentService,
        IUserDialogService dialogService,
        ILogger<PageOrganizationWorkflowService> logger)
    {
        ArgumentNullException.ThrowIfNull(documentService);
        ArgumentNullException.ThrowIfNull(dialogService);
        ArgumentNullException.ThrowIfNull(logger);

        _documentService = documentService;
        _dialogService = dialogService;
        _logger = logger;
    }

    public async Task<PageOrganizationResult> RemovePageAsync(int pageIndex, bool ignorePermissions)
    {
        if (!_documentService.IsDocumentLoaded || _documentService.PageCount <= 1)
            return PageOrganizationResult.NoChange(pageIndex);


        _documentService.RemovePage(pageIndex, ignorePermissions);
        var newPageIndex = Math.Min(pageIndex, Math.Max(0, _documentService.PageCount - 1));
        _logger.LogInformation("Removed page {PageIndex}; current page should become {NewPageIndex}", pageIndex, newPageIndex);

        return PageOrganizationResult.Changed(newPageIndex);
    }

    public async Task<PageOrganizationResult> RemovePagesAsync(
        IEnumerable<int> pageIndices, int currentPageIndex, bool ignorePermissions)
    {
        if (!_documentService.IsDocumentLoaded)
            return PageOrganizationResult.NoChange(currentPageIndex);

        var indices = ValidPageIndices(pageIndices).ToArray();
        if (indices.Length == 0 || indices.Length >= _documentService.PageCount)
            return PageOrganizationResult.NoChange(currentPageIndex);


        var newPageIndex = RemapCurrentPageAfterRemoval(currentPageIndex, indices, _documentService.PageCount);
        _documentService.RemovePages(indices, ignorePermissions);
        newPageIndex = Math.Min(newPageIndex, Math.Max(0, _documentService.PageCount - 1));

        _logger.LogInformation("Removed {Count} selected page(s)", indices.Length);
        return PageOrganizationResult.Changed(newPageIndex);
    }

    /// <summary>
    /// Insert the pages of <paramref name="sourcePaths"/>, PDFs and images (#2375), one file after
    /// the other. Every file is opened first, so one that cannot be read leaves the document as it was.
    /// </summary>
    public async Task<PageOrganizationResult> InsertPagesFromFilesAsync(
        IReadOnlyList<string> sourcePaths, int insertAtIndex, bool ignorePermissions,
        IReadOnlyList<int>? sourcePageIndices = null)
    {
        if (!_documentService.IsDocumentLoaded || sourcePaths.Count == 0)
            return PageOrganizationResult.NoChange();

        var sources = new List<(PdfDocument Document, string Name)>();
        IReadOnlyList<string> leftOut;
        try
        {
            foreach (var path in sourcePaths)
            {
                if (await OpenPageSourceAsync(path) is not { } source)
                    return PageOrganizationResult.NoChange();
                sources.Add((source, Path.GetFileName(path)));
            }
            leftOut = _documentService.InsertPages(sources, insertAtIndex, sourcePageIndices, ignorePermissions);
        }
        finally
        {
            foreach (var (document, _) in sources)
                document.Dispose();
        }

        _logger.LogInformation("Inserted pages from {Count} file(s) at {InsertAtIndex}", sourcePaths.Count, insertAtIndex);
        return PageOrganizationResult.Changed() with { AttachmentsLeftOut = leftOut };
    }

    /// <summary>The document to take pages from; null when the user cancels its password prompt.</summary>
    private async Task<PdfDocument?> OpenPageSourceAsync(string path)
    {
        if (PageFiles.Opens(path))
            return await Task.Run(() => PageFiles.ToDocument(path));
        var (document, _) = await OpenAskingForPasswordAsync(path);
        return document;
    }

    /// <summary>
    /// Open a PDF, asking for its password when it needs one. The document is null when the user
    /// cancels; a rejected password propagates as an error, not a cancellation. Attachments on its pages
    /// come along, so a PDF that protects only those needs its password here too (#2742).
    /// </summary>
    private async Task<(PdfDocument? Document, string? Password)> OpenAskingForPasswordAsync(string path)
    {
        try
        {
            var opened = await Task.Run(() => PdfDocument.Open(path));
            if (!await Task.Run(() => opened.HasLockedAttachmentsOnPages))
                return (opened, null);
            opened.Dispose();
        }
        catch (PdfEncryptionNotSupportedException ex) when (PdfPasswordPrompt.IsPasswordVerificationFailure(ex))
        {
            // Asked for below.
        }

        var password = await _dialogService.PromptPasswordAsync(
            Strings.PasswordRequired2, UiText.Format(Strings.EnterThePasswordToOpen, Path.GetFileName(path)));
        if (password is null)
            return (null, null);
        var document = await Task.Run(() => PdfDocument.Open(path, new PdfOpenOptions { UserPassword = password }));
        if (await Task.Run(() => document.HasLockedAttachmentsOnPages))
        {
            document.Dispose();
            throw new PdfEncryptionNotSupportedException(Strings.ThePasswordWasNotAccepted);
        }
        return (document, password);
    }

    /// <summary>The number of pages in the file at <paramref name="path"/>, for Insert Pages' page choice (#2488).</summary>
    public Task<int> CountPagesAsync(string path) => Task.Run(() =>
    {
        if (PageFiles.KindOf(path) is { } kind)
            return kind.CountPages(path);
        using var document = PdfDocument.Open(path);
        return document.PageCount;
    });

    /// <returns>The attached files the new file does not have (#2755).</returns>
    public async Task<IReadOnlyList<string>> ExtractPagesToFileAsync(
        string outputPath, IEnumerable<int> pageIndices, bool ignorePermissions, OutgoingCopy? copy = null)
    {
        if (!_documentService.IsDocumentLoaded)
            return [];

        var materialized = pageIndices.Distinct().ToArray();
        var leftOut = _documentService.ExtractPagesToPdf(outputPath, materialized, ignorePermissions, copy);

        _logger.LogInformation("Extracted {PageCount} page(s) to {OutputPath}", materialized.Length, outputPath);
        return leftOut;
    }

    public async Task<PageOrganizationResult> MovePagesAsync(
        IEnumerable<int> pageIndices,
        int delta,
        int currentPageIndex,
        bool ignorePermissions)
    {
        if (!_documentService.IsDocumentLoaded)
            return PageOrganizationResult.NoChange(currentPageIndex);

        var indices = ValidPageIndices(pageIndices).ToArray();
        if (indices.Length == 0)
            return PageOrganizationResult.NoChange(currentPageIndex);

        var movable = delta < 0
            ? indices.Any(i => i > 0 && !indices.Contains(i - 1))
            : indices.Any(i => i < _documentService.PageCount - 1 && !indices.Contains(i + 1));
        if (!movable)
            return PageOrganizationResult.NoChange(currentPageIndex, indices);


        var newCurrentPageIndex = RemapCurrentPageAfterMove(currentPageIndex, indices, delta, _documentService.PageCount);
        var newSelectedPageIndices = _documentService.MovePages(indices, delta, ignorePermissions);

        _logger.LogInformation("Moved {Count} selected page(s) by delta {Delta}", indices.Length, delta);
        return PageOrganizationResult.Changed(newCurrentPageIndex, newSelectedPageIndices);
    }

    /// <summary>
    /// Merge every page of each source PDF, and of each image or other file that opens as pages, into a new document saved at
    /// <paramref name="outputPath"/>. Does not affect the currently-loaded
    /// document, so it does not report a <see cref="PageOrganizationResult"/>
    /// change (there is nothing on screen to refresh).
    /// </summary>
    public async Task<MergeDocumentsResult?> MergeDocumentsAsync(IReadOnlyList<string> sourcePaths, string outputPath, bool ignorePermissions)
    {
        // #1947: acquire all source passwords before any output is written. Never
        // use LoadDocument here: it replaces the document the user is editing.
        var passwords = new Dictionary<string, string?>();
        foreach (var sourcePath in sourcePaths.Distinct())
        {
            if (PageFiles.Opens(sourcePath))
                continue;
            var (source, password) = await OpenAskingForPasswordAsync(sourcePath);
            if (source is null)
                return null;
            source.Dispose();
            passwords.Add(sourcePath, password);
        }

        return await Task.Run(() => _documentService.MergeDocumentsToPdf(
            sourcePaths, outputPath, ignorePermissions, path => passwords[path]));
    }

    /// <summary>
    /// Split the currently-loaded document into multiple files under
    /// <paramref name="outputFolder"/>. Does not modify the currently-loaded document.
    /// </summary>
    public Task<SplitDocumentResult> SplitDocumentAsync(
        string outputFolder, SplitDocumentSpecification specification, bool ignorePermissions, OutgoingCopy? copy = null)
        => Task.FromResult(_documentService.SplitDocument(outputFolder, specification, ignorePermissions, copy));

    private IEnumerable<int> ValidPageIndices(IEnumerable<int> pageIndices) =>
        pageIndices
            .Where(i => i >= 0 && i < _documentService.PageCount)
            .Distinct()
            .OrderBy(i => i);

    private static int RemapCurrentPageAfterRemoval(
        int currentPageIndex,
        IReadOnlyCollection<int> removedIndices,
        int originalPageCount)
    {
        if (removedIndices.Contains(currentPageIndex))
            return Math.Min(removedIndices.Min(), originalPageCount - removedIndices.Count - 1);

        var removedBeforeCurrent = removedIndices.Count(i => i < currentPageIndex);
        return currentPageIndex - removedBeforeCurrent;
    }

    private static int RemapCurrentPageAfterMove(
        int currentPageIndex,
        IEnumerable<int> pageIndices,
        int delta,
        int pageCount)
    {
        var current = currentPageIndex;
        var selected = pageIndices.OrderBy(i => i).ToHashSet();
        var traversal = delta < 0
            ? selected.OrderBy(i => i).ToArray()
            : selected.OrderByDescending(i => i).ToArray();

        foreach (var index in traversal)
        {
            if (!selected.Contains(index))
                continue;

            var target = index + delta;
            if (target < 0 || target >= pageCount || selected.Contains(target))
                continue;

            if (current == index)
                current = target;
            else if (current == target)
                current = index;

            selected.Remove(index);
            selected.Add(target);
        }

        return current;
    }
}

internal sealed record PageOrganizationResult(
    bool DidChange,
    int? CurrentPageIndex,
    IReadOnlyList<int> SelectedPageIndices)
{
    /// <summary>The files attached to the documents pages came from, which do not come along (#2755).</summary>
    public IReadOnlyList<string> AttachmentsLeftOut { get; init; } = [];

    public static PageOrganizationResult Changed(
        int? currentPageIndex = null,
        IReadOnlyList<int>? selectedPageIndices = null) =>
        new(true, currentPageIndex, selectedPageIndices ?? Array.Empty<int>());

    public static PageOrganizationResult NoChange(
        int? currentPageIndex = null,
        IReadOnlyList<int>? selectedPageIndices = null) =>
        new(false, currentPageIndex, selectedPageIndices ?? Array.Empty<int>());
}
