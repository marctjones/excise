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

    public async Task<PageOrganizationResult> InsertPagesFromFileAsync(
        string sourcePdfPath, int insertAtIndex, bool ignorePermissions, IReadOnlyList<int>? sourcePageIndices = null)
    {
        if (!_documentService.IsDocumentLoaded)
            return PageOrganizationResult.NoChange();

        _documentService.InsertPagesFromPdf(sourcePdfPath, insertAtIndex, sourcePageIndices, ignorePermissions);

        _logger.LogInformation("Inserted pages from {SourcePdfPath} at {InsertAtIndex}", sourcePdfPath, insertAtIndex);
        return PageOrganizationResult.Changed();
    }

    /// <summary>The number of pages in the PDF at <paramref name="path"/>, for Insert Pages' page choice (#2488).</summary>
    public Task<int> CountPagesAsync(string path) => Task.Run(() =>
    {
        using var document = PdfDocument.Open(path);
        return document.PageCount;
    });

    public async Task ExtractPagesToFileAsync(string outputPath, IEnumerable<int> pageIndices, bool ignorePermissions)
    {
        if (!_documentService.IsDocumentLoaded)
            return;

        var materialized = pageIndices.Distinct().ToArray();
        _documentService.ExtractPagesToPdf(outputPath, materialized, ignorePermissions);

        _logger.LogInformation("Extracted {PageCount} page(s) to {OutputPath}", materialized.Length, outputPath);
    }

    public async Task<PageOrganizationResult> MovePageAsync(int fromIndex, int toIndex, bool ignorePermissions)
    {
        if (!_documentService.IsDocumentLoaded || fromIndex == toIndex)
            return PageOrganizationResult.NoChange(fromIndex);

        _documentService.MovePage(fromIndex, toIndex, ignorePermissions);

        _logger.LogInformation("Moved page from {FromIndex} to {ToIndex}", fromIndex, toIndex);
        return PageOrganizationResult.Changed(toIndex);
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
    /// Merge every page of each source PDF into a new document saved at
    /// <paramref name="outputPath"/>. Does not affect the currently-loaded
    /// document, so it does not report a <see cref="PageOrganizationResult"/>
    /// change (there is nothing on screen to refresh).
    /// </summary>
    public async Task<bool> MergeDocumentsAsync(IReadOnlyList<string> sourcePaths, string outputPath, bool ignorePermissions)
    {
        // #1947: acquire all source passwords before any output is written. Never
        // use LoadDocument here: it replaces the document the user is editing.
        var passwords = new Dictionary<string, string?>();
        foreach (var sourcePath in sourcePaths.Distinct())
        {
            string? password = null;
            try
            {
                using var source = await Task.Run(() => PdfDocument.Open(sourcePath));
            }
            catch (PdfEncryptionNotSupportedException ex) when (
                PdfPasswordPrompt.IsPasswordVerificationFailure(ex))
            {
                password = await _dialogService.PromptPasswordAsync(
                    "Password Required", $"Enter the user password for {Path.GetFileName(sourcePath)}.");
                if (password is null)
                    return false;

                // A rejected password propagates as an error, not a cancellation.
                using var source = await Task.Run(() => PdfDocument.Open(
                    sourcePath, new PdfOpenOptions { UserPassword = password }));
            }
            passwords.Add(sourcePath, password);
        }

        await Task.Run(() => _documentService.MergeDocumentsToPdf(
            sourcePaths, outputPath, ignorePermissions, path => passwords[path]));
        return true;
    }

    /// <summary>
    /// Split the currently-loaded document into multiple files under
    /// <paramref name="outputFolder"/>. Does not modify the currently-loaded document.
    /// </summary>
    public Task<SplitDocumentResult> SplitDocumentAsync(
        string outputFolder, SplitDocumentSpecification specification, bool ignorePermissions)
        => Task.FromResult(_documentService.SplitDocument(outputFolder, specification, ignorePermissions));

    internal static SplitSpecificationParseResult ParseSplitSpecification(string? specification)
    {
        if (string.IsNullOrWhiteSpace(specification))
            return SplitSpecificationParseResult.Invalid("Enter a split specification.");

        var normalized = specification.Trim();
        if (string.Equals(normalized, "single", StringComparison.OrdinalIgnoreCase))
            return SplitSpecificationParseResult.Valid(new(SplitDocumentMode.Single));

        // #2463: the pane is "Outline"; "bookmarks" still works for anyone used to Acrobat.
        if (string.Equals(normalized, "outline", StringComparison.OrdinalIgnoreCase)
            || string.Equals(normalized, "bookmarks", StringComparison.OrdinalIgnoreCase))
            return SplitSpecificationParseResult.Valid(new(SplitDocumentMode.Bookmarks));

        if (normalized.Contains(','))
        {
            var boundaries = normalized
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(value => int.TryParse(value, out var pageNumber) ? pageNumber - 1 : -1)
                .Where(pageIndex => pageIndex >= 0)
                .Distinct()
                .OrderBy(pageIndex => pageIndex)
                .ToArray();
            return boundaries.Length == 0
                ? SplitSpecificationParseResult.Invalid(
                    $"Could not parse page numbers from \"{normalized}\".")
                : SplitSpecificationParseResult.Valid(
                    new(SplitDocumentMode.Boundaries, Boundaries: boundaries));
        }

        return int.TryParse(normalized, out var pagesPerChunk) && pagesPerChunk > 0
            ? SplitSpecificationParseResult.Valid(
                new(SplitDocumentMode.Every, pagesPerChunk))
            : SplitSpecificationParseResult.Invalid(
                $"Could not understand \"{normalized}\".");
    }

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
    public static PageOrganizationResult Changed(
        int? currentPageIndex = null,
        IReadOnlyList<int>? selectedPageIndices = null) =>
        new(true, currentPageIndex, selectedPageIndices ?? Array.Empty<int>());

    public static PageOrganizationResult NoChange(
        int? currentPageIndex = null,
        IReadOnlyList<int>? selectedPageIndices = null) =>
        new(false, currentPageIndex, selectedPageIndices ?? Array.Empty<int>());
}

internal sealed record SplitSpecificationParseResult(
    SplitDocumentSpecification? Specification,
    string? ErrorMessage)
{
    public bool IsValid => Specification is not null;

    public static SplitSpecificationParseResult Valid(SplitDocumentSpecification specification) =>
        new(specification, null);

    public static SplitSpecificationParseResult Invalid(string errorMessage) =>
        new(null, errorMessage);
}
