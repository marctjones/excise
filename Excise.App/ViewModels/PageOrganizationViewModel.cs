using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive;
using System.Threading.Tasks;
using Excise.App.Services;
using Excise.Core.Document;
using Excise.Core.Encryption;
using Microsoft.Extensions.Logging;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// Page organization: remove, add, insert, extract, combine, split, move and rotate pages, and
/// the undo and redo steps each of those records. Split out of <c>MainWindowViewModel</c>
/// (#2381). The main view-model forwards the commands and public methods under the same names,
/// so XAML bindings, the macOS menu and tests are unchanged. This class reaches the window only
/// through <see cref="IPageOrganizationHost"/>.
/// </summary>
internal sealed class PageOrganizationViewModel : ViewModelBase
{
    private readonly ILogger _logger;
    private readonly PdfDocumentService _documentService;
    private readonly PageOrganizationWorkflowService _pageOrganizationWorkflow;
    private readonly IUserDialogService _dialogService;
    private readonly ToastService _toastService;
    private readonly EditHistoryService _history;
    private readonly IPageOrganizationHost _host;

    public PageOrganizationViewModel(
        ILogger logger,
        PdfDocumentService documentService,
        PageOrganizationWorkflowService pageOrganizationWorkflow,
        IUserDialogService dialogService,
        ToastService toastService,
        EditHistoryService history,
        IPageOrganizationHost host)
    {
        _logger = logger;
        _documentService = documentService;
        _pageOrganizationWorkflow = pageOrganizationWorkflow;
        _dialogService = dialogService;
        _toastService = toastService;
        _history = history;
        _host = host;

        RemoveCurrentPageCommand = ReactiveCommand.CreateFromTask(RemoveCurrentPageAsync);
        AddPagesCommand = ReactiveCommand.CreateFromTask(AddPagesAsync);
        InsertPagesBeforeCurrentCommand = ReactiveCommand.CreateFromTask(InsertPagesBeforeCurrentAsync);
        InsertPagesAfterCurrentCommand = ReactiveCommand.CreateFromTask(InsertPagesAfterCurrentAsync);
        ExtractCurrentPageCommand = ReactiveCommand.CreateFromTask(ExtractCurrentPageAsync);
        ExtractSelectedPagesCommand = ReactiveCommand.CreateFromTask(ExtractSelectedPagesAsync);
        CombineDocumentsCommand = ReactiveCommand.CreateFromTask(CombineDocumentsAsync);
        SplitDocumentCommand = ReactiveCommand.CreateFromTask(SplitDocumentAsync);
        CombineDocumentsCommand.ThrownExceptions.Subscribe(ex =>
            _logger.LogError(ex, "CombineDocumentsCommand threw exception"));
        SplitDocumentCommand.ThrownExceptions.Subscribe(ex =>
            _logger.LogError(ex, "SplitDocumentCommand threw exception"));
        RemoveSelectedPagesCommand = ReactiveCommand.CreateFromTask(RemoveSelectedPagesAsync);
        MoveSelectedPagesEarlierCommand = ReactiveCommand.CreateFromTask(() => MoveSelectedPagesAsync(-1));
        MoveSelectedPagesLaterCommand = ReactiveCommand.CreateFromTask(() => MoveSelectedPagesAsync(1));
        MoveCurrentPageEarlierCommand = ReactiveCommand.CreateFromTask(MoveCurrentPageEarlierAsync);
        MoveCurrentPageLaterCommand = ReactiveCommand.CreateFromTask(MoveCurrentPageLaterAsync);
        RotatePageLeftCommand = ReactiveCommand.CreateFromTask(() => RotateCommandTargetPageAsync(270, "Rotate page left"));
        RotatePageRightCommand = ReactiveCommand.CreateFromTask(() => RotateCommandTargetPageAsync(90, "Rotate page right"));
        RotatePage180Command = ReactiveCommand.CreateFromTask(() => RotateCommandTargetPageAsync(180, "Rotate page 180°"));
    }

    public ReactiveCommand<Unit, Unit> RemoveCurrentPageCommand { get; }
    public ReactiveCommand<Unit, Unit> AddPagesCommand { get; }
    public ReactiveCommand<Unit, Unit> InsertPagesBeforeCurrentCommand { get; }
    public ReactiveCommand<Unit, Unit> InsertPagesAfterCurrentCommand { get; }
    public ReactiveCommand<Unit, Unit> ExtractCurrentPageCommand { get; }
    public ReactiveCommand<Unit, Unit> ExtractSelectedPagesCommand { get; }
    public ReactiveCommand<Unit, Unit> CombineDocumentsCommand { get; }
    public ReactiveCommand<Unit, Unit> SplitDocumentCommand { get; }
    public ReactiveCommand<Unit, Unit> RemoveSelectedPagesCommand { get; }
    public ReactiveCommand<Unit, Unit> MoveSelectedPagesEarlierCommand { get; }
    public ReactiveCommand<Unit, Unit> MoveSelectedPagesLaterCommand { get; }
    public ReactiveCommand<Unit, Unit> MoveCurrentPageEarlierCommand { get; }
    public ReactiveCommand<Unit, Unit> MoveCurrentPageLaterCommand { get; }
    public ReactiveCommand<Unit, Unit> RotatePageLeftCommand { get; }
    public ReactiveCommand<Unit, Unit> RotatePageRightCommand { get; }
    public ReactiveCommand<Unit, Unit> RotatePage180Command { get; }

    private async Task RemoveCurrentPageAsync()
    {
        _logger.LogInformation("Remove page command triggered. Current page: {PageIndex}", _host.CurrentPageIndex);

        if (!_documentService.IsDocumentLoaded || _host.TotalPages <= 1)
        {
            _logger.LogWarning("Cannot remove page: No document loaded or only one page remaining");
            return;
        }

        if (!_host.EnsureDocumentPermission(DocumentAction.AssembleDocument, "Removing pages")) // #1946
            return;

        try
        {
            _host.RequestPreserveReadingPosition(); // #846: snapshot reading position before the page count/order changes
            var removedIndex = _host.CommandTargetPageIndex; // #1650: the page filling the viewport, not the sliver at its top edge
            var capturedPages = CapturePages(new[] { removedIndex });
            var result = await _pageOrganizationWorkflow.RemovePageAsync(removedIndex, _host.IgnoreDocumentPermissions);
            if (!result.DidChange)
                return;

            _host.MarkPageOrganizationChanged(removedPage: true);
            _history.Push("Remove page",
                () => ReinsertPagesAsync(capturedPages),
                () => RemovePagesInternalAsync(new[] { removedIndex }));

            if (result.CurrentPageIndex.HasValue)
            {
                _host.CurrentPageIndex = result.CurrentPageIndex.Value;
                _logger.LogDebug("Adjusted current page index to {PageIndex}", _host.CurrentPageIndex);
            }

            _logger.LogDebug("Reloading bound document and thumbnails after page removal");
            await _host.RefreshAfterDocumentMutationAsync();

            _host.RaiseTotalPagesChanged();
            _host.RefreshRedactAnnotationCount();
            _logger.LogInformation("Page removed successfully. Remaining pages: {PageCount}", _host.TotalPages);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error removing page");
            _toastService.ShowError("Failed to remove page", ex.Message);
        }
#pragma warning restore CA1031
    }

    private async Task AddPagesAsync()
    {
        _logger.LogInformation("Add pages command triggered");

        if (!_documentService.IsDocumentLoaded)
        {
            _logger.LogWarning("Cannot add pages: No document loaded");
            return;
        }

        if (!_host.EnsureDocumentPermission(DocumentAction.AssembleDocument, "Inserting pages"))
            return;

        var files = await _host.PickPdfFilesAsync("Select PDF to Add Pages From", allowMultiple: false);
        if (files.Count == 0)
        {
            _logger.LogInformation("Add pages dialog cancelled");
            return;
        }

        await AddPagesFromFileAsync(files[0]);
    }

    public async Task AddPagesFromFileAsync(string sourcePdfPath)
        => await InsertPagesFromFileAsync(sourcePdfPath, _host.TotalPages);

    private async Task InsertPagesBeforeCurrentAsync()
    {
        if (!_documentService.IsDocumentLoaded)
            return;
        if (!_host.EnsureDocumentPermission(DocumentAction.AssembleDocument, "Inserting pages"))
            return;

        var path = await PickPdfForPageInsertionAsync("Select PDF to Insert Before Current Page");
        if (!string.IsNullOrWhiteSpace(path))
            await InsertPagesFromFileAsync(path, _host.CommandTargetPageIndex); // #1650
    }

    private async Task InsertPagesAfterCurrentAsync()
    {
        if (!_documentService.IsDocumentLoaded)
            return;
        if (!_host.EnsureDocumentPermission(DocumentAction.AssembleDocument, "Inserting pages"))
            return;

        var path = await PickPdfForPageInsertionAsync("Select PDF to Insert After Current Page");
        if (!string.IsNullOrWhiteSpace(path))
            await InsertPagesFromFileAsync(path, _host.CommandTargetPageIndex + 1); // #1650
    }

    public async Task InsertPagesFromFileAsync(string sourcePdfPath, int insertAtIndex)
    {
        if (!_documentService.IsDocumentLoaded)
            return;
        if (!_host.EnsureDocumentPermission(DocumentAction.AssembleDocument, "Inserting pages"))
            return;

        try
        {
            var pagesBefore = _documentService.PageCount;
            var result = await _pageOrganizationWorkflow.InsertPagesFromFileAsync(
                sourcePdfPath, insertAtIndex, _host.IgnoreDocumentPermissions);
            if (!result.DidChange)
                return;

            _host.MarkPageOrganizationChanged();

            // #1809: Add/Insert Pages join the undo stack. The inserted pages are the run of
            // pages that now sits where the insert happened; undo removes exactly that run, and
            // redo puts the captured pages back (RemoveAt keeps their object graph, like Remove Page).
            var insertedCount = _documentService.PageCount - pagesBefore;
            if (insertedCount > 0)
            {
                var start = Math.Clamp(insertAtIndex, 0, pagesBefore);
                var insertedIndices = Enumerable.Range(start, insertedCount).ToArray();
                var captured = CapturePages(insertedIndices);
                _history.Push(start == pagesBefore ? "Add pages" : "Insert pages",
                    () => RemovePagesInternalAsync(insertedIndices),
                    () => ReinsertPagesAsync(captured));
            }

            await _host.RefreshAfterDocumentMutationAsync();
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error inserting pages");
            _toastService.ShowError("Failed to insert pages", ex.Message);
        }
#pragma warning restore CA1031
    }

    private async Task CombineDocumentsAsync()
    {
        _logger.LogInformation("Combine documents command triggered");

        var sourcePaths = await _host.PickPdfFilesAsync("Select PDFs to Combine", allowMultiple: true);
        if (sourcePaths.Count == 0)
        {
            _logger.LogInformation("Combine Documents dialog cancelled");
            return;
        }

        var outputPath = await _host.PickSavePdfPathAsync("Save Combined PDF", "combined.pdf");
        if (string.IsNullOrWhiteSpace(outputPath))
            return;

        try
        {
            if (!await _pageOrganizationWorkflow.MergeDocumentsAsync(sourcePaths, outputPath, _host.IgnoreDocumentPermissions))
            {
                _toastService.ShowInfo("Combine cancelled", "No combined PDF was saved.");
                return;
            }
            _toastService.ShowSuccess($"Combined {sourcePaths.Count} document(s) into {Path.GetFileName(outputPath)}");
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error combining documents");
            _toastService.ShowError("Failed to combine documents", ex.Message);
        }
#pragma warning restore CA1031
    }

    private async Task SplitDocumentAsync()
    {
        _logger.LogInformation("Split document command triggered");

        if (!_documentService.IsDocumentLoaded)
        {
            _logger.LogWarning("Cannot split: No document loaded");
            return;
        }

        var response = await _dialogService.PromptTextAsync(
            "Split Document",
            "How should the document be split?\n\n" +
            "- A number (e.g. \"5\"): every N pages per file\n" +
            "- \"single\": one page per file\n" +
            "- \"bookmarks\": split at each top-level bookmark\n" +
            "- Comma-separated page numbers (e.g. \"1,5,10\"): start a new file at each",
            "1");

        if (string.IsNullOrWhiteSpace(response))
            return;

        var parsed = PageOrganizationWorkflowService.ParseSplitSpecification(response);
        if (!parsed.IsValid)
        {
            await _dialogService.ShowMessageAsync("Split Document", parsed.ErrorMessage!);
            return;
        }

        var folderPath = await _host.PickFolderAsync("Select Folder for Split PDFs");
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            _logger.LogInformation("Split Document dialog cancelled");
            return;
        }

        try
        {
            var result = await _pageOrganizationWorkflow.SplitDocumentAsync(
                folderPath, parsed.Specification!, _host.IgnoreDocumentPermissions);
            _toastService.ShowSuccess($"Split into {result.WrittenPaths.Count} file(s)");
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error splitting document");
            _toastService.ShowError("Failed to split document", ex.Message);
        }
#pragma warning restore CA1031
    }

    private async Task ExtractCurrentPageAsync()
    {
        if (!_documentService.IsDocumentLoaded)
            return;

        var suggestedName = string.IsNullOrWhiteSpace(_host.DocumentName)
            ? $"page-{_host.DisplayPageNumber}.pdf"
            : $"{Path.GetFileNameWithoutExtension(_host.DocumentName)}_page{_host.DisplayPageNumber}.pdf";

        var path = await _host.PickSavePdfPathAsync("Extract Current Page", suggestedName);
        if (!string.IsNullOrWhiteSpace(path))
            await ExtractPagesToFileAsync(path, new[] { _host.CommandTargetPageIndex }); // #1650
    }

    public async Task ExtractPagesToFileAsync(string outputPath, IEnumerable<int> pageIndices)
    {
        if (!_documentService.IsDocumentLoaded)
            return;

        try
        {
            await _pageOrganizationWorkflow.ExtractPagesToFileAsync(outputPath, pageIndices, _host.IgnoreDocumentPermissions);
            _toastService.ShowSuccess("Page extracted");
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error extracting pages");
            _toastService.ShowError("Failed to extract pages", ex.Message);
        }
#pragma warning restore CA1031
    }

    private async Task ExtractSelectedPagesAsync()
    {
        var selected = _host.GetSelectedPageIndices();
        if (!_documentService.IsDocumentLoaded || selected.Count == 0)
            return;

        var suggestedName = string.IsNullOrWhiteSpace(_host.DocumentName)
            ? "selected-pages.pdf"
            : $"{Path.GetFileNameWithoutExtension(_host.DocumentName)}_selected_pages.pdf";

        var path = await _host.PickSavePdfPathAsync("Extract Selected Pages", suggestedName);
        if (!string.IsNullOrWhiteSpace(path))
            await ExtractPagesToFileAsync(path, selected);
    }

    private async Task RemoveSelectedPagesAsync()
    {
        var selected = _host.GetSelectedPageIndices();
        if (!_documentService.IsDocumentLoaded || selected.Count == 0 || selected.Count >= _host.TotalPages)
            return;
        if (!_host.EnsureDocumentPermission(DocumentAction.AssembleDocument, "Removing pages"))
            return;

        try
        {
            _host.RequestPreserveReadingPosition(); // #846
            var removedIndices = selected.OrderBy(i => i).ToList();
            var capturedPages = CapturePages(removedIndices);
            var result = await _pageOrganizationWorkflow.RemovePagesAsync(
                selected, _host.CurrentPageIndex, _host.IgnoreDocumentPermissions);
            if (!result.DidChange)
                return;

            _host.MarkPageOrganizationChanged(removedPage: true, removedPageCount: selected.Count);

            if (result.CurrentPageIndex.HasValue)
                _host.CurrentPageIndex = result.CurrentPageIndex.Value;

            await _host.RefreshAfterDocumentMutationAsync();
            _history.Push("Remove pages",
                () => ReinsertPagesAsync(capturedPages),
                () => RemovePagesInternalAsync(removedIndices));
            _toastService.ShowSuccess($"{selected.Count} page(s) removed");
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error removing selected pages");
            _toastService.ShowError("Failed to remove selected pages", ex.Message);
        }
#pragma warning restore CA1031
    }

    private async Task MoveCurrentPageEarlierAsync()
    {
        // #1650: the guard reads the target so it agrees with the move. The
        // second read inside MoveCurrentPageAsync is the same value — there is
        // no await between them, so the viewport cannot scroll in between —
        // and going through it keeps the one production path (the unwired-api
        // gate caught the bypass, #908).
        var from = _host.CommandTargetPageIndex;
        if (from <= 0)
            return;

        await MoveCurrentPageAsync(from - 1);
    }

    private async Task MoveCurrentPageLaterAsync()
    {
        var from = _host.CommandTargetPageIndex;
        if (from >= _host.TotalPages - 1)
            return;

        await MoveCurrentPageAsync(from + 1);
    }

    public async Task MoveCurrentPageAsync(int toIndex)
        => await MovePageAsync(_host.CommandTargetPageIndex, toIndex); // #1650

    public async Task MovePageAsync(int fromIndex, int toIndex)
    {
        if (!_documentService.IsDocumentLoaded)
            return;
        if (fromIndex < 0 || fromIndex >= _host.TotalPages || toIndex < 0 || toIndex >= _host.TotalPages || fromIndex == toIndex)
            return;
        if (!_host.EnsureDocumentPermission(DocumentAction.AssembleDocument, "Moving pages"))
            return;

        try
        {
            _host.RequestPreserveReadingPosition(); // #846
            var newCurrentPageIndex = RemapCurrentPageAfterSingleMove(_host.CurrentPageIndex, fromIndex, toIndex);
            var result = await _pageOrganizationWorkflow.MovePageAsync(fromIndex, toIndex, _host.IgnoreDocumentPermissions);
            if (!result.DidChange)
                return;

            using (_host.KeepNavigationHistory(page => RemapCurrentPageAfterSingleMove(page, fromIndex, toIndex)))
            {
                _host.CurrentPageIndex = newCurrentPageIndex;
                _host.MarkPageOrganizationChanged();
                await _host.RefreshAfterDocumentMutationAsync();
            }
            _history.Push("Reorder page",
                () => MovePageInternalAsync(toIndex, fromIndex),
                () => MovePageInternalAsync(fromIndex, toIndex));
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error moving page");
            _toastService.ShowError("Failed to move page", ex.Message);
        }
#pragma warning restore CA1031
    }

    /// <summary>Where a page index lands after the page at <paramref name="fromIndex"/> moves to <paramref name="toIndex"/>.</summary>
    internal static int RemapCurrentPageAfterSingleMove(int currentPageIndex, int fromIndex, int toIndex)
    {
        if (currentPageIndex == fromIndex)
            return toIndex;
        if (fromIndex < toIndex && currentPageIndex > fromIndex && currentPageIndex <= toIndex)
            return currentPageIndex - 1;
        if (fromIndex > toIndex && currentPageIndex >= toIndex && currentPageIndex < fromIndex)
            return currentPageIndex + 1;
        return currentPageIndex;
    }

    public async Task MoveSelectedPagesAsync(int delta)
    {
        var selected = _host.GetSelectedPageIndices();
        if (!_documentService.IsDocumentLoaded || selected.Count == 0)
            return;
        if (!_host.EnsureDocumentPermission(DocumentAction.AssembleDocument, "Moving pages"))
            return;

        try
        {
            _host.RequestPreserveReadingPosition(); // #846
            var result = await _pageOrganizationWorkflow.MovePagesAsync(
                selected, delta, _host.CurrentPageIndex, _host.IgnoreDocumentPermissions);
            if (!result.DidChange)
                return;

            if (result.CurrentPageIndex.HasValue)
                _host.CurrentPageIndex = result.CurrentPageIndex.Value;

            _host.MarkPageOrganizationChanged();
            await _host.RefreshAfterDocumentMutationAsync();
            _host.RestoreSelectedPages(result.SelectedPageIndices);

            var movedFrom = selected;
            var movedTo = result.SelectedPageIndices;
            _history.Push("Reorder pages",
                () => MoveSelectedPagesInternalAsync(movedTo, -delta),
                () => MoveSelectedPagesInternalAsync(movedFrom, delta));
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error moving selected pages");
            _toastService.ShowError("Failed to move selected pages", ex.Message);
        }
#pragma warning restore CA1031
    }

    private async Task<string?> PickPdfForPageInsertionAsync(string title)
    {
        var files = await _host.PickPdfFilesAsync(title, allowMultiple: false);
        return files.Count == 0 ? null : files[0];
    }

    /// <summary>Rotate the command-target page clockwise by <paramref name="degrees"/>, as one undo step.</summary>
    private async Task RotateCommandTargetPageAsync(int degrees, string historyLabel)
    {
        if (!_documentService.IsDocumentLoaded)
        {
            _logger.LogWarning("Cannot rotate page: No document loaded");
            return;
        }

        if (!_host.EnsureDocumentPermission(DocumentAction.AssembleDocument, "Rotating pages"))
            return;

        try
        {
            var rotatedIndex = _host.CommandTargetPageIndex; // #1650
            _host.FreezePendingMarksBeforeRotation(rotatedIndex);
            _documentService.RotatePage(rotatedIndex, degrees, _host.IgnoreDocumentPermissions);
            _host.MarkPageOrganizationChanged();
            _history.Push(historyLabel,
                () => ApplyPageRotationAsync(rotatedIndex, 360 - degrees),
                () => ApplyPageRotationAsync(rotatedIndex, degrees));
            _logger.LogInformation("Page {PageIndex} rotated by {Degrees} degrees", rotatedIndex, degrees);

            _host.RequestPreserveReadingPosition();
            await _host.RefreshAfterDocumentMutationAsync();
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error rotating page");
            _toastService.ShowError("Failed to rotate page", ex.Message);
        }
#pragma warning restore CA1031
    }


    // ── Page operations (#782) — undo/redo apply clean inverses through the ──
    // low-level document mutators directly, never the recording command paths,
    // so replay cannot re-enter the history or surface confirmation dialogs.
    // Replay passes ignorePermissions: the /P assemble gate already admitted
    // the recorded operation (#1850).

    private async Task ApplyPageRotationAsync(int pageIndex, int degrees)
    {
        _host.FreezePendingMarksBeforeRotation(pageIndex);
        _documentService.RotatePage(pageIndex, degrees, ignorePermissions: true);
        _host.MarkPageOrganizationChanged();
        await _host.RefreshAfterDocumentMutationAsync();
    }

    private async Task MovePageInternalAsync(int fromIndex, int toIndex)
    {
        var newCurrent = RemapCurrentPageAfterSingleMove(_host.CurrentPageIndex, fromIndex, toIndex);
        _documentService.MovePage(fromIndex, toIndex, ignorePermissions: true);
        using (_host.KeepNavigationHistory(page => RemapCurrentPageAfterSingleMove(page, fromIndex, toIndex)))
        {
            _host.CurrentPageIndex = newCurrent;
            _host.MarkPageOrganizationChanged();
            await _host.RefreshAfterDocumentMutationAsync();
        }
    }

    private async Task MoveSelectedPagesInternalAsync(IReadOnlyList<int> indices, int delta)
    {
        var newPositions = _documentService.MovePages(indices, delta, ignorePermissions: true);
        _host.CurrentPageIndex = Math.Clamp(_host.CurrentPageIndex, 0, Math.Max(0, _documentService.PageCount - 1));
        _host.MarkPageOrganizationChanged();
        await _host.RefreshAfterDocumentMutationAsync();
        _host.RestoreSelectedPages(newPositions);
    }

    private async Task ReinsertPagesAsync(IReadOnlyList<(int Index, PdfPage Page)> pages)
    {
        var document = _documentService.GetCurrentDocument();
        if (document == null)
            return;

        // Ascending order: each insert at its original index makes room for the next.
        foreach (var (index, page) in pages)
            document.Pages.Insert(Math.Clamp(index, 0, document.PageCount), page);

        _host.CurrentPageIndex = Math.Clamp(pages.Count > 0 ? pages[0].Index : _host.CurrentPageIndex,
            0, Math.Max(0, _documentService.PageCount - 1));
        _host.MarkPageOrganizationChanged();
        await _host.RefreshAfterDocumentMutationAsync();
    }

    private async Task RemovePagesInternalAsync(IReadOnlyList<int> indices)
    {
        _documentService.RemovePages(indices, ignorePermissions: true);
        _host.CurrentPageIndex = Math.Clamp(_host.CurrentPageIndex, 0, Math.Max(0, _documentService.PageCount - 1));
        _host.MarkPageOrganizationChanged(removedPage: true, removedPageCount: indices.Count);
        await _host.RefreshAfterDocumentMutationAsync();
    }

    /// <summary>
    /// Snapshot the pages at <paramref name="indices"/> (original order) so a
    /// deletion can be undone by re-inserting them. RemoveAt keeps the removed
    /// page's object graph in the store, and Insert puts that same page back
    /// (not a copy), so its bookmarks, links, tags and fields survive the save (#2058).
    /// </summary>
    private IReadOnlyList<(int Index, PdfPage Page)> CapturePages(IReadOnlyList<int> indices)
    {
        var document = _documentService.GetCurrentDocument();
        var captured = new List<(int, PdfPage)>();
        if (document == null)
            return captured;

        foreach (var index in indices)
        {
            if (index >= 0 && index < document.PageCount)
                captured.Add((index, document.GetPage(index + 1)));
        }
        return captured;
    }
}
